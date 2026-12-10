using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace HostDeck.App.Behaviors;

/// <summary>
/// Eingebettete Fenster (RDP-ActiveX, WebView2) behalten den Windows-Tastaturfokus, auch wenn man daneben in die
/// WPF-Oberfläche klickt – und nach dem Schließen einer RDP-Sitzung liegt der Fokus „nirgends“. Dann kommen keine
/// Tasten mehr bei HostDeck an (Strg+K usw.). Klick in die Oberfläche bzw. Ende der Sitzung holt den Fokus zurück.
/// </summary>
internal static class FocusRecovery
{
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent,
            new MouseButtonEventHandler((sender, _) => { if (sender is Window w) Reclaim(w); }), handledEventsToo: true);

    /// <summary>Nach dem Schließen/Trennen einer eingebetteten Sitzung: Fokus zurück an das Fenster, falls er verloren ist.</summary>
    public static void Restore(Window? window)
    {
        if (window is null || !window.IsActive) return;
        // Nur wenn der Fokus wirklich verloren ist – ein inzwischen fokussiertes anderes Terminal nicht wegnehmen
        if (CurrentFocus() != IntPtr.Zero) return;
        Reclaim(window);
    }

    /// <summary>Hat wirklich ein eingebettetes Kindfenster (Terminal, RDP) den Windows-Tastaturfokus?</summary>
    public static bool FocusInEmbeddedChild(Window? window)
    {
        if (window is null) return false;
        var hwnd = new WindowInteropHelper(window).Handle;
        var focused = CurrentFocus();
        return hwnd != IntPtr.Zero && focused != IntPtr.Zero && focused != hwnd && IsChild(hwnd, focused);
    }

    /// <summary>
    /// Tastatur aus einer eingebetteten Sitzung (RDP, Terminal …) zurück an HostDeck – die Sitzung bleibt offen.
    /// Das Fenster ist hier sicher vorne (Strg+Alt kam aus ihm); WPFs <see cref="Window.IsActive"/> meldet es bei
    /// fokussierter RDP-Sitzung aber oft als inaktiv – darum hier nicht darauf verlassen.
    /// </summary>
    public static bool Release(Window window) => Reclaim(window, foreground: true);

    /// <summary>Fensterklassen von Fokus bis Hauptfenster – nur für das Protokoll (keine Inhalte).</summary>
    public static string DescribeFocus(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var focused = CurrentFocus();
        if (focused == IntPtr.Zero) return "none";
        if (focused == hwnd) return "HostDeck";
        var names = new List<string>();
        var name = new System.Text.StringBuilder(256);
        for (var h = focused; h != IntPtr.Zero && h != hwnd && names.Count < 8; h = GetParent(h))
        {
            name.Clear();
            names.Add(GetClassName(h, name, name.Capacity) > 0 ? name.ToString() : "?");
        }
        return string.Join(" < ", names) + (IsChild(hwnd, focused) ? "" : " (not inside this window)");
    }

    private static bool Reclaim(Window window, bool foreground = false)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return false;
        var focused = CurrentFocus();
        var lost = focused == IntPtr.Zero && (window.IsActive || foreground);
        var embedded = focused != IntPtr.Zero && focused != hwnd && IsChild(hwnd, focused);
        if (!lost && !embedded) return false;      // WPF hat den Fokus bereits bzw. anderes Programm aktiv

        // WPF würde beim Zurückholen sonst wieder das eingebettete Element fokussieren (das gibt ihn an das Kindfenster weiter)
        if (Keyboard.FocusedElement is HwndHost || FocusManager.GetFocusedElement(window) is HwndHost)
            FocusManager.SetFocusedElement(window, null);
        SetFocus(hwnd);
        if (Keyboard.FocusedElement is null or HwndHost) window.Focus();
        return true;
    }

    /// <summary>
    /// Fenster mit Tastaturfokus – auch wenn es einem anderen Prozess gehört (WebView2/Chromium läuft in eigenen Prozessen;
    /// GetFocus sieht dann nichts).
    /// </summary>
    private static IntPtr CurrentFocus()
    {
        var focus = GetFocus();
        if (focus != IntPtr.Zero) return focus;
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return IntPtr.Zero;
        var info = new GuiThreadInfo { cbSize = Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(GetWindowThreadProcessId(foreground, out _), ref info) ? info.hwndFocus : IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public int left, top, right, bottom;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int maxCount);
}

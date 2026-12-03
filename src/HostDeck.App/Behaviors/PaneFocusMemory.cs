using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.App.Behaviors;

/// <summary>
/// Split View: Nach Alt+Tab (oder Klick in die Taskleiste) zurück zu HostDeck soll derselbe Bereich aktiv sein wie vorher.
/// WPF stellt beim Aktivieren den Tastaturfokus auf sein „zuletzt fokussiertes Element“ zurück – bei eingebetteten Sitzungen
/// (WebView2, RDP) ist das oft veraltet (z. B. das Terminal im linken Bereich, obwohl man zuletzt rechts getippt hat),
/// und dessen Bereich würde dadurch aktiv. Darum merkt sich das Fenster den aktiven Bereich beim Verlassen und stellt ihn
/// nach dem Aktivieren wieder her – außer der Benutzer hat HostDeck mit einem Mausklick aktiviert (der Klick entscheidet).
/// </summary>
internal static class PaneFocusMemory
{
    public static void Attach(Window window, Func<WorkspaceViewModel> workspace)
    {
        PaneViewModel? remembered = null;
        window.Deactivated += (_, _) => remembered = workspace().ActivePane;
        window.Activated += (_, _) =>
        {
            var saved = remembered;
            remembered = null;
            if (saved is null) return;
            // Nach WPFs eigener Fokus-Wiederherstellung (und deren Fokus-Anforderungen auf Input-Priorität) ausführen –
            // und ein zweites Mal etwas später: Fokus-Meldungen des Terminals (WebView2, eigener Prozess) kommen verzögert.
            void Restore()
            {
                var ws = workspace();
                if (!window.IsActive || !ws.Panes.Contains(saved) || MouseButtonDown()) return;
                // Richtiger Bereich aktiv und die Tastatur nicht in einem anderen Bereich (z. B. im Baum) ⇒ nichts tun
                var focusedPane = PaneOf(System.Windows.Input.Keyboard.FocusedElement as DependencyObject);
                if (ws.ActivePane == saved && (focusedPane is null || focusedPane == saved)) return;
                ws.ActivePane = saved;
                saved.SelectedTab?.RequestFocus();
            }
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background, Restore);
            var later = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(300) };
            var clicked = false;
            var activatedAt = DateTime.UtcNow;
            void OnMouse(object? s, System.Windows.Input.MouseButtonEventArgs e) => clicked = true;
            window.PreviewMouseDown += OnMouse;
            later.Tick += (_, _) =>
            {
                later.Stop();
                window.PreviewMouseDown -= OnMouse;
                if (!clicked && Views.TerminalView.LastClickUtc < activatedAt) Restore(); // inzwischen bewusst woanders hingeklickt ⇒ nichts überschreiben
            };
            later.Start();
        };
    }

    private static PaneViewModel? PaneOf(DependencyObject? d)
    {
        for (; d is not null; d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is Views.PaneView { DataContext: PaneViewModel pane }) return pane;
        return null;
    }

    private static bool MouseButtonDown() =>
        (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}

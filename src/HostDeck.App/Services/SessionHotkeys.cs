using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using HostDeck.Desktop;

namespace HostDeck.App.Services;

/// <summary>
/// Hat eine RDP-Sitzung den Tastaturfokus, gehen alle Tasten an den entfernten Rechner – HostDeck-Kürzel kommen nie an.
/// Daher meldet HostDeck einige Kürzel bei Windows an (RegisterHotKey), aber nur solange ein HostDeck-Fenster vorne ist
/// (Vordergrundfenster laut Windows – die WPF-Aktivierung ist bei fokussierter RDP-Sitzung unzuverlässig).
/// So wirken sie auch aus einer Sitzung heraus, ohne andere Programme zu stören:
/// Strg+Umschalt+K (Schnellsuche), Strg+Umschalt+W (Tab schließen), Strg+Alt+L (Sperren), Strg+Alt+→ (nächster Bereich).
/// Dazu wie bei VMware: linke Strg + linke Alt drücken und loslassen (ohne andere Taste) ⇒ Tastatur aus der Sitzung lösen.
/// AltGr (intern Strg + rechte Alt) löst dabei nie aus.
/// <para>RDP: Die Windows-RDP-Komponente setzt beim Fokus einen eigenen Low-Level-Tastatur-Hook, der vor älteren Hooks
/// läuft und Tasten nicht weiterreicht – dann sah HostDeck weder Strg+Alt noch die angemeldeten Kürzel. Darum setzt sich
/// HostDecks Hook regelmäßig neu an die Spitze (<see cref="Reassert"/>) und erkennt die Kürzel dort auch selbst.</para>
/// </summary>
internal sealed class SessionHotkeys : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModNoRepeat = 0x4000;

    // Register = auch bei Windows anmelden (RegisterHotKey). Strg+Alt-Kürzel nicht: Windows löst sie auch für AltGr aus
    // (AltGr+L = „ł“ auf polnischer/tschechischer Tastatur hätte HostDeck gesperrt) – die erkennt nur der eigene Hook,
    // der AltGr (rechte Alt) ausschließt.
    private static readonly (int Id, uint Mods, uint Key, string Action, bool Register)[] Keys =
    [
        (2, ModControl | ModShift, 0x4B, "ctrl+shift+k", true),         // Strg+Umschalt+K
        (3, ModControl | ModAlt, 0x4C, "ctrl+alt+l", false),            // Strg+Alt+L
        (4, ModControl | ModAlt, 0x27, "ctrl+alt+arrowright", false),   // Strg+Alt+→
        (5, ModControl | ModShift, 0x57, "ctrl+shift+w", true),         // Strg+Umschalt+W: aktuellen Tab schließen – auch aus RDP/Terminal
    ];
    private static readonly HashSet<int> _registrationFailureLogged = [];

    private readonly IntPtr _hwnd;
    private readonly Action<string> _handler;
    private readonly HwndSource? _source;
    private bool _registered;
    private readonly System.Windows.Threading.DispatcherTimer _reassertTimer;
    private static SessionHotkeys? _current;
    private readonly HashSet<int> _firedKeys = [];
    private readonly HashSet<int> _modifiers = [];   // gedrückte Strg/Alt/Umschalt/Win-Tasten (links/rechts getrennt) // Kürzel per Hook ausgelöst ⇒ Tastenwiederholung ignorieren bis Loslassen

    public SessionHotkeys(Window owner, Action<string> handler)
    {
        _hwnd = new WindowInteropHelper(owner).EnsureHandle();
        _handler = handler;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(Hook);
        // Aktiv/inaktiv nach dem Vordergrundfenster von Windows – nicht nach WPF: Hat das RDP-Steuerelement den Fokus,
        // meldet WPF das Fenster mitunter als inaktiv (Application.Deactivated), obwohl HostDeck vorne ist. Dann waren
        // Hook und Kürzel abgemeldet und Strg+Alt kam aus der RDP-Sitzung nie an.
        Application.Current.Activated += OnActivated;
        _foregroundProc = (_, _, _, _, _, _, _) => UpdateState();
        _foregroundHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _foregroundProc, 0, 0, WinEventOutOfContext);
        // Strg+Alt+Entf, Sperren, UAC: Das Loslassen von Strg/Alt passiert auf dem sicheren Desktop, den der Hook nicht
        // sieht – ohne Zurücksetzen gälten Strg+Alt als weiter gedrückt und ein einfaches „l“ sperrte HostDeck
        _desktopProc = (_, _, _, _, _, _, _) => ResetKeyState();
        _desktopHook = SetWinEventHook(EventSystemDesktopSwitch, EventSystemDesktopSwitch, IntPtr.Zero, _desktopProc, 0, 0, WinEventOutOfContext);
        _current = this;
        _reassertTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _reassertTimer.Tick += (_, _) => Reassert();
        UpdateState();
    }

    // ---- Vordergrund (Windows) statt WPF-Aktivierung -----------------------------------------------------

    private const uint EventSystemForeground = 0x0003, EventSystemDesktopSwitch = 0x0020, WinEventOutOfContext = 0x0000;
    private readonly WinEventProc _desktopProc;
    private readonly IntPtr _desktopHook;

    /// <summary>Gemerkte gedrückte Zusatztasten vergessen (danach zählt nur, was ab jetzt gedrückt wird).</summary>
    private void ResetKeyState()
    {
        _modifiers.Clear();
        _firedKeys.Clear();
        _ctrl = _alt = _spoiled = false;
    }
    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    private readonly WinEventProc _foregroundProc;
    private readonly IntPtr _foregroundHook;

    /// <summary>Ist ein Fenster dieses Programms vorne (auch wenn eine eingebettete RDP-Sitzung den Fokus hat)?</summary>
    private static bool ForegroundIsOurs()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        GetWindowThreadProcessId(foreground, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>Das HostDeck-Fenster, das Windows gerade vorne hat (Haupt-, Sitzungs- oder Dialogfenster) – sonst null.</summary>
    public static Window? ForegroundWindow()
    {
        if (Application.Current is not { } app) return null;
        var root = GetAncestor(GetForegroundWindow(), GaRoot);
        if (root == IntPtr.Zero) return null;
        return app.Windows.OfType<Window>().FirstOrDefault(w => new WindowInteropHelper(w).Handle == root);
    }

    private void UpdateState()
    {
        if (ForegroundIsOurs())
        {
            if (_registered) Reassert(); else Register();
        }
        else
        {
            Unregister();
        }
    }

    /// <summary>
    /// HostDecks Hook wieder als ersten in die Kette setzen (z. B. nachdem eine RDP-Sitzung den Fokus bekam und ihren
    /// eigenen Hook gesetzt hat). Erst den neuen setzen, dann den alten entfernen – so geht kein Tastendruck verloren.
    /// </summary>
    public static void Reassert()
    {
        if (_current is not { _registered: true } self) return;
        var old = self._hook;
        var fresh = SetWindowsHookEx(WhKeyboardLl, self._proc!, GetModuleHandle(null), 0);
        if (fresh == IntPtr.Zero) return;
        self._hook = fresh;
        if (old != IntPtr.Zero) UnhookWindowsHookEx(old);
    }

    /// <summary>
    /// Nur im Haupt- bzw. Sitzungsfenster und ohne offenen Dialog (Host-Key-, Passwort-, Bestätigungsdialog …) und nie
    /// während der Sperre – sonst ließe sich z. B. der Tab unter einer offenen Rückfrage schließen.
    /// </summary>
    private static bool MayAct()
    {
        if (Application.Current is not { } app) return false;
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) return false;
        if (app.Windows.OfType<Views.LockWindow>().Any(w => w.IsVisible)) return false;
        return ForegroundWindow() is Views.MainWindow or Views.SessionWindow;
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        // Windows entfernt einen Low-Level-Hook still, wenn er einmal zu langsam war ⇒ bei jeder Aktivierung neu setzen
        RemoveReleaseHook();
        UpdateState();
        if (_registered) InstallReleaseHook();
    }

    private void Register()
    {
        if (_registered) return;
        _registered = true;
        InstallReleaseHook();
        _reassertTimer.Start();
        foreach (var k in Keys.Where(k => k.Register))
            if (!RegisterHotKey(_hwnd, k.Id, k.Mods | ModNoRepeat, k.Key) && _registrationFailureLogged.Add(k.Id))
                Log.Info($"Hotkey {k.Action} could not be registered (used by another program).");
    }

    private void Unregister()
    {
        if (!_registered) return;
        _registered = false;
        _reassertTimer.Stop();
        RemoveReleaseHook();
        foreach (var k in Keys.Where(k => k.Register)) UnregisterHotKey(_hwnd, k.Id);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey) return IntPtr.Zero;
        var id = wParam.ToInt32();
        var match = Keys.FirstOrDefault(k => k.Id == id);
        if (match.Action is null || !MayAct()) return IntPtr.Zero; // nur „verbrauchen“, wenn HostDeck wirklich handelt
        handled = true;
        _handler(match.Action);
        return IntPtr.Zero;
    }

    // ---- Strg+Alt (links) allein: Tastatur freigeben -----------------------------------------------------
    // Low-Level-Hook nur, solange HostDeck aktiv ist. Er wertet ausschließlich linke Strg/Alt aus, speichert nichts und
    // reicht jede Taste unverändert weiter.

    private const int WhKeyboardLl = 13, WmKeyDown = 0x100, WmKeyUp = 0x101, WmSysKeyDown = 0x104, WmSysKeyUp = 0x105;
    private const int VkLControl = 0xA2, VkLMenu = 0xA4;
    private delegate IntPtr LowLevelProc(int code, IntPtr wParam, IntPtr lParam);
    private LowLevelProc? _proc;
    private IntPtr _hook;
    private bool _ctrl, _alt, _spoiled;

    private void InstallReleaseHook()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = KeyboardProc;
        _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
        ResetKeyState();
    }

    private void RemoveReleaseHook()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr KeyboardProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var vk = Marshal.ReadInt32(lParam);
            var injected = (Marshal.ReadInt32(lParam, 8) & 0x10) != 0; // LLKHF_INJECTED: von Programmen erzeugt ⇒ ignorieren
            if (injected) return CallNextHookEx(_hook, code, wParam, lParam);
            var msg = wParam.ToInt32();
            var down = msg is WmKeyDown or WmSysKeyDown;
            var up = msg is WmKeyUp or WmSysKeyUp;
            if (up) _firedKeys.Remove(vk);
            if (vk is >= 0xA0 and <= 0xA5 or 0x5B or 0x5C)
            {
                if (down) _modifiers.Add(vk);
                else if (up) _modifiers.Remove(vk);
            }

            // Angemeldete Kürzel (Strg+Umschalt+K …) selbst erkennen: Eine RDP-Sitzung würde sie sonst verschlucken,
            // bevor Windows sie als Hotkey meldet. Ausgeführt ⇒ Taste nicht weiterreichen (geht nicht an den Remote-PC).
            if (down && KeyFor(vk) is { } hotkey)
            {
                if (_firedKeys.Contains(vk)) return 1; // gedrückt gehalten
                if (MayAct())
                {
                    _firedKeys.Add(vk);
                    _spoiled = true;
                    Application.Current?.Dispatcher.BeginInvoke(() => { if (MayAct()) _handler(hotkey); });
                    return 1;
                }
            }

            if (vk == VkLControl || vk == VkLMenu)
            {
                if (down)
                {
                    if (!_ctrl && !_alt) _spoiled = false; // neue Kombination beginnt
                    if (vk == VkLControl) _ctrl = true; else _alt = true;
                }
                else if (up)
                {
                    var complete = _ctrl && _alt && !_spoiled;
                    if (vk == VkLControl) _ctrl = false; else _alt = false;
                    if (complete)
                    {
                        _spoiled = true; // nur einmal pro Druck
                        Application.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            if (MayAct()) _handler("release");
                        });
                    }
                }
            }
            else if (down && (_ctrl || _alt))
            {
                _spoiled = true; // andere Taste dazwischen (z. B. Strg+Alt+Entf, AltGr-Zeichen, Strg+Alt+L) ⇒ nicht auslösen
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>
    /// Kürzel zur gerade gedrückten Taste – nur mit exakt den passenden Strg/Alt/Umschalt-Tasten. Die Zusatztasten
    /// verfolgt der Hook selbst: Hat die RDP-Sitzung sie verschluckt, meldet Windows sie sonst als „nicht gedrückt“.
    /// </summary>
    private string? KeyFor(int vk)
    {
        if (_modifiers.Contains(0x5B) || _modifiers.Contains(0x5C)) return null; // Windows-Taste
        if (_modifiers.Contains(0xA5)) return null;                               // rechte Alt = AltGr (Zeichen, nie Kürzel)
        uint mods = 0;
        if (_modifiers.Contains(0xA2) || _modifiers.Contains(0xA3)) mods |= ModControl;
        if (_modifiers.Contains(0xA4)) mods |= ModAlt;
        if (_modifiers.Contains(0xA0) || _modifiers.Contains(0xA1)) mods |= ModShift;
        foreach (var k in Keys)
            if (k.Key == (uint)vk && k.Mods == mods) return k.Action;
        return null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    public void Dispose()
    {
        Unregister();
        if (_current == this) _current = null;
        _source?.RemoveHook(Hook);
        Application.Current.Activated -= OnActivated;
        if (_foregroundHook != IntPtr.Zero) UnhookWinEvent(_foregroundHook);
        if (_desktopHook != IntPtr.Zero) UnhookWinEvent(_desktopHook);
    }

    private const uint GaRoot = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc proc, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}

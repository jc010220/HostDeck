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
            // Nach WPFs eigener Fokus-Wiederherstellung (und deren Fokus-Anforderungen auf Input-Priorität) ausführen
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                var ws = workspace();
                if (ws.ActivePane == saved || !ws.Panes.Contains(saved) || MouseButtonDown()) return;
                ws.ActivePane = saved;
                saved.SelectedTab?.RequestFocus();
            });
        };
    }

    private static bool MouseButtonDown() =>
        (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}

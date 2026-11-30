using System.Windows;
using System.Windows.Input;
using HostDeck.Presentation.Search;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.App.Views;

/// <summary>Schnellsuche (Strg+K). Eigenes Fenster ⇒ liegt auch über RDP-/Terminal-HWNDs.</summary>
public partial class CommandPaletteWindow : Window
{
    private readonly MainViewModel _main;
    private bool _closing;

    public CommandPaletteWindow(MainViewModel main, Window owner)
    {
        _main = main;
        Owner = owner;
        DataContext = main.Palette;
        InitializeComponent();

        main.Palette.Query = "";
        main.Palette.Refresh();
        Loaded += (_, _) =>
        {
            // oben mittig über dem Fenster. Achtung: Bei maximiertem Fenster liefern Left/Top die Werte des
            // NICHT maximierten Fensters ⇒ dann den tatsächlich belegten Bildschirmbereich verwenden.
            var bounds = VisibleBounds(owner);
            Left = bounds.Left + (bounds.Width - ActualWidth) / 2;
            Top = bounds.Top + 70;
            QueryBox.Focus();
        };
    }

    private static Rect VisibleBounds(Window owner)
    {
        if (owner.WindowState != WindowState.Maximized)
            return new Rect(owner.Left, owner.Top, owner.ActualWidth, owner.ActualHeight);
        var handle = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        var area = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;       // physische Pixel
        var toDip = PresentationSource.FromVisual(owner)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var topLeft = toDip.Transform(new Point(area.Left, area.Top));
        var bottomRight = toDip.Transform(new Point(area.Right, area.Bottom));
        return new Rect(topLeft, bottomRight);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var palette = _main.Palette;
        switch (e.Key)
        {
            case Key.Escape: CloseSafe(); break;
            case Key.Down: palette.MoveSelection(+1); Scroll(); break;
            case Key.Up: palette.MoveSelection(-1); Scroll(); break;
            case Key.PageDown: palette.MoveSelection(+8); Scroll(); break;
            case Key.PageUp: palette.MoveSelection(-8); Scroll(); break;
            case Key.Enter when Keyboard.Modifiers.HasFlag(ModifierKeys.Alt):
                Reveal(palette.Selected);
                break;
            case Key.Enter:
                Execute(palette.Selected, split: Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                break;
            case Key.System when e.SystemKey == Key.Enter: // Alt+Enter kommt als SystemKey
                Reveal(palette.Selected);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Scroll()
    {
        if (ResultList.SelectedItem is { } item) ResultList.ScrollIntoView(item);
    }

    private void OnResultClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && ResultList.SelectedItem is PaletteItem item)
            Execute(item, split: Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    private void Execute(PaletteItem? item, bool split)
    {
        if (item is null) return;
        CloseSafe();
        _main.ExecutePaletteItem(item, split);
    }

    private void Reveal(PaletteItem? item)
    {
        if (item?.Connection is null) return;
        CloseSafe();
        _main.SessionTree.FilterText = "";
        if (_main.SessionTree.FindByNode(item.Connection) is { } treeItem) _main.RevealInTree(treeItem);
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (_closing) return;
        // Erst nach dem Fensterwechsel entscheiden, wer jetzt vorne ist:
        // • Klick in HostDeck selbst (leere Fläche, Terminal, Baum): normal schließen – der Besitzer bleibt, sonst schiebt
        //   Windows das Hauptfenster beim Schließen nach hinten.
        // • Klick in ein anderes Programm: Besitzer vorher lösen, sonst holt Windows HostDeck bzw. schiebt es ganz nach hinten.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            if (_closing) return;
            if (!ForegroundIsOurs()) Owner = null;
            CloseSafe();
        });
    }

    private static bool ForegroundIsOurs()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        GetWindowThreadProcessId(foreground, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    private void CloseSafe()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }
}

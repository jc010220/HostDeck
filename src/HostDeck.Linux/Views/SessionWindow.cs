using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Views;

/// <summary>Zusätzliches Session-Fenster (z. B. auf dem zweiten Monitor).</summary>
public sealed class SessionWindow : Window
{
    private static readonly List<SessionWindow> OpenWindows = [];
    public static IReadOnlyList<SessionWindow> Open => OpenWindows;

    private readonly WorkspaceViewModel _workspace;

    public SessionWindow(MainViewModel main, WorkspaceViewModel workspace)
    {
        _workspace = workspace;
        Width = 1100;
        Height = 720;
        MinWidth = 500;
        MinHeight = 320;
        var view = new SplitWorkspace { Margin = new Thickness(6) };
        view.Attach(main, workspace);
        Content = view;
        OpenWindows.Add(this);

        Activated += (_, _) => main.FocusedWorkspace = workspace;
        workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(WorkspaceViewModel.ActiveTab) or nameof(WorkspaceViewModel.TabCount)) UpdateTitle();
            if (e.PropertyName == nameof(WorkspaceViewModel.TabCount) && workspace.TabCount == 0) Close(); // letzter Tab weg
        };
        if (workspace.Placement is { } p && p.Width >= MinWidth && p.Height >= MinHeight)
        {
            Width = p.Width;
            Height = p.Height;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint((int)p.Left, (int)p.Top);
            if (p.Maximized) Opened += (_, _) => WindowState = WindowState.Maximized;
        }
        Closing += (_, _) => workspace.Placement = new HostDeck.Presentation.Services.WindowPlacement
        {
            Left = Position.X, Top = Position.Y, Width = Width, Height = Height, Maximized = WindowState == WindowState.Maximized,
        };
        Closed += (_, _) =>
        {
            OpenWindows.Remove(this);
            main.CloseDetachedWorkspace(workspace);
        };
        AddHandler(PointerPressedEvent, (_, _) => Controls.RdpView.ReleaseKeyboard(this), RoutingStrategies.Tunnel, handledEventsToo: true);
        // Dieselben App-Kürzel wie im Hauptfenster
        AddHandler(KeyDownEvent, (s, e) => (App.MainWindowInstance)?.OnPreviewKeyDown(s, e), RoutingStrategies.Tunnel);
        UpdateTitle();
    }

    private void UpdateTitle() => Title = _workspace.ActiveTab is { } t ? $"{t.Title} – HostDeck" : "HostDeck";
}

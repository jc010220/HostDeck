using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Views;

/// <summary>
/// Ein Bereich des Arbeitsbereichs: Tab-Leiste + Inhalte. Die Inhalte ALLER Tabs bleiben im visuellen Baum (nur der
/// gewählte ist sichtbar) – so verlieren Terminal und eingebettete RDP-Fenster beim Umschalten nichts.
/// </summary>
public sealed class PaneView : Border
{
    private readonly MainViewModel _main;
    private readonly WorkspaceViewModel _workspace;
    private readonly PaneViewModel _pane;
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(4, 4, 4, 0) };
    private readonly Panel _content = new();
    private readonly Dictionary<SessionTabViewModel, (Control Header, Control View)> _tabs = [];
    private readonly Control _empty;

    private static readonly IBrush ActiveBorder = new SolidColorBrush(Color.Parse("#3584E4"));
    private static readonly IBrush InactiveBorder = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));
    private static readonly IBrush SelectedTab = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));

    public PaneView(MainViewModel main, WorkspaceViewModel workspace, PaneViewModel pane)
    {
        _main = main;
        _workspace = workspace;
        _pane = pane;
        DataContext = pane;
        Margin = new Thickness(2);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        _empty = new TextBlock
        {
            Text = "No session\nDouble-click a connection, drag it here\nor use quick connect (Ctrl+L)",
            TextAlignment = TextAlignment.Center, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var scroller = new ScrollViewer
        {
            Content = _strip, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        grid.Children.Add(scroller);
        Grid.SetRow(_content, 1);
        grid.Children.Add(_content);
        Grid.SetRowSpan(_empty, 2);
        grid.Children.Add(_empty);
        Child = grid;

        AddHandler(PointerPressedEvent, (_, _) => Activate(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        GotFocus += (_, _) => Activate();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        pane.Tabs.CollectionChanged += OnTabsChanged;
        pane.PropertyChanged += OnPanePropertyChanged;
        foreach (var tab in pane.Tabs) AddTab(tab);
        Update();
    }

    private void Activate() => _workspace.ActivePane = _pane;

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PaneViewModel.SelectedTab) or nameof(PaneViewModel.IsActive)) Update();
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var gone in _tabs.Keys.Where(t => !_pane.Tabs.Contains(t)).ToList())
        {
            var (header, view) = _tabs[gone];
            _strip.Children.Remove(header);
            _content.Children.Remove(view);
            _tabs.Remove(gone);
            (view as IDisposable)?.Dispose();
        }
        foreach (var tab in _pane.Tabs.Where(t => !_tabs.ContainsKey(t)).ToList()) AddTab(tab);
        // Reihenfolge der Köpfe an das Modell anpassen (Tabs verschoben)
        for (var i = 0; i < _pane.Tabs.Count; i++)
        {
            var header = _tabs[_pane.Tabs[i]].Header;
            var current = _strip.Children.IndexOf(header);
            if (current != i) { _strip.Children.RemoveAt(current); _strip.Children.Insert(i, header); }
        }
        Update();
    }

    private void AddTab(SessionTabViewModel tab)
    {
        var header = CreateHeader(tab);
        var view = new SessionView(tab);
        _tabs[tab] = (header, view);
        _strip.Children.Add(header);
        _content.Children.Add(view);
    }

    private void Update()
    {
        BorderBrush = _pane.IsActive ? ActiveBorder : InactiveBorder;
        _empty.IsVisible = _pane.Tabs.Count == 0;
        foreach (var (tab, (header, view)) in _tabs)
        {
            var selected = tab == _pane.SelectedTab;
            view.IsVisible = selected;
            ((Border)header).Background = selected ? SelectedTab : Brushes.Transparent;
        }
    }

    private Control CreateHeader(SessionTabViewModel tab)
    {
        var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis };
        var transient = new TextBlock { Text = " •", Foreground = ActiveBorder, VerticalAlignment = VerticalAlignment.Center, IsVisible = tab.IsTransient };
        ToolTip.SetTip(transient, "Quick connect (not saved)");
        var close = new Button
        {
            Content = "✕", Padding = new Thickness(4, 0), Margin = new Thickness(4, 0, 0, 0), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Focusable = false, FontSize = 11, Command = tab.RequestCloseCommand,
        };
        ToolTip.SetTip(close, "Close (Ctrl+Shift+W, middle-click)");
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(dot);
        panel.Children.Add(new TextBlock { Text = HostDeck.Linux.TreeIconConverter.Glyph(tab.Protocol), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(title);
        panel.Children.Add(transient);
        panel.Children.Add(close);
        var border = new Border { Padding = new Thickness(10, 5, 4, 5), CornerRadius = new CornerRadius(6, 6, 0, 0), Child = panel, Background = Brushes.Transparent };
        ToolTip.SetTip(border, tab.ToolTip);

        void Refresh()
        {
            title.Text = tab.Title;
            transient.IsVisible = tab.IsTransient;
            ToolTip.SetTip(border, tab.ToolTip);
            dot.IsVisible = tab.HasEngine;
            dot.Fill = tab.State switch
            {
                SessionState.Connected => new SolidColorBrush(Color.Parse("#16C60C")),
                SessionState.Connecting => new SolidColorBrush(Color.Parse("#F7B500")),
                SessionState.Failed => new SolidColorBrush(Color.Parse("#E81123")),
                _ => new SolidColorBrush(Color.Parse("#888888")),
            };
        }
        tab.PropertyChanged += (_, _) => Refresh();
        Refresh();

        border.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(border);
            if (point.Properties.IsLeftButtonPressed)
            {
                if (e.ClickCount == 2) tab.ReconnectIfClosedCommand.Execute(null);
                else _pane.SelectedTab = tab;
                _dragTab = tab;
                _dragStart = e.GetPosition(this);
                _dragPress = e;
            }
        };
        border.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Middle) { _workspace.Close(tab); e.Handled = true; }
            _dragTab = null;
        };
        border.PointerMoved += async (_, e) =>
        {
            if (_dragTab != tab || !e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;
            var delta = e.GetPosition(this) - _dragStart;
            if (Math.Abs(delta.X) < 8 && Math.Abs(delta.Y) < 8) return;
            _dragTab = null;
            if (_dragPress is not { } press) return;
            _dragPress = null;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(TabFormat, tab.TabId.ToString()));
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        };

        var menu = new ContextMenu();
        MenuItem Item(string header, System.Windows.Input.ICommand command, bool visible = true)
        {
            var item = new MenuItem { Header = header, Command = command, IsVisible = visible };
            menu.Items.Add(item);
            return item;
        }
        Item("Cancel connecting", tab.CancelConnectCommand, tab.IsConnecting);
        Item("Open in new window", tab.RequestDetachCommand);
        Item("Reconnect", tab.ReconnectCommand, tab.HasEngine);
        var multi = new MenuItem { Header = "Receives multi-exec input", ToggleType = MenuItemToggleType.CheckBox, IsChecked = tab.IsMultiExecutionTarget, IsVisible = tab.IsTerminal };
        multi.Click += (_, _) => tab.IsMultiExecutionTarget = !tab.IsMultiExecutionTarget;
        menu.Items.Add(multi);
        menu.Items.Add(new Separator());
        Item("Close", tab.RequestCloseCommand).InputGesture = new KeyGesture(Key.W, KeyModifiers.Control | KeyModifiers.Shift);
        Item("Save as connection", tab.RequestSaveCommand, tab.IsTransient);
        menu.Opening += (_, _) =>
        {
            ((MenuItem)menu.Items[0]!).IsVisible = tab.IsConnecting;
            ((MenuItem)menu.Items[2]!).IsVisible = tab.HasEngine;
            multi.IsChecked = tab.IsMultiExecutionTarget;
        };
        border.ContextMenu = menu;
        return border;
    }

    // ---- Ziehen: Tabs zwischen Bereichen, Verbindungen aus dem Baum ------------------------------------

    internal static readonly DataFormat<string> TabFormat = DataFormat.CreateStringApplicationFormat("hostdeck-tab");
    internal static readonly DataFormat<string> TreeItemFormat = DataFormat.CreateStringApplicationFormat("hostdeck-tree-item");

    private SessionTabViewModel? _dragTab;
    private PointerPressedEventArgs? _dragPress;
    private Point _dragStart;

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(TabFormat) ? DragDropEffects.Move
            : e.DataTransfer.Contains(TreeItemFormat) ? DragDropEffects.Link
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(TabFormat) is { } tabId && FindTab(tabId) is { } tab)
        {
            if (!_workspace.AllTabs.Contains(tab)) _main.MoveTabToWorkspace(tab, _workspace, _pane); // aus einem anderen Fenster
            else _workspace.MoveTab(tab, _pane);
        }
        else if (e.DataTransfer.TryGetValue(TreeItemFormat) is { } nodeIds)
        {
            // Ein oder mehrere Einträge aus dem Baum ⇒ alle hier öffnen
            foreach (var item in MainWindow.DraggedItems(_main, nodeIds)) _main.OpenInPane(item, _pane);
        }
        e.Handled = true;
    }

    private SessionTabViewModel? FindTab(string id) =>
        _main.AllWorkspaces.SelectMany(w => w.AllTabs).FirstOrDefault(t => t.TabId.ToString() == id);
}

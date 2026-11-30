using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HostDeck.Presentation.Search;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Views;

/// <summary>Schnellsuche (Strg+K): Enter verbindet, Strg+Enter im Split, Alt+Enter zeigt im Baum.</summary>
public sealed class CommandPaletteWindow : Window
{
    public static bool IsOpen { get; private set; }

    private readonly MainViewModel _main;
    private readonly TextBox _query;
    private readonly ListBox _results;
    private bool _closing;

    public CommandPaletteWindow(MainViewModel main)
    {
        _main = main;
        DataContext = main.Palette;
        Width = 640;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowDecorations = WindowDecorations.BorderOnly;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = false;

        _query = new TextBox { FontSize = 16, PlaceholderText = "Search connections, folders, tags …  ( > commands )" };
        _query.Bind(TextBox.TextProperty, new Binding(nameof(CommandPaletteViewModel.Query)) { Mode = BindingMode.TwoWay });
        _results = new ListBox
        {
            MaxHeight = 440, Margin = new Thickness(0, 8, 0, 0),
            ItemTemplate = new FuncDataTemplate<PaletteItem>((item, _) => ItemView(item)),
        };
        _results.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(CommandPaletteViewModel.Results)));
        _results.Bind(Avalonia.Controls.Primitives.SelectingItemsControl.SelectedItemProperty, new Binding(nameof(CommandPaletteViewModel.Selected)) { Mode = BindingMode.TwoWay });
        _results.Tapped += (_, e) =>
        {
            if (_results.SelectedItem is PaletteItem item) Execute(item, split: e.KeyModifiers.HasFlag(KeyModifiers.Control));
        };
        var hint = new TextBlock
        {
            Text = "Enter connect · Ctrl+Enter split view · Alt+Enter show in tree · Esc close", FontSize = 11, Opacity = 0.55, Margin = new Thickness(2, 8, 0, 0),
        };
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(_query);
        panel.Children.Add(_results);
        panel.Children.Add(hint);
        Content = panel;

        main.Palette.Query = "";
        main.Palette.Refresh();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) =>
        {
            IsOpen = true;
            if (Owner is Window owner)
                Position = new PixelPoint(owner.Position.X + (int)((owner.Bounds.Width - Bounds.Width) / 2 * owner.RenderScaling), owner.Position.Y + (int)(70 * owner.RenderScaling));
            _query.Focus();
        };
        Closed += (_, _) => IsOpen = false;
        // Klick woandershin ⇒ schließen (wie unter Windows)
        Deactivated += (_, _) => Dispatcher.UIThread.Post(CloseSafe, DispatcherPriority.Background);
    }

    private static Control ItemView(PaletteItem? item)
    {
        if (item is null) return new TextBlock();
        var dock = new DockPanel { Margin = new Thickness(0, 2) };
        var icon = new TextBlock { Text = HostDeck.Linux.TreeIconConverter.Glyph(item.Protocol), Width = 28, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        var badge = new TextBlock { Text = item.Badge, FontSize = 10, Opacity = 0.6, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(badge, Dock.Right);
        dock.Children.Add(badge);
        if (item.IsFavorite)
        {
            var star = new TextBlock { Text = "★", Foreground = new SolidColorBrush(Color.Parse("#F7B500")), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(star, Dock.Right);
            dock.Children.Add(star);
        }
        var texts = new StackPanel();
        texts.Children.Add(new TextBlock { Text = item.Title, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        if (item.Subtitle.Length > 0) texts.Children.Add(new TextBlock { Text = item.Subtitle, FontSize = 11, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis });
        dock.Children.Add(texts);
        return dock;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var palette = _main.Palette;
        switch (e.Key)
        {
            case Key.Escape: CloseSafe(); break;
            case Key.Down: palette.MoveSelection(+1); Scroll(); break;
            case Key.Up: palette.MoveSelection(-1); Scroll(); break;
            case Key.PageDown: palette.MoveSelection(+8); Scroll(); break;
            case Key.PageUp: palette.MoveSelection(-8); Scroll(); break;
            case Key.Enter when e.KeyModifiers.HasFlag(KeyModifiers.Alt): Reveal(palette.Selected); break;
            case Key.Enter: Execute(palette.Selected, split: e.KeyModifiers.HasFlag(KeyModifiers.Control)); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Scroll()
    {
        if (_results.SelectedItem is { } item) _results.ScrollIntoView(item);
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

    private void CloseSafe()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }
}

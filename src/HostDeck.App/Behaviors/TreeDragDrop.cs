using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.App.Behaviors;

/// <summary>
/// Drag &amp; Drop im Session-Tree: <c>behaviors:TreeDragDrop.ViewModel="{Binding SessionTree}"</c>.
/// Oberes/unteres Viertel eines Eintrags ⇒ davor/dahinter, Mitte eines Ordners ⇒ hinein.
/// Gehört der gezogene Eintrag zur Mehrfachauswahl, wird die ganze Auswahl verschoben.
/// Ziehen auf einen Workspace-Bereich öffnet die Verbindung(en) dort (siehe PaneView).
/// </summary>
public static class TreeDragDrop
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.RegisterAttached(
        "ViewModel", typeof(SessionTreeViewModel), typeof(TreeDragDrop), new PropertyMetadata(null, OnViewModelChanged));

    public static SessionTreeViewModel? GetViewModel(DependencyObject d) => (SessionTreeViewModel?)d.GetValue(ViewModelProperty);
    public static void SetViewModel(DependencyObject d, SessionTreeViewModel? value) => d.SetValue(ViewModelProperty, value);

    private static Point _dragStart;
    private static TreeItemViewModel? _dragItem;
    private static DropAdorner? _adorner;

    /// <summary>Ziehvorgang beendet (abgelegt oder abgebrochen) – die Maus-loslassen-Nachricht kommt dann nicht mehr an.</summary>
    public static event Action? DragFinished;

    /// <summary>Datenformat für mehrere gezogene Einträge (zusätzlich zum einzelnen <see cref="TreeItemViewModel"/>).</summary>
    public static readonly string ManyFormat = "HostDeck.TreeItems";

    public static IReadOnlyList<TreeItemViewModel>? DraggedItems(IDataObject data) =>
        data.GetData(ManyFormat) as TreeItemViewModel[]
        ?? (data.GetData(typeof(TreeItemViewModel)) is TreeItemViewModel single ? [single] : null);

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TreeView tree || e.OldValue is not null) return;
        tree.AllowDrop = true;
        tree.PreviewMouseLeftButtonDown += (_, args) =>
        {
            _dragStart = args.GetPosition(tree);
            _dragItem = ItemAt(args.OriginalSource as DependencyObject)?.DataContext as TreeItemViewModel;
        };
        tree.PreviewMouseMove += OnMouseMove;
        tree.DragOver += OnDragOver;
        tree.DragLeave += (_, _) => ClearAdorner();
        tree.Drop += OnDrop;
    }

    private static void OnMouseMove(object sender, MouseEventArgs e)
    {
        var tree = (TreeView)sender;
        if (e.LeftButton != MouseButtonState.Pressed || _dragItem is null) return;
        var delta = e.GetPosition(tree) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var item = _dragItem;
        _dragItem = null;
        if (GetViewModel(tree) is not { } vm) return;
        var items = vm.MoveSet(item);
        var data = new DataObject(typeof(TreeItemViewModel), item);
        data.SetData(ManyFormat, items.ToArray());
        try { DragDrop.DoDragDrop(tree, data, DragDropEffects.Move | DragDropEffects.Link); }
        finally
        {
            ClearAdorner();
            DragFinished?.Invoke();
        }
    }

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        var tree = (TreeView)sender;
        e.Handled = true;
        if (GetViewModel(tree) is not { } vm || DraggedItems(e.Data) is not { } sources)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        var (container, target, position) = HitTest(tree, e);
        var allowed = vm.CanMove(sources, target, position);
        e.Effects = allowed ? DragDropEffects.Move : DragDropEffects.None;
        AutoScroll(tree, e);
        AutoExpand(target, position);

        if (allowed && container is not null) ShowAdorner(container, position, sources.Count);
        else ClearAdorner();
    }

    private static void OnDrop(object sender, DragEventArgs e)
    {
        var tree = (TreeView)sender;
        ClearAdorner();
        _hoverFolder = null;
        if (GetViewModel(tree) is not { } vm || DraggedItems(e.Data) is not { } sources) return;
        var (_, target, position) = HitTest(tree, e);
        if (vm.Move(sources, target, position))
        {
            sources[0].IsSelected = true;
            FocusItem(tree, sources[0]);
        }
        e.Handled = true;
    }

    // Kurz über einem zugeklappten Ordner verweilen ⇒ er klappt auf (wie im Explorer)
    private static TreeItemViewModel? _hoverFolder;
    private static DateTime _hoverSince;

    private static void AutoExpand(TreeItemViewModel? target, DropPosition position)
    {
        if (target is not { IsFolder: true, IsExpanded: false } || position != DropPosition.Into)
        {
            _hoverFolder = null;
            return;
        }
        if (_hoverFolder != target)
        {
            _hoverFolder = target;
            _hoverSince = DateTime.UtcNow;
        }
        else if (DateTime.UtcNow - _hoverSince > TimeSpan.FromMilliseconds(700))
        {
            target.IsExpanded = true;
            _hoverFolder = null;
        }
    }

    /// <summary>Eintrag nach dem Verschieben sichtbar machen und fokussieren (Tastatur arbeitet dort weiter).</summary>
    public static void FocusItem(TreeView tree, TreeItemViewModel item)
    {
        tree.Dispatcher.BeginInvoke(() =>
        {
            tree.UpdateLayout();
            ItemsControl parent = tree;
            TreeViewItem? container = null;
            foreach (var step in item.Parent is null ? [item] : Ancestors(item).Reverse().Append(item))
            {
                container = parent.ItemContainerGenerator.ContainerFromItem(step) as TreeViewItem;
                if (container is null) return;
                if (step != item) { container.IsExpanded = true; container.UpdateLayout(); }
                parent = container;
            }
            container?.BringIntoView();
            container?.Focus();
        }, System.Windows.Threading.DispatcherPriority.Background);

        static IEnumerable<TreeItemViewModel> Ancestors(TreeItemViewModel i)
        {
            for (var p = i.Parent; p is not null; p = p.Parent) yield return p;
        }
    }

    private static (TreeViewItem? Container, TreeItemViewModel? Target, DropPosition Position) HitTest(TreeView tree, DragEventArgs e)
    {
        var container = ItemAt(e.OriginalSource as DependencyObject);
        if (container?.DataContext is not TreeItemViewModel target)
            return (null, null, DropPosition.Into); // freie Fläche ⇒ oberste Ebene, ans Ende

        // Nur die Kopfzeile des Eintrags zählt (nicht die aufgeklappten Kinder)
        var header = container.Template.FindName("PART_Header", container) as FrameworkElement ?? container;
        var y = e.GetPosition(header).Y;
        var h = Math.Max(header.ActualHeight, 1);
        var position = target.IsFolder
            ? y < h * 0.25 ? DropPosition.Before : y > h * 0.75 ? DropPosition.After : DropPosition.Into
            : y < h * 0.5 ? DropPosition.Before : DropPosition.After;
        return (container, target, position);
    }

    private static TreeViewItem? ItemAt(DependencyObject? source)
    {
        while (source is not null and not TreeViewItem)
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        return source as TreeViewItem;
    }

    private static void AutoScroll(TreeView tree, DragEventArgs e)
    {
        if (FindChild<ScrollViewer>(tree) is not { } sv) return;
        var y = e.GetPosition(tree).Y;
        if (y < 24) sv.LineUp();
        else if (y > tree.ActualHeight - 24) sv.LineDown();
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindChild<T>(child) is { } found) return found;
        }
        return null;
    }

    private static void ShowAdorner(TreeViewItem container, DropPosition position, int count)
    {
        var header = container.Template.FindName("PART_Header", container) as UIElement ?? container;
        if (_adorner?.AdornedElement == header)
        {
            _adorner.Position = position;
            return;
        }
        ClearAdorner();
        if (AdornerLayer.GetAdornerLayer(header) is not { } layer) return;
        _adorner = new DropAdorner(header) { Position = position, Count = count };
        layer.Add(_adorner);
    }

    private static void ClearAdorner()
    {
        if (_adorner is null) return;
        AdornerLayer.GetAdornerLayer(_adorner.AdornedElement)?.Remove(_adorner);
        _adorner = null;
    }

    /// <summary>Einfügelinie (davor/dahinter) bzw. Rahmen (in Ordner) in Akzentfarbe.</summary>
    private sealed class DropAdorner(UIElement adorned) : Adorner(adorned)
    {
        private DropPosition _position;
        public int Count { get; init; } = 1;

        public DropPosition Position
        {
            get => _position;
            set { _position = value; InvalidateVisual(); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var brush = SystemParameters.WindowGlassBrush as Brush ?? Brushes.DodgerBlue;
            var pen = new Pen(brush, 2);
            var size = AdornedElement.RenderSize;
            switch (Position)
            {
                case DropPosition.Before: dc.DrawLine(pen, new Point(0, 1), new Point(size.Width, 1)); break;
                case DropPosition.After: dc.DrawLine(pen, new Point(0, size.Height - 1), new Point(size.Width, size.Height - 1)); break;
                default: dc.DrawRoundedRectangle(null, pen, new Rect(1, 1, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 2)), 4, 4); break;
            }
            if (Count > 1)
            {
                // Plakette „3“ am rechten Rand: Es wird die ganze Auswahl verschoben
                var text = new FormattedText(Count.ToString(System.Globalization.CultureInfo.CurrentCulture), System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 11, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                var w = Math.Max(text.Width + 10, 18);
                var y = Position switch { DropPosition.Before => 1 - 8, DropPosition.After => size.Height - 1 - 8, _ => size.Height / 2 - 8 };
                var badge = new Rect(Math.Max(0, size.Width - w - 2), y, w, 16);
                dc.DrawRoundedRectangle(brush, null, badge, 8, 8);
                dc.DrawText(text, new Point(badge.X + (badge.Width - text.Width) / 2, badge.Y + (16 - text.Height) / 2));
            }
            IsHitTestVisible = false;
        }
    }
}

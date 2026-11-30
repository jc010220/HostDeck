using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Views;

/// <summary>
/// Ordnet die Bereiche des Workspace im 1/2/4-Grid an, mit verschiebbaren Trennern. PaneViews werden pro
/// PaneViewModel wiederverwendet – ein Layoutwechsel erzeugt keine Session-Ansichten neu (Terminal-Verlauf,
/// eingebettete FreeRDP-Fenster bleiben erhalten).
/// </summary>
public sealed class SplitWorkspace : Grid
{
    private readonly Dictionary<PaneViewModel, PaneView> _views = [];
    private WorkspaceViewModel? _workspace;
    private MainViewModel? _main;

    public void Attach(MainViewModel main, WorkspaceViewModel workspace)
    {
        _main = main;
        if (_workspace is not null)
        {
            _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
            _workspace.Panes.CollectionChanged -= OnPanesChanged;
        }
        _workspace = workspace;
        workspace.PropertyChanged += OnWorkspacePropertyChanged;
        workspace.Panes.CollectionChanged += OnPanesChanged;
        Rebuild();
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceViewModel.Layout)) Rebuild();
    }

    private void OnPanesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void Rebuild()
    {
        foreach (var splitter in Children.OfType<GridSplitter>().ToList()) Children.Remove(splitter);
        RowDefinitions.Clear();
        ColumnDefinitions.Clear();
        if (_workspace is not { } ws || _main is null)
        {
            Children.Clear();
            return;
        }

        foreach (var stale in _views.Where(kv => !ws.Panes.Contains(kv.Key)).ToList())
        {
            Children.Remove(stale.Value);
            _views.Remove(stale.Key);
        }

        int rows = ws.Rows, cols = ws.Columns;
        for (var r = 0; r < rows; r++)
        {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 });
            if (r < rows - 1) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (var c = 0; c < cols; c++)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
            if (c < cols - 1) ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        for (var i = 0; i < ws.Panes.Count; i++)
        {
            var pane = ws.Panes[i];
            if (!_views.TryGetValue(pane, out var view))
            {
                view = new PaneView(_main, ws, pane);
                _views[pane] = view;
                Children.Add(view);
            }
            view.IsVisible = i < rows * cols;
            SetRow(view, i / cols * 2);
            SetColumn(view, i % cols * 2);
        }

        for (var r = 0; r < rows - 1; r++)
            Children.Add(Splitter(r * 2 + 1, 0, 1, ColumnDefinitions.Count, horizontal: true));
        for (var c = 0; c < cols - 1; c++)
            Children.Add(Splitter(0, c * 2 + 1, RowDefinitions.Count, 1, horizontal: false));
    }

    private static GridSplitter Splitter(int row, int column, int rowSpan, int columnSpan, bool horizontal)
    {
        var splitter = new GridSplitter
        {
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ResizeDirection = horizontal ? GridResizeDirection.Rows : GridResizeDirection.Columns,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent,
        };
        if (horizontal) splitter.Height = 6; else splitter.Width = 6;
        SetRow(splitter, row);
        SetColumn(splitter, column);
        SetRowSpan(splitter, rowSpan);
        SetColumnSpan(splitter, columnSpan);
        return splitter;
    }
}

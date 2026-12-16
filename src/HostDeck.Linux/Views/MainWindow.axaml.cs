using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HostDeck.Linux.Services;
using HostDeck.Presentation.Snippets;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Ssh;

namespace HostDeck.Linux.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = null!;

    public MainWindow() => InitializeComponent(); // für den XAML-Loader

    public MainWindow(MainViewModel viewModel)
    {
        _vm = viewModel;
        DataContext = viewModel;
        InitializeComponent();

        WorkspaceView.Attach(viewModel, viewModel.Workspace);
        SetSidebarVisible(!viewModel.Settings.SidebarCollapsed, save: false);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            if (Controls.RdpView.ReleaseKeyboard(this))
                _vm.StatusText = "Keyboard released from the remote session – HostDeck shortcuts work now. Click into the session to continue there.";
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        SidebarSplitter.DragCompleted += (_, _) =>
        {
            _vm.Settings.SidebarWidth = MainArea.ColumnDefinitions[0].ActualWidth;
            _vm.SaveSettings();
        };
        // Ziehen: im Baum verschieben, auf einen Bereich ziehen öffnet dort
        SessionTreeView.AddHandler(PointerPressedEvent, OnTreePointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        SessionTreeView.AddHandler(PointerMovedEvent, OnTreePointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        SessionTreeView.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            // Klick auf einen Teil der Mehrfachauswahl ohne Ziehen ⇒ jetzt nur noch dieser Eintrag (wie im Dateimanager)
            if (_clearMultiOnRelease && _treeDragItem is not null) _vm.SessionTree.ClearMultiSelection();
            _clearMultiOnRelease = false;
            _treeDragItem = null;
            _treePress = null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        SessionTreeView.AddHandler(PointerCaptureLostEvent, (_, _) => { _treeDragItem = null; _treePress = null; }, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(SessionTreeView, true);
        SessionTreeView.AddHandler(DragDrop.DragOverEvent, OnTreeDragOver);
        SessionTreeView.AddHandler(DragDrop.DragLeaveEvent, (_, _) => HideDropMarker());
        SessionTreeView.AddHandler(DragDrop.DropEvent, OnTreeDrop);
        // Ordner aufgeklappt ⇒ Online-Status der jetzt sichtbaren Verbindungen gleich prüfen
        SessionTreeView.AddHandler(TreeViewItem.ExpandedEvent, (_, _) => _vm.Reachability?.Invalidate());
        SidebarPanel.GotFocus += (_, _) => { };
        SidebarPanel.LostFocus += OnSidebarLostFocus;

        // Terminal: Einstellungen und Rückrufe
        Controls.TerminalOptions.FontSize = viewModel.Settings.TerminalFontSize;
        Controls.TerminalOptions.RightClickMenu = () => viewModel.Settings.TerminalRightClickMenu;
        Controls.TerminalOptions.ConfirmMultiLinePaste = () => viewModel.Settings.ConfirmMultiLinePaste;
        Controls.TerminalOptions.Recipients = viewModel.MultiExecRecipients;
        Controls.TerminalOptions.CtrlVPaste = () => viewModel.Settings.TerminalCtrlVPaste;
        Controls.TerminalOptions.MultiLinePasteConfirmationTurnedOff = () => { viewModel.Settings.ConfirmMultiLinePaste = false; viewModel.SaveSettings(); };
        Controls.TerminalOptions.FontSizeChanged = size => { viewModel.Settings.TerminalFontSize = (int)Math.Round(size); viewModel.SaveSettings(); };
        Controls.TerminalOptions.TabActivated = tab => _vm.ActivateTab(tab);
        viewModel.SettingsApplied += () =>
        {
            Controls.TerminalOptions.FontSize = viewModel.Settings.TerminalFontSize;
            Controls.TerminalOptions.NotifyChanged();
        };

        viewModel.DetachedWindowRequested += workspace => new SessionWindow(viewModel, workspace).Show();
        Activated += (_, _) => viewModel.FocusedWorkspace = viewModel.Workspace;
        RestorePlacement(viewModel.Settings.MainWindow);
        Closing += (_, _) =>
        {
            SavePlacement();
            _vm.CaptureWorkspaceForShutdown(); // vor dem Schließen der Zusatzfenster (deren Tabs wandern sonst hierher)
            foreach (var w in SessionWindow.Open.ToList()) w.Close();
        };
    }

    // ---- Tastenkürzel -------------------------------------------------------------------------------

    /// <summary>
    /// Liegt der Tastaturfokus in einer Sitzung (Terminal oder VNC)? Dann gehören Strg+K/L/O/N/S/Z … dem entfernten
    /// Rechner bzw. der Shell – nicht HostDeck (sonst machte z. B. Strg+Z im VNC-Fenster eine Baum-Änderung rückgängig).
    /// </summary>
    internal static bool IsInTerminal(object? source) =>
        source is Visual v && (v is Controls.TerminalControl or Controls.VncView
                               || v.FindAncestorOfType<Controls.TerminalControl>() is not null
                               || v.FindAncestorOfType<Controls.VncView>() is not null);

    private static bool IsTextInput(object? source) =>
        source is TextBox or AutoCompleteBox || source is Visual v && v.FindAncestorOfType<TextBox>() is not null;

    /// <summary>App-Kürzel – läuft vor allen Steuerelementen (Tunnel), damit sie überall greifen.</summary>
    internal void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (HandleShortcut(e.Key, e.KeyModifiers, e.Source, sender as Window ?? this)) e.Handled = true;
    }

    internal bool HandleShortcut(Key key, KeyModifiers mods, object? source, Window window)
    {
        const KeyModifiers Ctrl = KeyModifiers.Control, CtrlShift = KeyModifiers.Control | KeyModifiers.Shift, CtrlAlt = KeyModifiers.Control | KeyModifiers.Alt;
        var workspace = _vm.FocusedWorkspace;
        // Immer (auch im Terminal)
        switch (key)
        {
            case Key.K or Key.P when mods == CtrlShift: ShowPalette(window); return true;
            case Key.L when mods == CtrlAlt: _vm.LockNowCommand.Execute(null); return true;
            case Key.OemComma when mods == Ctrl: _vm.OpenSettingsCommand.Execute(null); return true;
            case Key.Tab when mods == Ctrl: workspace.SelectNextTab(); return true;
            case Key.Tab when mods == CtrlShift: workspace.SelectNextTab(backwards: true); return true;
            case Key.W when mods == CtrlShift: workspace.Close(workspace.ActiveTab); return true; // Strg+W bleibt „Wort löschen“
            case Key.M when mods == CtrlShift: _vm.ToggleMultiExecutionCommand.Execute(null); return true;
            case Key.D when mods == CtrlShift: _vm.DuplicateInSplitView(workspace.ActiveTab); return true;
            case Key.L when mods == CtrlShift: FocusQuickConnect(); return true;
            case Key.B when mods == CtrlShift: ToggleSidebar(); return true;
            // im abgelösten Fenster dessen Bereiche, nicht die des Hauptfensters
            case Key.Right when mods == CtrlAlt: workspace.FocusNextPane(); return true;
            case Key.D1 or Key.NumPad1 when mods == CtrlShift: workspace.SetLayout(WorkspaceLayout.Single); return true;
            case Key.D2 or Key.NumPad2 when mods == CtrlShift: workspace.SetLayout(WorkspaceLayout.TwoColumns); return true;
            case Key.D3 or Key.NumPad3 when mods == CtrlShift: workspace.SetLayout(WorkspaceLayout.TwoRows); return true;
            case Key.D4 or Key.NumPad4 when mods == CtrlShift: workspace.SetLayout(WorkspaceLayout.Grid); return true;
            case Key.F when mods == Ctrl: FocusSearch(); return true; // wie unter Windows auch aus dem Terminal
        }
        if (IsInTerminal(source)) return false;
        switch (key)
        {
            case Key.K when mods == Ctrl: ShowPalette(window); return true;
            case Key.S when mods == Ctrl: if (_vm.HasTeamLibrary) _vm.SyncTeamCommand.Execute(null); return true;
            case Key.L when mods == Ctrl: FocusQuickConnect(); return true;
            case Key.O when mods == Ctrl: _vm.ImportMRemoteNGCommand.Execute(null); return true;
            case Key.N when mods == Ctrl: _vm.NewConnectionCommand.Execute(null); return true;
            case Key.N when mods == CtrlShift: _vm.NewFolderCommand.Execute(null); return true;
        }
        // In Textfeldern bleibt Strg+Z/Y deren eigenes Rückgängig
        if (IsTextInput(source)) return false;
        switch (key)
        {
            case Key.Z when mods == Ctrl: _vm.UndoCommand.Execute(null); return true;
            case Key.Y when mods == Ctrl:
            case Key.Z when mods == CtrlShift: _vm.RedoCommand.Execute(null); return true;
        }
        return false;
    }

    public void ShowPalette() => ShowPalette(this);

    public void ShowPalette(Window owner)
    {
        if (CommandPaletteWindow.IsOpen) return;
        new CommandPaletteWindow(_vm).Show(owner);
    }

    private void OnPaletteButton(object? sender, RoutedEventArgs e) => ShowPalette();

    private void OnSecurityMenu(object? sender, RoutedEventArgs e) => SecurityButton.ContextMenu?.Open(SecurityButton);

    private void OnLayoutSingle(object? sender, RoutedEventArgs e) => _vm.Workspace.SetLayout(WorkspaceLayout.Single);
    private void OnLayoutColumns(object? sender, RoutedEventArgs e) => _vm.Workspace.SetLayout(WorkspaceLayout.TwoColumns);
    private void OnLayoutRows(object? sender, RoutedEventArgs e) => _vm.Workspace.SetLayout(WorkspaceLayout.TwoRows);
    private void OnLayoutGrid(object? sender, RoutedEventArgs e) => _vm.Workspace.SetLayout(WorkspaceLayout.Grid);

    // ---- Snippets ------------------------------------------------------------------------------------

    private Snippet? SelectedSnippet => SnippetList.SelectedItem as Snippet;

    private void OnSnippetRun(object? sender, TappedEventArgs e) => _vm.Snippets.Run(SelectedSnippet);

    private void OnSnippetKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _vm.Snippets.Run(SelectedSnippet); e.Handled = true; }
        if (e.Key == Key.Delete) { OnSnippetDelete(sender, e); e.Handled = true; }
    }

    private void OnSnippetAdd(object? sender, RoutedEventArgs e)
    {
        var snippets = _vm.Snippets;
        var snippet = new Snippet();
        var dialog = new SnippetDialog(snippet, snippets.TeamAvailable && !snippets.TeamReadOnly);
        if (dialog.ShowModal(this) == true)
            snippets.Add(snippet.Name, snippet.Command, snippet.Category, snippet.Execute, team: dialog.Shared);
    }

    private void OnSnippetEdit(object? sender, RoutedEventArgs e)
    {
        if (SelectedSnippet is not { } s) return;
        var snippets = _vm.Snippets;
        if (!snippets.CanEdit(s))
        {
            new MessageDialog("Snippets", "This team snippet is read-only here (its library is set to read-only).").ShowModal(this);
            return;
        }
        var dialog = new SnippetDialog(s, snippets.TeamAvailable && !snippets.TeamReadOnly);
        if (dialog.ShowModal(this) == true) snippets.SetShared(s, dialog.Shared);
    }

    private void OnSnippetDelete(object? sender, RoutedEventArgs e)
    {
        if (SelectedSnippet is not { } s) return;
        if (!_vm.Snippets.CanEdit(s))
        {
            new MessageDialog("Snippets", "This team snippet is read-only here (its library is set to read-only).").ShowModal(this);
            return;
        }
        var question = s.IsTeam ? $"Delete team snippet “{s.Name}” for everyone?" : $"Delete snippet “{s.Name}”?";
        if (new MessageDialog("Snippets", question, question: true).ShowModal(this) == true) _vm.Snippets.Remove(s);
    }

    // ---- SFTP-Seitenleiste ---------------------------------------------------------------------------

    private SftpBrowserViewModel? Sftp => _vm.ActiveSftp;
    private List<object> SftpSelection => SftpList.SelectedItems?.Cast<object>().ToList() ?? [];

    private void OnSftpPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Sftp is { } sftp) { _ = sftp.NavigateAsync((SftpPath.Text ?? "").Trim()); e.Handled = true; }
    }

    private void OnSftpDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (SftpList.SelectedItem is RemoteEntry entry) Sftp?.OpenCommand.Execute(entry);
    }

    private void OnSftpOpen(object? sender, RoutedEventArgs e)
    {
        if (SftpList.SelectedItem is RemoteEntry entry) Sftp?.OpenCommand.Execute(entry);
    }

    private void OnSftpDownload(object? sender, RoutedEventArgs e) => Sftp?.DownloadCommand.Execute(SftpSelection);
    private void OnSftpDelete(object? sender, RoutedEventArgs e) => Sftp?.DeleteCommand.Execute(SftpSelection);
    private void OnSftpRename(object? sender, RoutedEventArgs e) => Sftp?.RenameCommand.Execute(SftpList.SelectedItem);

    private void OnSftpUpload(object? sender, RoutedEventArgs e)
    {
        var files = LinuxDialogService.OpenFiles("Upload files");
        if (files.Count > 0 && Sftp is { } sftp) _ = sftp.UploadAsync(files.ToArray());
    }

    // ---- Quick-Connect / Suche ----------------------------------------------------------------------

    private void OnQuickConnectKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !QuickConnectBox.IsDropDownOpen)
        {
            _vm.QuickConnectCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.QuickConnectText = "";
            e.Handled = true;
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                _vm.SessionTree.FilterText = "";
                e.Handled = true;
                break;
            case Key.Down: // in die Trefferliste springen
                var first = _vm.SessionTree.AllItems.FirstOrDefault(i => i.IsVisible && (i.IsMatch || !i.IsFolder));
                if (first is not null) first.IsSelected = true;
                SessionTreeView.Focus();
                e.Handled = true;
                break;
            case Key.Enter: // ersten Treffer öffnen
                var match = _vm.SessionTree.AllItems.FirstOrDefault(i => i.IsVisible && !i.IsFolder);
                if (match is not null) _vm.OpenCommand.Execute(match);
                e.Handled = true;
                break;
        }
    }

    // ---- Session-Tree --------------------------------------------------------------------------------

    private void OnTreeContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var item = _vm.SessionTree.SelectedItem;
        var isConnection = item is { IsFolder: false };
        var isTeamRoot = item is { IsTeam: true };
        var isFolder = item is { IsFolder: true } && !isTeamRoot;
        var multi = _vm.SessionTree.MultiSelection.Count;
        MenuAssignLogin.Header = $"Assign login to {multi} selected …";
        MenuAssignLogin.IsVisible = MenuSepMulti.IsVisible = multi > 1;
        MenuProperties.Header = multi > 1 ? $"Properties of {multi} selected …" : "Properties …";

        MenuConnect.IsVisible = isConnection;
        MenuOpenAll.IsVisible = isFolder || isTeamRoot;
        MenuSepOpen.IsVisible = item is not null;
        MenuNewPersonal.IsVisible = item is null || isTeamRoot || item.Node.Ancestors().Any(a => a.Extensions.ContainsKey(HostDeck.Core.Sync.TreeMerge.TeamContainerKey));
        MenuSepEdit.IsVisible = item is not null;
        MenuProperties.IsVisible = MenuRename.IsVisible = MenuDuplicate.IsVisible = MenuDelete.IsVisible = MenuCut.IsVisible = isConnection || isFolder;
        MenuCut.Header = multi > 1 && item is { IsMultiSelected: true } ? $"Cut {multi} selected (to move)" : "Cut (to move)";
        var cut = _vm.SessionTree.CutItems.Count;
        MenuPaste.IsVisible = _vm.SessionTree.CanPaste(item);
        MenuPaste.Header = (cut == 1 ? $"Paste “{_vm.SessionTree.CutItems[0].Name}”" : $"Paste {cut} entries")
                           + (item is null ? " at the top level" : item.IsFolder ? $" into “{item.Name}”" : " here");
        MenuTeamSync.IsVisible = MenuTeamPassword.IsVisible = MenuTeamDiscard.IsVisible = MenuTeamRemovePassword.IsVisible = MenuTeamRestoreVersion.IsVisible = MenuTeamDisconnect.IsVisible = isTeamRoot;
    }

    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Nur auf Verbindungen auswerten; Ordner klappen per Standardverhalten auf/zu
        if (e.Source is not StyledElement { DataContext: TreeItemViewModel { IsFolder: false } clicked }) return;
        _vm.OpenCommand.Execute(clicked);
        e.Handled = true;
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _vm.SessionTree.HasCut) { _vm.SessionTree.ClearCut(); _vm.StatusText = "Move cancelled."; e.Handled = true; return; }
        if (e.Key == Key.Escape && _vm.SessionTree.MultiSelection.Count > 0) { _vm.SessionTree.ClearMultiSelection(); e.Handled = true; return; }
        if (e.Key == Key.X && e.KeyModifiers == KeyModifiers.Control) { CutTreeSelection(); e.Handled = true; return; }
        if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control) { PasteTreeSelection(); e.Handled = true; return; }
        if (e.Key is Key.Up or Key.Down && e.KeyModifiers == KeyModifiers.Alt) { NudgeTreeSelection(e.Key == Key.Up); e.Handled = true; return; }
        var item = _vm.SessionTree.SelectedItem;
        if (item is null) return;
        switch (e.Key)
        {
            case Key.Enter: _vm.OpenCommand.Execute(item); e.Handled = true; break;
            case Key.Delete: ConfirmDelete(item); e.Handled = true; break;
            case Key.F2: _vm.RenameCommand.Execute(item); e.Handled = true; break;
            case Key.F4: _vm.EditItemCommand.Execute(item); e.Handled = true; break;
            case Key.D when e.KeyModifiers == KeyModifiers.Control: _vm.DuplicateCommand.Execute(item); e.Handled = true; break;
        }
    }

    private void OnMenuOpen(object? sender, RoutedEventArgs e) => _vm.OpenCommand.Execute(_vm.SessionTree.SelectedItem);

    private void OnMenuOpenTiled(object? sender, RoutedEventArgs e)
    {
        var item = _vm.SessionTree.SelectedItem;
        _vm.OpenAllTiledCommand.Execute(item?.IsFolder == true ? item : item?.Parent);
    }

    private void OnMenuEdit(object? sender, RoutedEventArgs e) => _vm.EditItemCommand.Execute(_vm.SessionTree.SelectedItem);
    private void OnMenuRename(object? sender, RoutedEventArgs e) => _vm.RenameCommand.Execute(_vm.SessionTree.SelectedItem);
    private void OnMenuDuplicate(object? sender, RoutedEventArgs e) => _vm.DuplicateCommand.Execute(_vm.SessionTree.SelectedItem);

    private void OnMenuDelete(object? sender, RoutedEventArgs e)
    {
        if (_vm.SessionTree.SelectedItem is { } item) ConfirmDelete(item);
    }

    private void ConfirmDelete(TreeItemViewModel item)
    {
        var what = item.IsFolder ? $"the folder “{item.Name}” with all its entries" : $"the connection “{item.Name}”";
        if (new MessageDialog("Delete", $"Delete {what}?", question: true).ShowModal(this) == true) _vm.DeleteCommand.Execute(item);
    }

    // ---- Ziehen im Baum ------------------------------------------------------------------------------

    private PointerPressedEventArgs? _treePress;
    private TreeItemViewModel? _treeDragItem;
    private bool _clearMultiOnRelease;
    private Point _treeDragStart;

    private static TreeItemViewModel? ItemFromSource(object? source) =>
        (source as StyledElement)?.DataContext as TreeItemViewModel;

    private void OnTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Ziehzustand jedes Mal zurücksetzen: Strg/Umschalt-Klick zieht nie (sonst verschob ein Strg+Klick den zuvor
        // angeklickten Eintrag, weil Startpunkt und Element vom letzten Klick stehen geblieben waren)
        _treeDragItem = null;
        _treePress = null;
        _clearMultiOnRelease = false;
        var props = e.GetCurrentPoint(SessionTreeView).Properties;
        var clicked = ItemFromSource(e.Source);
        if (props.IsRightButtonPressed)
        {
            // Rechtsklick außerhalb der Mehrfachauswahl ⇒ diese aufheben (das Menü wirkt dann auf den einen Eintrag)
            if (clicked is { IsMultiSelected: false } && _vm.SessionTree.MultiSelection.Count > 0) _vm.SessionTree.ClearMultiSelection();
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        // Strg+Klick: einzelne Einträge hinzufügen/entfernen; Umschalt+Klick: Bereich; normaler Klick hebt die Mehrfachauswahl auf
        if (clicked is not null && (e.Source as Visual)?.FindAncestorOfType<Avalonia.Controls.Primitives.ToggleButton>() is null)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) { _vm.SessionTree.ToggleMultiSelect(clicked); e.Handled = true; return; }
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { _vm.SessionTree.SelectRange(clicked); e.Handled = true; return; }
        }
        // Klick auf einen markierten Eintrag: Auswahl bleibt (zum gemeinsamen Ziehen); erst Loslassen ohne Ziehen hebt sie auf
        if (clicked is { IsMultiSelected: true } && _vm.SessionTree.MultiSelection.Count > 1) _clearMultiOnRelease = true;
        else if (_vm.SessionTree.MultiSelection.Count > 0) _vm.SessionTree.ClearMultiSelection();
        _treeDragItem = clicked;
        _treeDragStart = e.GetPosition(SessionTreeView);
        _treePress = e;
    }

    private async void OnTreePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_treeDragItem is not { } item || _treePress is not { } press || !e.GetCurrentPoint(SessionTreeView).Properties.IsLeftButtonPressed) return;
        var delta = e.GetPosition(SessionTreeView) - _treeDragStart;
        if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6) return;
        _treeDragItem = null;
        _treePress = null;
        _clearMultiOnRelease = false;
        // Gehört der Eintrag zur Mehrfachauswahl, geht die ganze Auswahl mit (IDs durch Komma getrennt)
        var ids = string.Join(",", _vm.SessionTree.MoveSet(item).Select(i => i.Node.Id));
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(PaneView.TreeItemFormat, ids));
        try { await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move | DragDropEffects.Link); }
        finally { HideDropMarker(); }
    }

    /// <summary>Gezogene Einträge aus den Ziehdaten (eine oder mehrere IDs).</summary>
    internal static List<TreeItemViewModel> DraggedItems(MainViewModel vm, string ids)
    {
        var wanted = ids.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        return vm.SessionTree.AllItems.Where(i => wanted.Contains(i.Node.Id.ToString())).ToList();
    }

    private (List<TreeItemViewModel> Sources, TreeItemViewModel? Target, DropPosition Position, Control? Row)? TreeDrop(DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(PaneView.TreeItemFormat) is not { } ids) return null;
        var sources = DraggedItems(_vm, ids);
        if (sources.Count == 0) return null;
        var target = ItemFromSource(e.Source);
        if (target is null) return (sources, null, DropPosition.Into, null); // leere Fläche ⇒ oberste Ebene
        var row = HeaderRow((e.Source as Visual)?.FindAncestorOfType<TreeViewItem>());
        var y = row is null ? 0.5 : e.GetPosition(row).Y / Math.Max(1, row.Bounds.Height);
        var position = target.IsFolder ? (y < 0.25 ? DropPosition.Before : y > 0.75 && !target.IsExpanded ? DropPosition.After : DropPosition.Into)
                                       : (y < 0.5 ? DropPosition.Before : DropPosition.After);
        return (sources, target, position, row);
    }

    /// <summary>Nur die Zeile des Eintrags selbst (ein aufgeklappter Ordner umfasst sonst auch alle Kinder).</summary>
    private static Control? HeaderRow(TreeViewItem? container) =>
        container is null ? null
        : container.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "PART_Header") ?? container;

    private TreeItemViewModel? _hoverFolder;
    private DateTime _hoverSince;

    private void OnTreeDragOver(object? sender, DragEventArgs e)
    {
        var drop = TreeDrop(e);
        var allowed = drop is { } d && _vm.SessionTree.CanMove(d.Sources, d.Target, d.Position);
        e.DragEffects = allowed ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        if (allowed && drop!.Value.Row is { } row) ShowDropMarker(row, drop.Value.Position, drop.Value.Sources.Count);
        else HideDropMarker();

        // Kurz über einem zugeklappten Ordner verweilen ⇒ er klappt auf
        if (drop is { Target: { IsFolder: true, IsExpanded: false } folder, Position: DropPosition.Into })
        {
            if (_hoverFolder != folder) { _hoverFolder = folder; _hoverSince = DateTime.UtcNow; }
            else if (DateTime.UtcNow - _hoverSince > TimeSpan.FromMilliseconds(700)) { folder.IsExpanded = true; _hoverFolder = null; }
        }
        else _hoverFolder = null;
    }

    private void OnTreeDrop(object? sender, DragEventArgs e)
    {
        HideDropMarker();
        _hoverFolder = null;
        if (TreeDrop(e) is { } d && _vm.SessionTree.Move(d.Sources, d.Target, d.Position))
        {
            _vm.SessionTree.SelectedItem = d.Sources[0];
            SessionTreeView.Focus();
        }
        e.Handled = true;
    }

    private void ShowDropMarker(Control row, DropPosition position, int count)
    {
        if (row.TranslatePoint(new Point(0, 0), TreeDropOverlay) is not { } origin) { HideDropMarker(); return; }
        var width = Math.Max(0, TreeDropOverlay.Bounds.Width - origin.X - 4);
        var height = row.Bounds.Height;
        double markerTop;
        if (position == DropPosition.Into)
        {
            TreeDropMarker.BorderThickness = new Thickness(2);
            TreeDropMarker.Background = null;
            TreeDropMarker.Width = width;
            TreeDropMarker.Height = height;
            markerTop = origin.Y;
        }
        else
        {
            TreeDropMarker.BorderThickness = new Thickness(0);
            TreeDropMarker.Background = TreeDropMarker.BorderBrush;
            TreeDropMarker.Width = width;
            TreeDropMarker.Height = 2;
            // Mitte der Lücke zur Nachbarzeile – „davor“ und „dahinter“ derselben Lücke sehen gleich aus
            var others = SessionTreeView.GetVisualDescendants().OfType<TreeViewItem>()
                .Select(HeaderRow).OfType<Control>()
                .Where(c => c != row && c.IsEffectivelyVisible && c.Bounds.Height > 0)
                .Select(c => c.TranslatePoint(new Point(0, 0), TreeDropOverlay) is { } p ? (p.Y, p.Y + c.Bounds.Height) : ((double, double)?)null)
                .OfType<(double, double)>();
            markerTop = DropLine.Y(position, (origin.Y, origin.Y + height), others) - 1;
        }
        Canvas.SetLeft(TreeDropMarker, origin.X);
        Canvas.SetTop(TreeDropMarker, markerTop);
        TreeDropMarker.IsVisible = true;

        TreeDropBadge.IsVisible = count > 1;
        if (count > 1)
        {
            TreeDropCount.Text = count.ToString(System.Globalization.CultureInfo.CurrentCulture);
            Canvas.SetLeft(TreeDropBadge, Math.Max(0, origin.X + width - 28));
            Canvas.SetTop(TreeDropBadge, position == DropPosition.Into ? origin.Y + height / 2 - 8 : markerTop - 7);
        }
    }

    private void HideDropMarker() => TreeDropMarker.IsVisible = TreeDropBadge.IsVisible = false;

    // ---- Verschieben per Tastatur und Menü ----

    private IReadOnlyList<TreeItemViewModel> TreeMoveSet() =>
        _vm.SessionTree.SelectedItem is { } item ? _vm.SessionTree.MoveSet(item)
        : _vm.SessionTree.MultiSelection is { Count: > 0 } multi ? multi : [];

    private void CutTreeSelection()
    {
        var items = TreeMoveSet().Where(i => !i.IsTeam).ToList();
        if (items.Count == 0) return;
        _vm.StatusText = _vm.SessionTree.Cut(items)
            ? $"Cut {(items.Count == 1 ? $"“{items[0].Name}”" : $"{items.Count} entries")} – select a folder and press Ctrl+V to move {(items.Count == 1 ? "it" : "them")} there (Esc cancels)"
            : "Read-only library entries cannot be moved.";
    }

    private void PasteTreeSelection()
    {
        if (!_vm.SessionTree.HasCut) return;
        var moved = _vm.SessionTree.CutItems.ToList();
        if (_vm.SessionTree.Paste(_vm.SessionTree.SelectedItem)) _vm.SessionTree.SelectedItem = moved[0];
        else _vm.StatusText = "Cannot paste here (into itself or into a read-only library).";
    }

    private void NudgeTreeSelection(bool up)
    {
        var items = TreeMoveSet();
        if (items.Count == 0) return;
        var selected = _vm.SessionTree.SelectedItem;
        if (up ? _vm.SessionTree.MoveUp(items) : _vm.SessionTree.MoveDown(items))
            _vm.SessionTree.SelectedItem = selected is not null && items.Contains(selected) ? selected : items[0];
    }

    private void OnMenuCut(object? sender, RoutedEventArgs e) => CutTreeSelection();
    private void OnMenuPaste(object? sender, RoutedEventArgs e) => PasteTreeSelection();

    // ---- Seitenleiste ein-/ausklappen ---------------------------------------------------------------

    private bool _sidebarTemporary;

    private void OnSidebarToggle(object? sender, RoutedEventArgs e) => SetSidebarVisible(SidebarToggle.IsChecked == true);
    private void ToggleSidebar() => SetSidebarVisible(!SidebarPanel.IsVisible);

    private void ShowSidebarTemporarily()
    {
        if (SidebarPanel.IsVisible) return;
        SetSidebarVisible(true, save: false);
        _sidebarTemporary = true;
    }

    private void OnSidebarLostFocus(object? sender, RoutedEventArgs e)
    {
        if (!_sidebarTemporary) return;
        // Dropdown/Kontextmenü: Fokus liegt kurz in einem Popup ⇒ erst danach prüfen
        Dispatcher.UIThread.Post(() =>
        {
            if (!_sidebarTemporary || SidebarPanel.IsKeyboardFocusWithin || QuickConnectBox.IsDropDownOpen) return;
            _sidebarTemporary = false;
            SetSidebarVisible(false, save: false);
        }, DispatcherPriority.Background);
    }

    private void FocusQuickConnect()
    {
        ShowSidebarTemporarily();
        SidebarTabs.SelectedIndex = 0;
        Dispatcher.UIThread.Post(() => QuickConnectBox.Focus(), DispatcherPriority.Input);
    }

    private void FocusSearch()
    {
        ShowSidebarTemporarily();
        SidebarTabs.SelectedIndex = 0;
        Dispatcher.UIThread.Post(() => { SearchBox.Focus(); SearchBox.SelectAll(); }, DispatcherPriority.Input);
    }

    private void SetSidebarVisible(bool visible, bool save = true)
    {
        if (save) _sidebarTemporary = false;
        SidebarPanel.IsVisible = visible;
        SidebarSplitter.IsVisible = visible;
        var columns = MainArea.ColumnDefinitions;
        columns[0].MinWidth = visible ? 200 : 0;
        columns[0].MaxWidth = visible ? 700 : 0;
        columns[0].Width = visible ? new GridLength(Math.Clamp(_vm.Settings.SidebarWidth, 200, 700)) : new GridLength(0);
        columns[1].Width = new GridLength(visible ? 6 : 0);
        SidebarToggle.IsChecked = visible;
        if (!save || _vm.Settings.SidebarCollapsed == !visible) return;
        _vm.Settings.SidebarCollapsed = !visible;
        _vm.SaveSettings();
    }

    // ---- Fensterposition merken -------------------------------------------------------------------

    private void RestorePlacement(HostDeck.Presentation.Services.WindowPlacement? p)
    {
        if (p is null || p.Width < MinWidth || p.Height < MinHeight) return;
        Width = p.Width;
        Height = p.Height;
        // Position nur, wenn sie auf einem vorhandenen Bildschirm liegt (unter Wayland bestimmt der Compositor sie ohnehin)
        var title = new PixelRect((int)p.Left, (int)p.Top, (int)p.Width, 40);
        if (Screens.All.Any(s => s.WorkingArea.Intersect(title).Width >= 100))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint((int)p.Left, (int)p.Top);
        }
        if (p.Maximized) Opened += (_, _) => WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        if (WindowState == WindowState.Minimized) return;
        var maximized = WindowState == WindowState.Maximized;
        var previous = _vm.Settings.MainWindow;
        _vm.Settings.MainWindow = maximized && previous is not null
            ? new HostDeck.Presentation.Services.WindowPlacement { Left = previous.Left, Top = previous.Top, Width = previous.Width, Height = previous.Height, Maximized = true }
            : new HostDeck.Presentation.Services.WindowPlacement { Left = Position.X, Top = Position.Y, Width = Width, Height = Height, Maximized = maximized };
        _vm.SaveSettings();
    }
}

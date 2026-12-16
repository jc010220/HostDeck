using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.QuickConnect;
using HostDeck.Presentation.Search;
using HostDeck.Presentation.Snippets;
using HostDeck.Presentation.Services;

namespace HostDeck.Presentation.ViewModels;

public sealed record QuickConnectProtocolOption(ProtocolKind? Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class MainViewModel : ObservableObject
{
    private const int MaxHistory = 20;
    private readonly IDialogService _dialogs;
    private readonly ISettingsStore _settingsStore;
    private readonly IThemeService _theme;
    private readonly IConnectionStore _store;

    public MainViewModel(IDialogService dialogs, ISettingsStore settingsStore, IThemeService theme, IConnectionStore store)
    {
        _dialogs = dialogs;
        _settingsStore = settingsStore;
        _theme = theme;
        _store = store;
        Settings = settingsStore.Load();
        SecurityPolicy.Current.Apply(Settings); // M4: administrator's machine policy wins over the user's settings
        // Altlast: früher konnte „user:passwort@host“ im Klartext-Verlauf landen ⇒ beim Start entfernen
        if (Settings.QuickConnectHistory.RemoveAll(QuickConnectParser.LooksLikeInlinePassword) > 0) SaveSettings();
        _currentTheme = Settings.Theme;
        _isDeviceUnlockEnabled = store.HasDeviceUnlock;
        SessionTree.Changed += (_, _) => Persist();
        SessionTree.Moved += OnTreeItemsMoved;
        SessionTree.IsLocked = IsReadOnlyTeamNode;
        SessionTree.IsLockedDestination = IsReadOnlyTeamDestination;
        SessionTree.MustStayTopLevel = n => n is FolderNode f && f.Extensions.ContainsKey(Core.Sync.TreeMerge.TeamContainerKey);
        FocusedWorkspace = Workspace;
        Workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceViewModel.ActiveTab)) UpdateActiveSftp();
        };
    }

    /// <summary>SFTP-Browser des aktiven SSH-Tabs (Seitenleiste „SFTP“).</summary>
    [ObservableProperty] private SftpBrowserViewModel? _activeSftp;
    private TerminalSessionViewModel? _sftpSource;
    /// <summary>Terminal, an das die SFTP-Leiste gerade gebunden ist (für Tests).</summary>
    internal TerminalSessionViewModel? SftpSource => _sftpSource;

    private void UpdateActiveSftp()
    {
        if (_sftpSource is not null) _sftpSource.PropertyChanged -= OnTerminalPropertyChanged;
        _sftpSource = Workspace.ActiveTab?.Terminal;
        if (_sftpSource is not null) _sftpSource.PropertyChanged += OnTerminalPropertyChanged;
        ActiveSftp = _sftpSource?.Sftp;
    }

    private void OnTerminalPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalSessionViewModel.Sftp)) ActiveSftp = _sftpSource?.Sftp;
    }

    /// <summary>Tab erzeugen; SSH-Tabs bekommen eine Terminal-Engine und verbinden sofort.</summary>
    private SessionTabViewModel CreateTab(ConnectionNode connection, CredentialVault vault, bool transient)
    {
        // Persönliche Vault-Logins nie unbemerkt an ein Ziel senden, das die Team-Datei geändert hat
        var declinedTarget = !transient && !ConfirmTeamTarget(connection, vault) ? TargetKey(connection) : null;
        if (declinedTarget is not null) vault = new CredentialVault();
        // HD-02: Auch vor dem verzögerten Erstaufbau den aktuellen Baum und dessen Vault verwenden.
        SessionTabViewModel? self = null;
        var tab = self = new SessionTabViewModel(connection, vault, transient,
            live =>
            {
                if (self!.IsTransient) return new CredentialVault();
                // Ein „Nein“ beim Öffnen für diesen Verbindungsversuch respektieren, ohne doppelt zu fragen.
                var declined = declinedTarget;
                declinedTarget = null;
                if (declined is not null && TargetKey(live) == declined) return new CredentialVault();
                var currentVault = SessionTree.Tree.Vault;
                return ConfirmTeamTarget(live, currentVault) ? currentVault : new CredentialVault();
            },
            stale => self!.IsTransient && stale.Parent is null ? stale : FindConnection(stale.Id));
        tab.ActionRequested += OnTabAction;
        tab.EndedNormally += t =>
        {
            if (!Settings.CloseTabOnSessionEnd) return;
            // Sofort nach dem Verbinden wieder getrennt (Server lehnt ab, Fehler) ⇒ Tab offen lassen, damit man die Meldung sieht
            if (t.ConnectedAtUtc is { } since && DateTime.UtcNow - since < TimeSpan.FromSeconds(3)) return;
            OnTabAction(t, TabAction.Close);
            StatusText = $"Session ended: {t.Connection.Name}";
        };
        if (!transient) RememberRecent(connection.Id);
        if (tab.PolicyBlock is { } blocked)
        {
            // M4: no engine ⇒ the tab only shows the reason; nothing connects
            tab.State = SessionState.Failed;
            StatusText = blocked;
            SecurityEvents.Record(SecurityEventKind.PolicyBlocked, $"protocol={tab.Protocol}");
            return tab;
        }
        if (tab.Protocol is ProtocolKind.Ssh2 or ProtocolKind.Ssh1 or ProtocolKind.Telnet or ProtocolKind.Raw or ProtocolKind.Serial)
        {
            tab.Terminal = new TerminalSessionViewModel(tab, _store, _dialogs, Settings, RouteTerminalInput);
            _ = tab.Terminal.ConnectAsync();
        }
        else if (tab.Protocol == ProtocolKind.Rdp)
        {
            tab.Rdp = new RdpSessionViewModel(tab); // verbindet, sobald die View ihr Fenster-Handle hat
        }
        else if (tab.Protocol is ProtocolKind.Http or ProtocolKind.Https)
        {
            tab.Web = new WebSessionViewModel(tab)
            {
                ConfirmPlaintextCredentials = () => PlaintextConsent.Ask(_store, _dialogs, connection.Id, connection.Hostname, tab.Web!.StartUri.Port, "HTTP", f => f()),
            };
        }
        else if (tab.Protocol == ProtocolKind.Vnc)
        {
            tab.Vnc = new VncSessionViewModel(tab, _dialogs);
        }
        return tab;
    }

    private ConnectionNode? FindConnection(Guid id) =>
        SessionTree.Tree.Root.Descendants().OfType<ConnectionNode>().FirstOrDefault(c => c.Id == id);

    /// <summary>Beim Duplizieren nur ungespeicherte Schnellverbindungen direkt aus dem Tab öffnen.</summary>
    private SessionTabViewModel? DuplicateTab(SessionTabViewModel tab)
    {
        if (tab.IsTransient && tab.Connection.Parent is null)
            return CreateTab(tab.Connection, new CredentialVault(), transient: true);
        if (FindConnection(tab.Connection.Id) is not { } live)
        {
            StatusText = $"“{tab.Connection.Name}” is no longer in the connection tree. Cannot duplicate the session.";
            return null;
        }
        if ((Core.Inheritance.SettingsResolver.Resolve(live).Protocol ?? ProtocolKind.Rdp) != tab.Protocol)
        {
            StatusText = $"The protocol of “{live.Name}” changed. Open the entry again.";
            return null;
        }
        return CreateTab(live, SessionTree.Tree.Vault, transient: false);
    }

    /// <summary>
    /// Login aus dem Vault für alle markierten Einträge auf einmal setzen (Strg/Umschalt+Klick im Baum). Persönlich –
    /// auch in Bibliotheken bleibt die Zuweisung lokal und geht nie in die gemeinsame Datei.
    /// </summary>
    [RelayCommand]
    private void AssignLoginToSelection()
    {
        var items = SessionTree.MultiSelection;
        if (items.Count == 0 && SessionTree.SelectedItem is { } single) items = [single];
        if (items.Count == 0) return;
        var vault = SessionTree.Tree.Vault.Items.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var options = new List<string> { "(none – inherit from folder or ask when connecting)" };
        options.AddRange(vault.Select(c => $"{c.Name}  ({c.DisplayUser})"));
        var current = items.Select(i => i.Node.Settings.CredentialId).Distinct().ToList();
        var preselect = current is [{ } id] ? vault.FindIndex(c => c.Id == id) + 1 : 0;
        if (_dialogs.Choose("Assign login", $"Login for {items.Count} selected entr{(items.Count == 1 ? "y" : "ies")}:", options, Math.Max(preselect, 0)) is not { } choice)
            return;
        Guid? credential = choice == 0 ? null : vault[choice - 1].Id;
        foreach (var item in items)
        {
            item.Node.Settings.CredentialId = credential;
            item.RefreshDisplay();
        }
        Persist();
        StatusText = credential is null
            ? $"Login removed from {items.Count} entr{(items.Count == 1 ? "y" : "ies")}"
            : $"Login “{vault[choice - 1].Name}” assigned to {items.Count} entr{(items.Count == 1 ? "y" : "ies")}";
    }

    /// <summary>Bereich (und Fenster) einer angeklickten Sitzung aktivieren – für den blauen Rahmen und Tastenkürzel.</summary>
    public void ActivateTab(SessionTabViewModel tab)
    {
        var owner = AllWorkspaces.FirstOrDefault(w => w.AllTabs.Contains(tab));
        if (owner?.Panes.FirstOrDefault(p => p.Tabs.Contains(tab)) is not { } pane) return;
        if (owner.ActivePane != pane) owner.ActivePane = pane;
        if (pane.SelectedTab != tab) pane.SelectedTab = tab;
        FocusedWorkspace = owner;
    }

    public void DuplicateInSplitView(SessionTabViewModel? tab)
    {
        if (tab is null || DuplicateTab(tab) is not { } copy) return;
        var owner = AllWorkspaces.FirstOrDefault(w => w.AllTabs.Contains(tab)) ?? Workspace;
        if (owner.Panes.Count == 1) owner.SetLayout(WorkspaceLayout.TwoColumns);
        var source = owner.Panes.FirstOrDefault(p => p.Tabs.Contains(tab)) ?? owner.ActivePane;
        var target = owner.Panes[(owner.Panes.IndexOf(source) + 1) % owner.Panes.Count];
        owner.Open(copy, target);
        StatusText = $"Opened again in split view: {copy.Connection.Name}";
    }

    private void OnTabAction(SessionTabViewModel tab, TabAction action)
    {
        switch (action)
        {
            case TabAction.Close:
                AllWorkspaces.FirstOrDefault(w => w.AllTabs.Contains(tab))?.Close(tab);
                break;
            case TabAction.Detach:
                if (AllWorkspaces.Any(w => w.AllTabs.Contains(tab))) DetachTab(tab);
                break;
            case TabAction.Save:
                SaveTransientSessionCommand.Execute(tab);
                break;
            case TabAction.Duplicate:
                // Gleiche Verbindung noch einmal im selben Fenster öffnen (wie PuTTY „Duplicate Session“)
                var owner = AllWorkspaces.FirstOrDefault(w => w.AllTabs.Contains(tab)) ?? Workspace;
                if (DuplicateTab(tab) is not { } copy) break;
                owner.Open(copy);
                StatusText = $"Opened again: {copy.Connection.Name}";
                break;
            case TabAction.DuplicateSplit:
                DuplicateInSplitView(tab);
                break;
        }
    }

    private IEnumerable<TerminalSessionViewModel> BroadcastTargets() =>
        AllTabs.Where(t => t.IsMultiExecutionTarget).Select(t => t.Terminal)
            .OfType<TerminalSessionViewModel>().Where(t => t.IsConnected);

    /// <summary>Die tatsächlich verbundenen Empfänger, auch in abgelösten Fenstern.</summary>
    public string? MultiExecRecipients(TerminalSessionViewModel? source)
    {
        if (!IsMultiExecutionEnabled || source is { IsConnected: true, Tab.IsMultiExecutionTarget: false }) return null;
        var targets = BroadcastTargets().Select(t => t.ConnectedEndpoint).ToList();
        return $"Multi-exec recipients ({targets.Count})" +
               string.Concat(targets.Select(t => $"\n• {string.Concat(t.Where(c => !char.IsControl(c) && !SnippetPreview.Invisible(c)))}"));
    }

    private string? SnippetRecipients() => MultiExecRecipients(FocusedWorkspace.ActiveTab?.Terminal);

    /// <summary>
    /// Multi-Execution: Eingaben einer markierten Session gehen an alle verbundenen, markierten
    /// Terminal-Tabs (MobaXterm „MultiExec“); sonst nur an die eigene Session.
    /// </summary>
    internal void RouteTerminalInput(TerminalSessionViewModel source, string data)
    {
        if (!IsMultiExecutionEnabled || !source.Tab.IsMultiExecutionTarget)
        {
            source.Send(data);
            return;
        }
        foreach (var terminal in BroadcastTargets()) terminal.Send(data);
    }

    public SessionTreeViewModel SessionTree { get; } = new();

    // ---- Abgelöste Fenster (zweiter Monitor) ----------------------------------------------------------

    /// <summary>Arbeitsbereiche in eigenen Fenstern (Tab „in neuem Fenster“).</summary>
    public System.Collections.ObjectModel.ObservableCollection<WorkspaceViewModel> DetachedWorkspaces { get; } = [];

    /// <summary>Die View erzeugt dafür ein Fenster.</summary>
    public event Action<WorkspaceViewModel>? DetachedWindowRequested;

    public IEnumerable<WorkspaceViewModel> AllWorkspaces => DetachedWorkspaces.Prepend(Workspace);
    public IEnumerable<SessionTabViewModel> AllTabs => AllWorkspaces.SelectMany(w => w.AllTabs);

    /// <summary>Workspace des zuletzt aktiven Fensters (für Snippets/Schnellsuche).</summary>
    public WorkspaceViewModel FocusedWorkspace { get; set; } = null!;

    /// <summary>Tab in ein neues Fenster verschieben (ohne die Session zu schließen).</summary>
    public WorkspaceViewModel DetachTab(SessionTabViewModel tab)
    {
        var source = AllWorkspaces.First(w => w.AllTabs.Contains(tab));
        var target = new WorkspaceViewModel();
        source.Detach(tab);
        target.Open(tab);
        DetachedWorkspaces.Add(target);
        DetachedWindowRequested?.Invoke(target);
        return target;
    }

    /// <summary>Tab aus einem anderen Fenster hierher holen (Drag &amp; Drop zwischen Fenstern).</summary>
    public void MoveTabToWorkspace(SessionTabViewModel tab, WorkspaceViewModel target, PaneViewModel? pane = null)
    {
        var source = AllWorkspaces.FirstOrDefault(w => w.AllTabs.Contains(tab));
        if (source is null) return;
        if (source == target)
        {
            if (pane is not null) target.MoveTab(tab, pane);
            return;
        }
        source.Detach(tab);
        target.Open(tab, pane);
    }

    /// <summary>Zusatzfenster wird geschlossen: Sessions zurück ins Hauptfenster statt sie zu beenden.</summary>
    public void CloseDetachedWorkspace(WorkspaceViewModel workspace)
    {
        foreach (var tab in workspace.AllTabs.ToList())
        {
            workspace.Detach(tab);
            Workspace.Open(tab);
        }
        DetachedWorkspaces.Remove(workspace);
        if (FocusedWorkspace == workspace) FocusedWorkspace = Workspace;
    }

    // ---- Snippets / Makros ----------------------------------------------------------------------------

    private SnippetsViewModel? _snippets;

    public SnippetsViewModel Snippets => _snippets ??= CreateSnippets();

    private SnippetsViewModel CreateSnippets()
    {
        var vm = new SnippetsViewModel(new DocumentSnippetStore(_store), (title, message) => _dialogs.Prompt(title, message), SendToTerminals);
        vm.Recipients = SnippetRecipients;
        vm.TeamChanged += (entry, library) => _ = SaveTeamSnippetAsync(entry, library);
        ShowCachedTeamSnippets(vm);
        return vm;
    }

    /// <summary>An das aktive Terminal senden – bei aktivem Multi-Exec an alle markierten Terminals.</summary>
    public void SendToTerminals(string text)
    {
        var active = FocusedWorkspace.ActiveTab?.Terminal;
        if (active is { IsConnected: true })
        {
            RouteTerminalInput(active, text);
        }
        else if (IsMultiExecutionEnabled)
        {
            foreach (var t in BroadcastTargets()) t.Send(text);
        }
        else
        {
            StatusText = "No connected terminal active – snippet not sent.";
        }
    }

    // ---- Schnellsuche (Strg+K) ------------------------------------------------------------------------

    private CommandPaletteViewModel? _palette;

    public CommandPaletteViewModel Palette => _palette ??= new CommandPaletteViewModel(
        () => SessionTree.Tree,
        () => Settings.RecentConnections,
        () => Settings.QuickConnectDefaultProtocol,
        PaletteActions);

    public ReachabilityMonitor? Reachability { get; private set; }

    /// <summary>Installierte Version (von der App gesetzt), z. B. „1.0.18“.</summary>
    [ObservableProperty] private string _appVersion = typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "";

    /// <summary>HostDeck sperren (von der App gesetzt).</summary>
    public Action? LockAction { get; set; }

    [RelayCommand]
    private void LockNow() => LockAction?.Invoke();

    /// <summary>Sicherung wiederherstellen (von der App gesetzt: prüft, sichert den aktuellen Stand, ersetzt, startet neu).</summary>
    public Action<string>? RestoreBackupAction { get; set; }

    /// <summary>Automatische Sicherungen (von der App gesetzt).</summary>
    public IBackupManager? BackupService { get; set; }

    /// <summary>Update-Prüfung (von der App gesetzt).</summary>
    public Action? CheckForUpdatesAction { get; set; }

    [RelayCommand]
    private void CheckForUpdates() => CheckForUpdatesAction?.Invoke();

    /// <summary>Zusätzliche Befehle der App-Schicht (z. B. Updates) für die Schnellsuche.</summary>
    public List<(string Title, string Keywords, Action Run)> AppActions { get; } = [];

    private IEnumerable<(string Title, string Keywords, Action Run)> PaletteActions()
    {
        foreach (var action in AppActions) yield return action;
        foreach (var (name, snapshot) in Settings.SavedWorkspaces.OrderBy(w => w.Key, StringComparer.OrdinalIgnoreCase))
            yield return ($"Open workspace: {name}  ({snapshot.ConnectionCount} sessions)", "workspace arbeitsbereich " + name, () => RestoreWorkspace(snapshot));
        yield return ("Save workspace as …", "workspace arbeitsbereich save speichern", () => SaveWorkspaceCommand.Execute(null));
        foreach (var name in Settings.SavedWorkspaces.Keys.Order())
            yield return ($"Delete workspace: {name}", "workspace arbeitsbereich delete löschen " + name, () => { Settings.SavedWorkspaces.Remove(name); SaveSettings(); });
        yield return ("Layout: single pane  (Ctrl+Shift+1)", "single layout 1", () => Workspace.SetLayout(WorkspaceLayout.Single));
        yield return ("Layout: two panes – vertical  (Ctrl+Shift+2)", "split vertical columns side by side 2", () => Workspace.SetLayout(WorkspaceLayout.TwoColumns));
        yield return ("Layout: two panes – horizontal  (Ctrl+Shift+3)", "split horizontal rows stacked 2", () => Workspace.SetLayout(WorkspaceLayout.TwoRows));
        yield return ("Layout: four panes  (Ctrl+Shift+4)", "grid quad four 2x2 4", () => Workspace.SetLayout(WorkspaceLayout.Grid));
        if (CanUndo) yield return ("Undo last change in the tree  (Ctrl+Z)", "undo rückgängig zurück", () => UndoCommand.Execute(null));
        if (CanRedo) yield return ("Redo  (Ctrl+Y)", "redo wiederholen wiederherstellen", () => RedoCommand.Execute(null));
        yield return ("Toggle multi-execution", "multiexec broadcast", () => IsMultiExecutionEnabled = !IsMultiExecutionEnabled);
        if (FocusedWorkspace.ActiveTab is { } current)
            yield return ($"Duplicate session in split view: {current.Connection.Name}  (Ctrl+Shift+D)", "duplicate split side by side nebeneinander kopie", () => DuplicateInSplitView(current));
        if (HasTeamLibrary)
        {
            yield return ("Sync libraries  (Ctrl+S)", "team library sync synchronisieren speichern share laufwerk", () => SyncTeamCommand.Execute(null));
            yield return ("Disconnect library …", "team library bibliothek trennen disconnect", () => DisconnectTeamLibraryCommand.Execute(null));
            yield return ("Discard unsaved library changes …", "team library verwerfen discard revert reset rückgängig", () => DiscardTeamChangesCommand.Execute(null));
            yield return ("Set library password …", "team library password passwort schützen protect master", () => SetTeamPasswordCommand.Execute(null));
            yield return ("Remove library password …", "team library password passwort entfernen remove unprotect", () => RemoveTeamPasswordCommand.Execute(null));
        }
        yield return (HasTeamLibrary ? "Connect another library …" : "Connect library (shared mRemoteNG file) …",
            "team bibliothek library share laufwerk gemeinsam confcons keepass onedrive", () => ConnectTeamLibraryCommand.Execute(null));
        yield return ("Create new library file (e.g. on OneDrive) …", "team bibliothek library neu new create onedrive personal persönlich", () => CreateLibraryCommand.Execute(null));
        yield return ("Import mRemoteNG file", "import confcons", () => ImportMRemoteNGCommand.Execute(null));
        yield return ("Export as mRemoteNG file", "export confcons", () => ExportMRemoteNGCommand.Execute(null));
        yield return ("Switch theme (system / dark / light)", "theme dark light dunkel hell", () => ToggleThemeCommand.Execute(null));
        yield return ("New connection", "new connection add", () => NewConnectionCommand.Execute(null));
        yield return ("New folder", "new folder add", () => NewFolderCommand.Execute(null));
        yield return ("New personal folder (top level, only for me)", "personal folder ordner privat mine eigene", () => NewPersonalFolderCommand.Execute(null));
        yield return ("Manage credentials (vault)", "vault credentials passwort", () => ManageVaultCommand.Execute(null));
        yield return ("Change master password", "password security sicherheit", () => ChangeMasterPasswordCommand.Execute(null));
        yield return ("Security overview", "security overview sicherheit übersicht audit policy richtlinie", () => ShowSecurityOverviewCommand.Execute(null));
        if (FocusedWorkspace.ActiveTab is { IsConnecting: true } connecting)
            yield return ($"Cancel connecting: {connecting.Title}", "abbrechen cancel stop verbindung", connecting.CancelConnect);
        yield return ("Close all tabs", "close all tabs", CloseAllTabs);
        yield return ("Lock HostDeck  (Ctrl+Alt+L)", "lock sperren", () => LockNowCommand.Execute(null));
        yield return ("Settings …", "settings optionen einstellungen preferences", () => OpenSettingsCommand.Execute(null));
        yield return ("Create personal backup …", "backup sicherung export datenbank", () => BackupCommand.Execute(null));
        yield return (Settings.ShowReachability ? "Hide online status in tree" : "Show online status in tree", "online status erreichbar ping", () =>
        {
            Settings.ShowReachability = !Settings.ShowReachability;
            SaveSettings();
            Reachability?.Invalidate();
            if (!Settings.ShowReachability) foreach (var i in SessionTree.AllItems) i.Reachability = Services.Reachability.Unknown;
        });
    }

    // ---- Arbeitsbereiche --------------------------------------------------------------------------

    public WorkspaceSnapshot CaptureWorkspace()
    {
        var snapshot = Capture(Workspace);
        foreach (var detached in DetachedWorkspaces)
        {
            var inner = Capture(detached);
            if (inner.ConnectionCount > 0) snapshot.Windows.Add(new DetachedWindowSnapshot { Placement = detached.Placement, Workspace = inner });
        }
        return snapshot;
    }

    private static WorkspaceSnapshot Capture(WorkspaceViewModel workspace) => new()
    {
        Layout = workspace.Layout,
        Panes = workspace.Panes.Select(p => p.Tabs.Where(t => !t.IsTransient).Select(t => t.Connection.Id).ToList()).ToList(),
    };

    private WorkspaceSnapshot? _shutdownSnapshot;

    /// <summary>
    /// Beim Schließen des Hauptfensters zuerst aufrufen: Danach werden die Zusatzfenster geschlossen und ihre Tabs
    /// wandern ins Hauptfenster – der Arbeitsbereich mit allen Fenstern muss vorher festgehalten werden.
    /// </summary>
    public void CaptureWorkspaceForShutdown() => _shutdownSnapshot = CaptureWorkspace();

    /// <summary>Öffnet die Sessions eines Arbeitsbereichs (zusätzlich zu bereits offenen Tabs).</summary>
    public int RestoreWorkspace(WorkspaceSnapshot snapshot)
    {
        var opened = OpenInto(Workspace, snapshot);
        foreach (var window in snapshot.Windows)
        {
            var target = new WorkspaceViewModel { Placement = window.Placement };
            if (OpenInto(target, window.Workspace) == 0) continue; // alle Verbindungen inzwischen gelöscht
            opened += target.TabCount;
            DetachedWorkspaces.Add(target);
            DetachedWindowRequested?.Invoke(target);
        }
        StatusText = $"Workspace restored: {opened} session(s)" + (snapshot.Windows.Count > 0 ? $" in {1 + snapshot.Windows.Count} windows" : "");
        return opened;
    }

    private int OpenInto(WorkspaceViewModel workspace, WorkspaceSnapshot snapshot)
    {
        if (WorkspaceViewModel.PaneCount(snapshot.Layout) > workspace.Panes.Count) workspace.SetLayout(snapshot.Layout);
        var opened = 0;
        for (var i = 0; i < snapshot.Panes.Count; i++)
        {
            var pane = workspace.Panes[Math.Min(i, workspace.Panes.Count - 1)];
            foreach (var id in snapshot.Panes[i])
            {
                if (SessionTree.Tree.Find(id) is not ConnectionNode node) continue; // inzwischen gelöscht
                workspace.Open(CreateTab(node, SessionTree.Tree.Vault, transient: false), pane);
                opened++;
            }
        }
        if (workspace.Panes.Count > 0) workspace.ActivePane = workspace.Panes[0];
        return opened;
    }

    [RelayCommand]
    private void SaveWorkspace()
    {
        var snapshot = CaptureWorkspace();
        if (snapshot.ConnectionCount == 0)
        {
            StatusText = "No saved connections open – nothing to save.";
            return;
        }
        if (_dialogs.Prompt("Save workspace", "Workspace name:", "") is not { Length: > 0 } name) return;
        Settings.SavedWorkspaces[name.Trim()] = snapshot;
        SaveSettings();
        StatusText = $"Workspace “{name.Trim()}” saved ({snapshot.ConnectionCount} sessions) – open it via Ctrl+K";
    }

    /// <summary>Treffer ausführen. <paramref name="split"/>: in einem neuen Split-Bereich öffnen (Strg+Enter).</summary>
    public void ExecutePaletteItem(PaletteItem? item, bool split = false)
    {
        if (item is null) return;
        PaneViewModel? pane = null;
        if (split && item.Kind != PaletteItemKind.Action)
        {
            if (FocusedWorkspace.Layout == WorkspaceLayout.Single) FocusedWorkspace.SetLayout(WorkspaceLayout.TwoColumns);
            pane = FocusedWorkspace.Panes.FirstOrDefault(p => p.IsEmpty) ?? FocusedWorkspace.Panes.FirstOrDefault(p => p != FocusedWorkspace.ActivePane);
        }

        switch (item.Kind)
        {
            case PaletteItemKind.Connection:
                FocusedWorkspace.Open(CreateTab(item.Connection!, SessionTree.Tree.Vault, transient: false), pane);
                if (SessionTree.FindByNode(item.Connection!) is { } treeItem) RevealInTree(treeItem);
                StatusText = $"Opened: {item.Connection!.Path}";
                break;
            case PaletteItemKind.QuickConnect:
                FocusedWorkspace.Open(CreateTab(item.QuickConnect!.ToConnection(), new CredentialVault(), transient: true), pane);
                StatusText = $"Quick connect: {item.QuickConnect.Protocol.DisplayName()} → {item.QuickConnect.Host}:{item.QuickConnect.EffectivePort}";
                break;
            case PaletteItemKind.Action:
                item.Action!();
                break;
        }
    }

    /// <summary>Eintrag im Baum sichtbar machen (Ordner aufklappen, auswählen).</summary>
    public void RevealInTree(TreeItemViewModel item)
    {
        for (var p = item.Parent; p is not null; p = p.Parent) p.IsExpanded = true;
        item.IsSelected = true;
    }

    private void RememberRecent(Guid id)
    {
        var recent = Settings.RecentConnections;
        recent.Remove(id);
        recent.Insert(0, id);
        if (recent.Count > 30) recent.RemoveRange(30, recent.Count - 30);
        SaveSettings();
    }

    private void CloseAllTabs()
    {
        foreach (var ws in AllWorkspaces.ToList())
            foreach (var tab in ws.AllTabs.ToList()) ws.Close(tab);
    }
    public WorkspaceViewModel Workspace { get; } = new();
    public AppSettings Settings { get; }
    public IReadOnlyList<string> QuickConnectHistory => Settings.QuickConnectHistory;
    public bool DeviceUnlockSupported => _store.DeviceUnlockSupported;
    public string StoreLocation => _store.Location;

    [ObservableProperty] private string _quickConnectText = "";
    [ObservableProperty] private string _statusText = "Ready";
    [ObservableProperty] private AppTheme _currentTheme;
    /// <summary>Tastatureingaben an alle markierten Terminal-Tabs senden (Engine folgt in Phase 4).</summary>
    [ObservableProperty] private bool _isMultiExecutionEnabled;
    [ObservableProperty] private bool _isDeviceUnlockEnabled;

    /// <summary>
    /// True erst, wenn die Datenbank erfolgreich geladen wurde. Vorher wird NIE gespeichert – sonst würde ein
    /// leerer Baum (nach einem Ladefehler) beim Beenden alle Verbindungen überschreiben.
    /// </summary>
    private bool _loadSucceeded;

    [ObservableProperty] private bool _isImporting;

    /// <summary>Nur für Tests/Aufrufer ohne UI-SynchronizationContext.</summary>
    public void Initialize(string? mRemoteNgDefaultFile = null) => InitializeAsync(mRemoteNgDefaultFile).GetAwaiter().GetResult();

    /// <summary>Beim Start: Theme anwenden, Bestand laden, beim ersten Start mRemoteNG-Übernahme anbieten.</summary>
    public async Task InitializeAsync(string? mRemoteNgDefaultFile = null)
    {
        _theme.Apply(Settings.Theme);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            SessionTree.Load(_store.Load());
            _loadSucceeded = true;
            ResetUndo();
            AppLog.Info($"Database loaded: {SessionTree.Tree.Connections.Count()} connections, {SessionTree.Tree.Folders.Count()} folders, {sw.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            AppLog.Error("Load database", ex);
            StatusText = "Database could not be loaded – nothing will be saved";
            _dialogs.ShowError("Connections could not be loaded",
                $"{ex.Message}\n\nTo protect your data, HostDeck will not save anything now. The database stays unchanged.\n" +
                "Please send the error log. Backups are in the “backups” folder next to the database.");
            return;
        }

        StatusText = $"{SessionTree.Tree.Connections.Count()} connections loaded";
        if (Settings.RestoreWorkspaceOnStart && Settings.LastWorkspace is { ConnectionCount: > 0 } last)
            RestoreWorkspace(last);

        await StartTeamLibraryAsync();

        Reachability = new ReachabilityMonitor(SessionTree, () => Settings.ShowReachability && !IsImporting && !IsLocked, SynchronizationContext.Current,
            id => AllWorkspaces.SelectMany(w => w.AllTabs).Any(t => t.Connection.Id == id && t.State is SessionState.Connected or SessionState.Connecting));
        Reachability.Start();

        if (!Settings.FirstRunImportOffered && !SessionTree.Tree.Root.Children.Any()
            && mRemoteNgDefaultFile is not null && File.Exists(mRemoteNgDefaultFile))
        {
            Settings.FirstRunImportOffered = true;
            SaveSettings();
            if (_dialogs.Confirm("mRemoteNG found",
                    $"An mRemoteNG connection file was found:\n{mRemoteNgDefaultFile}\n\nImport these connections now?"))
                await TryImportAsync(mRemoteNgDefaultFile);
        }
    }

    /// <summary>Beim Beenden: Stand (inkl. Auf-/Zuklapp-Zustand) speichern.</summary>
    private bool _isShutDown;

    public void Shutdown()
    {
        if (_isShutDown) return; // z. B. nach „Restore backup“ bereits erledigt
        _isShutDown = true;
        OfferTeamSyncOnExit();
        Reachability?.Dispose();
        Settings.LastWorkspace = _shutdownSnapshot ?? CaptureWorkspace();
        SaveSettings();
        Persist();
    }

    // ---- Persistenz -------------------------------------------------------------------------------

    private string BackupDirectory => Path.Combine(Path.GetDirectoryName(_store.Location) ?? ".", "backups");

    public bool Persist()
    {
        if (!_loadSucceeded)
        {
            AppLog.Info("Save skipped: database was not loaded successfully.");
            return false;
        }
        try
        {
            // Notbremse: Verschwinden auf einen Schlag mehr als die Hälfte der Verbindungen, vorher sichern.
            // Auch kleine und reine Vault-Datenbanken schützen: Komplettverlust ⇒ immer vorher sichern (HD-01).
            // Schlägt die Sicherung fehl, wird NICHT gespeichert (Ausnahme ⇒ unten abgefangen).
            var before = _store.CountConnections();
            var after = SessionTree.Tree.Connections.Count();
            var beforeVault = _store.CountCredentials();
            var afterVault = SessionTree.Tree.Vault.Count;
            if (IsDrasticLoss(before, after) || IsDrasticLoss(beforeVault, afterVault))
            {
                var backup = _store.Backup(BackupDirectory);
                AppLog.Info($"Automatic backup before saving ({before} → {after} connections, {beforeVault} → {afterVault} vault entries): {backup}");
            }
            _store.Save(SessionTree.Tree);
            _treeVersion++;
            if (HasTeamLibrary) RefreshTeamPending();
            RecordUndoStep();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Data.Common.DbException)
        {
            AppLog.Error("Save", ex);
            StatusText = "Saving failed!";
            _dialogs.ShowError("Saving failed", ex.Message);
            return false;
        }
    }

    /// <summary>Mehr als die Hälfte von mindestens 10 Einträgen weg – oder alles weg.</summary>
    internal static bool IsDrasticLoss(int before, int after) =>
        (before >= 10 && after < before / 2) || (before > 0 && after == 0);

    [RelayCommand]
    private void ChangeMasterPassword()
    {
        if (_dialogs.AskChangeMasterPassword() is not { } input) return;
        try
        {
            _store.ChangeMasterPassword(input.Current, input.New);
            StatusText = "Master password changed";
            SecurityEvents.Record(SecurityEventKind.MasterPasswordChanged);
        }
        catch (UnauthorizedAccessException)
        {
            SecurityEvents.Record(SecurityEventKind.UnlockFailed, "context=change-master-password");
            _dialogs.ShowError("Master password", "The current master password is wrong.");
        }
        catch (ArgumentException ex)
        {
            _dialogs.ShowError("Master password", ex.Message);
        }
    }

    partial void OnIsDeviceUnlockEnabledChanged(bool value)
    {
        if (value == _store.HasDeviceUnlock) return;
        try
        {
            _store.SetDeviceUnlock(value);
            StatusText = value ? "Unlock without password enabled on this PC" : "Unlock without password disabled";
            SecurityEvents.Record(SecurityEventKind.DeviceUnlockChanged, value ? "enabled" : "disabled");
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or IOException or System.Security.Cryptography.CryptographicException)
        {
            _dialogs.ShowError("Remember on this PC", ex.Message);
            IsDeviceUnlockEnabled = _store.HasDeviceUnlock;
        }
    }

    // ---- Verbinden --------------------------------------------------------------------------------

    [RelayCommand]
    private void Open(TreeItemViewModel? item)
    {
        switch (item?.Node)
        {
            case ConnectionNode connection:
                Workspace.Open(CreateTab(connection, SessionTree.Tree.Vault, transient: false));
                StatusText = $"Opened: {connection.Path}";
                break;
            case FolderNode:
                item.IsExpanded = !item.IsExpanded;
                break;
        }
    }

    /// <summary>Tree-Eintrag auf einen Bereich gezogen: Verbindung dort öffnen, Ordner im Split-Screen.</summary>
    public void OpenInPane(TreeItemViewModel item, PaneViewModel pane)
    {
        if (item.Node is ConnectionNode connection)
        {
            var owner = AllWorkspaces.FirstOrDefault(w => w.Panes.Contains(pane)) ?? Workspace;
            owner.Open(CreateTab(connection, SessionTree.Tree.Vault, transient: false), pane);
            StatusText = $"Opened: {connection.Path}";
        }
        else
        {
            OpenAllTiled(item);
        }
    }

    /// <summary>Öffnet alle Verbindungen eines Ordners im Split-Screen.</summary>
    [RelayCommand]
    private void OpenAllTiled(TreeItemViewModel? folder)
    {
        if (folder?.Node is not FolderNode f) return;
        var tabs = f.Descendants().OfType<ConnectionNode>()
            .Select(c => CreateTab(c, SessionTree.Tree.Vault, transient: false)).ToList();
        Workspace.OpenTiled(tabs);
        StatusText = $"{tabs.Count} sessions from “{f.Name}” opened";
    }

    /// <summary>
    /// Quick-Connect: zuerst exakter Treffer (Name oder Hostname) im Baum, sonst Eingabe parsen
    /// (<c>ssh user@host:22</c>, <c>rdp://host</c>, IP …).
    /// </summary>
    [RelayCommand]
    private void QuickConnect()
    {
        var text = QuickConnectText.Trim();
        if (text.Length == 0) return;

        var existing = SessionTree.Tree.Connections.FirstOrDefault(c =>
            string.Equals(c.Name, text, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Hostname, text, StringComparison.OrdinalIgnoreCase));

        // Protokoll ausdrücklich gewählt (nicht „Auto“) und der Eintrag im Baum nutzt ein anderes ⇒ gleicher Host,
        // aber mit dem gewählten Protokoll (z. B. Server per RDP gespeichert, jetzt kurz per SSH drauf)
        // Eintrag einer Bibliothek (von Kollegen pflegbar), nur über den Namen gefunden ⇒ Ziel vorher zeigen
        if (existing is not null && LibraryOf(existing) is not null
            && !string.Equals(existing.Hostname.Trim(), text, StringComparison.OrdinalIgnoreCase)
            && !_dialogs.Confirm("Quick connect", $"“{text}” is the library entry “{existing.Path}”.\n\nConnect to {existing.Hostname}?"))
            return;

        if (existing is not null && QuickConnectProtocol.Value is { } chosen
            && !SameProtocol(Core.Inheritance.SettingsResolver.Resolve(existing).Protocol ?? ProtocolKind.Rdp, chosen)
            && !string.IsNullOrWhiteSpace(existing.Hostname))
        {
            var user = Core.Inheritance.SettingsResolver.Resolve(existing).Username;
            var hostText = string.IsNullOrWhiteSpace(user) || chosen is ProtocolKind.Vnc or ProtocolKind.Https
                ? existing.Hostname.Trim() : $"{user.Trim()}@{existing.Hostname.Trim()}";
            if (QuickConnectParser.TryParse(hostText, chosen, out var sameHost, inferFromPort: false))
            {
                var connection = sameHost!.ToConnection();
                connection.Name = $"{existing.Name} ({chosen.DisplayName()})";
                Workspace.Open(CreateTab(connection, new CredentialVault(), transient: true));
                StatusText = $"Quick connect: {chosen.DisplayName()} → {existing.Hostname} (entry “{existing.Name}” uses another protocol)";
                RememberQuickConnect(text);
                QuickConnectText = "";
                return;
            }
        }

        if (existing is not null)
        {
            Workspace.Open(CreateTab(existing, SessionTree.Tree.Vault, transient: false));
            StatusText = $"Opened: {existing.Path}";
        }
        else if (QuickConnectParser.LooksLikeInlinePassword(text))
        {
            QuickConnectText = "";
            StatusText = "Quick connect: passwords can't be entered here (they would end up in the history). Use user@host – you will be asked for the password.";
            return;
        }
        else if (QuickConnectParser.TryParse(text, QuickConnectProtocol.Value ?? Settings.QuickConnectDefaultProtocol, out var target, inferFromPort: QuickConnectProtocol.Value is null))
        {
            Workspace.Open(CreateTab(target!.ToConnection(), new CredentialVault(), transient: true));
            StatusText = target.Protocol == ProtocolKind.Serial
                ? $"Quick connect: serial console {target.Host} ({target.BaudRate ?? 9600} baud)"
                : $"Quick connect: {target.Protocol.DisplayName()} → {target.Host}:{target.EffectivePort}";
            text = target.HistoryText; // nur geprüfte Felder speichern
        }
        else
        {
            StatusText = $"Quick connect: “{text}” not understood (example: ssh admin@10.0.0.1:22)";
            return;
        }

        RememberQuickConnect(text);
        QuickConnectText = "";
    }

    /// <summary>SSH1-Einträge aus mRemoteNG verbinden ohnehin per SSH (2) ⇒ für die Schnellverbindung dasselbe Protokoll.</summary>
    private static bool SameProtocol(ProtocolKind a, ProtocolKind b) =>
        a == b || (a is ProtocolKind.Ssh1 or ProtocolKind.Ssh2 && b is ProtocolKind.Ssh1 or ProtocolKind.Ssh2);

    /// <summary>Auswahl neben dem Quick-Connect-Feld: „Auto“ (Standard bzw. am Port erkannt) oder ein festes Protokoll.</summary>
    public IReadOnlyList<QuickConnectProtocolOption> QuickConnectProtocols { get; } =
    [
        new(null, "Auto"),
        new(ProtocolKind.Ssh2, "SSH"),
        new(ProtocolKind.Rdp, "RDP"),
        new(ProtocolKind.Telnet, "Telnet"),
        new(ProtocolKind.Vnc, "VNC"),
        new(ProtocolKind.Https, "HTTPS"),
    ];

    [ObservableProperty] private QuickConnectProtocolOption _quickConnectProtocol = new(null, "Auto");

    partial void OnQuickConnectProtocolChanged(QuickConnectProtocolOption value)
    {
        // gleiche Instanz aus der Liste verwenden (für die Auswahl in der ComboBox)
        var match = QuickConnectProtocols.FirstOrDefault(o => o.Value == value.Value);
        if (match is not null && !ReferenceEquals(match, value)) QuickConnectProtocol = match;
    }

    private void RememberQuickConnect(string text)
    {
        var history = Settings.QuickConnectHistory;
        history.RemoveAll(h => string.Equals(h, text, StringComparison.OrdinalIgnoreCase));
        history.Insert(0, text);
        if (history.Count > MaxHistory) history.RemoveRange(MaxHistory, history.Count - MaxHistory);
        SaveSettings();
        OnPropertyChanged(nameof(QuickConnectHistory));
    }

    /// <summary>Quick-Connect-Session dauerhaft in den Baum übernehmen.</summary>
    [RelayCommand]
    private void SaveTransientSession(SessionTabViewModel? tab)
    {
        if (tab is not { IsTransient: true }) return;
        if (tab.Connection.Parent is null) // nie denselben Knoten zweimal einhängen (HD-12)
        {
            var c = tab.Connection;
            var port = Core.Inheritance.SettingsResolver.Resolve(c).Port;
            var twin = SessionTree.Tree.Connections.FirstOrDefault(x => x != c
                && string.Equals(x.Hostname, c.Hostname, StringComparison.OrdinalIgnoreCase)
                && Core.Inheritance.SettingsResolver.Resolve(x) is var r && r.Protocol == c.Settings.Protocol && r.Port == port);
            if (twin is not null && !_dialogs.Confirm("Save connection",
                    $"“{twin.Path}” already connects to {c.Hostname}:{port}.\n\nSave another entry anyway?"))
                return;
            if (BlockReadOnlyTeam(TargetIsReadOnlyTeam()) || !SessionTree.TryAddTransient(c, Persist))
            {
                StatusText = "Quick connection not saved. Select a writable folder and try again.";
                return;
            }
        }
        foreach (var other in AllTabs.Where(t => t.IsTransient && t.Connection == tab.Connection).ToList()) other.MarkSaved();
        StatusText = $"“{tab.Connection.Name}” saved";
    }

    // ---- Bearbeiten -------------------------------------------------------------------------------

    [RelayCommand]
    private void NewFolder()
    {
        if (BlockReadOnlyTeam(TargetIsReadOnlyTeam())) return;
        SessionTree.Add(new FolderNode("New folder") { IsExpanded = true });
    }

    /// <summary>Persönlicher Ordner auf oberster Ebene (nie in der Team-Bibliothek) – Name wird gleich abgefragt.</summary>
    [RelayCommand]
    private void NewPersonalFolder()
    {
        var name = _dialogs.Prompt("New personal folder", "Name (only visible to you, not shared with the team):", "My connections");
        if (string.IsNullOrWhiteSpace(name)) return;
        SessionTree.ClearSelection();
        SessionTree.Add(new FolderNode(name.Trim()) { IsExpanded = true });
        StatusText = $"Personal folder “{name.Trim()}” created";
    }

    [RelayCommand]
    private void NewConnection()
    {
        if (BlockReadOnlyTeam(TargetIsReadOnlyTeam())) return;
        var item = SessionTree.Add(new ConnectionNode("New connection") { Hostname = "" });
        if (!Edit(item))
        {
            SessionTree.Delete(item); // abgebrochen ⇒ nicht als leere Verbindung stehen lassen
        }
    }

    /// <summary>
    /// Duplizieren (Strg+D / Kontextmenü): Kopie direkt unter dem Original, alle Einstellungen und
    /// Zugangsdaten übernommen. Bei Verbindungen öffnet sich sofort der Eigenschaften-Dialog, damit nur
    /// noch Name und Host angepasst werden müssen; Abbrechen verwirft die Kopie.
    /// </summary>
    [RelayCommand]
    private void Duplicate(TreeItemViewModel? item)
    {
        if (item is null || BlockReadOnlyTeam(IsReadOnlyTeamNode(item.Node))) return;
        var copy = DeepCopy(item.Node);
        copy.Name = $"{item.Node.Name} (copy)";
        var vm = SessionTree.InsertAfter(item, copy);
        if (copy is ConnectionNode)
        {
            if (!Edit(vm)) SessionTree.Delete(vm);
            return;
        }
        Persist();
        StatusText = $"Duplicated: {copy.Path}";
    }

    private static TreeNode DeepCopy(TreeNode node)
    {
        TreeNode copy = node switch
        {
            FolderNode f => new FolderNode(f.Name) { IsExpanded = f.IsExpanded },
            ConnectionNode c => new ConnectionNode(c.Name) { Hostname = c.Hostname },
            _ => throw new NotSupportedException(node.GetType().Name),
        };
        copy.Settings = node.Settings.Clone();
        foreach (var (k, v) in node.Extensions) copy.Extensions[k] = v;
        if (node is FolderNode folder)
            foreach (var child in folder.Children)
                ((FolderNode)copy).Add(DeepCopy(child));
        return copy;
    }

    /// <summary>Eigenschaften bearbeiten (F4 / Doppelklick mit Alt / Kontextmenü).</summary>
    [RelayCommand]
    private void EditItem(TreeItemViewModel? item)
    {
        // Mehrfachauswahl (Strg/Umschalt+Klick) ⇒ alle markierten Verbindungen gleichzeitig bearbeiten
        if (SessionTree.MultiSelection is { Count: > 1 } selection && (item is null || selection.Contains(item)))
        {
            EditMany(selection);
            return;
        }
        Edit(item);
    }

    /// <summary>
    /// Eigenschaften mehrerer Verbindungen auf einmal: Der Dialog zeigt die Werte der ersten, übernommen werden nur die
    /// geänderten Felder – z. B. „Protokoll/Port“, „alle auf geerbt“, Login, RDP-Optionen. Name und Adresse bleiben je Eintrag.
    /// </summary>
    private void OnTreeItemsMoved(IReadOnlyList<TreeItemViewModel> items, TreeItemViewModel? folder)
    {
        var what = items.Count == 1 ? $"“{items[0].Name}”" : $"{items.Count} entries";
        StatusText = $"Moved {what} to {(folder is null ? "the top level" : $"“{folder.Name}”")} – Ctrl+Z to undo";
        // Offene Sitzungen laufen weiter; ihr Tab-Tooltip zeigt den neuen Pfad
        foreach (var tab in AllWorkspaces.SelectMany(w => w.AllTabs)) tab.NotifyPathChanged();
        Reachability?.Invalidate();
    }

    private void EditMany(IReadOnlyList<TreeItemViewModel> selection)
    {
        var items = selection.Where(i => i.Node is ConnectionNode && !IsReadOnlyTeamNode(i.Node)).ToList();
        var skipped = selection.Count - items.Count;
        if (items.Count == 0)
        {
            BlockReadOnlyTeam(selection.Any(i => IsReadOnlyTeamNode(i.Node)));
            return;
        }
        var targetsBefore = items.ToDictionary(i => i, i => TeamTargetsOf(i.Node));
        var first = items[0];
        var editor = new ConnectionEditorViewModel(first.Node, SessionTree.Tree.Vault) { BulkCount = items.Count, IsSharedLibraryEntry = LibraryOf(first.Node) is not null };
        if (!_dialogs.EditConnection(editor)) return; // übernimmt die Änderungen bereits beim ersten Eintrag
        var failed = new List<string>();
        foreach (var item in items.Skip(1))
        {
            var target = new ConnectionEditorViewModel(item.Node, SessionTree.Tree.Vault) { IsSharedLibraryEntry = LibraryOf(item.Node) is not null };
            editor.CopyChangesTo(target);
            if (target.Apply() is { } error) failed.Add($"{item.Name}: {error}");
        }
        foreach (var item in items)
        {
            item.RefreshDisplay();
            TrustEditedTeamTargets(item.Node, targetsBefore[item]);
        }
        SessionTree.ApplyFilter();
        Persist();
        Reachability?.Invalidate();
        StatusText = $"{items.Count - failed.Count} connections changed" + (skipped > 0 ? $" ({skipped} folder(s)/read-only entries skipped)" : "")
                     + (failed.Count > 0 ? $", {failed.Count} not changed" : "");
        if (failed.Count > 0)
            _dialogs.ShowError("Some connections were not changed",
                string.Join(Environment.NewLine, failed.Take(15)) + (failed.Count > 15 ? $"{Environment.NewLine}… and {failed.Count - 15} more" : ""));
    }

    private bool Edit(TreeItemViewModel? item)
    {
        if (item is null) return false;
        var readOnlyTeam = IsReadOnlyTeamNode(item.Node);
        var before = readOnlyTeam ? Core.Sync.TreeMerge.Fingerprint(item.Node) : null;
        var original = readOnlyTeam ? (Name: item.Node.Name, Host: (item.Node as ConnectionNode)?.Hostname, Settings: item.Node.Settings.Clone()) : default;
        var targetsBefore = TeamTargetsOf(item.Node);
        var editor = new ConnectionEditorViewModel(item.Node, SessionTree.Tree.Vault) { IsSharedLibraryEntry = LibraryOf(item.Node) is not null };
        if (!_dialogs.EditConnection(editor)) return false;
        if (readOnlyTeam && Core.Sync.TreeMerge.Fingerprint(item.Node) != before)
        {
            // Schreibgeschützte Team-Kopie: nur Persönliches (Login-Zuordnung, Favorit) bleibt, alles andere wird zurückgesetzt
            var credential = item.Node.Settings.CredentialId;
            var favorite = item.Node.Settings.Favorite;
            item.Node.Name = original.Name;
            if (item.Node is ConnectionNode c) c.Hostname = original.Host ?? "";
            item.Node.Settings = original.Settings;
            item.Node.Settings.CredentialId = credential;
            item.Node.Settings.Favorite = favorite;
            item.NotifyNameChanged();
            item.RefreshDisplay();
            Persist();
            _dialogs.ShowInfo("Team library is read-only",
                "Changes to team entries are not kept on a read-only copy and were undone.\nYour own login assignment (vault) and favorite are kept.");
            return true;
        }
        item.NotifyNameChanged();
        item.RefreshDisplay(); // Ordner: Kinder erben ggf. neue Werte
        SessionTree.ApplyFilter();
        TrustEditedTeamTargets(item.Node, targetsBefore); // nur selbst geänderte Ziele gelten als bestätigt
        Persist();
        StatusText = $"Saved: {item.Node.Path}";
        return true;
    }

    [RelayCommand]
    private void Rename(TreeItemViewModel? item)
    {
        if (item is null || BlockReadOnlyTeam(IsReadOnlyTeamNode(item.Node))) return;
        if (_dialogs.Prompt("Rename", "New name:", item.Name) is not { Length: > 0 } name) return;
        item.Name = name;
        Persist();
    }

    /// <summary>Nach „Einstellungen speichern“ (z. B. Update-Quelle neu prüfen).</summary>
    public event Action? SettingsApplied;

    /// <summary>HostDeck ist gesperrt (von der App gesetzt) – Hintergrundprüfungen pausieren, Dialoge werden abgewiesen (HD-07).</summary>
    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (_isLocked == value) return;
            _isLocked = value;
            Services.AppLockState.IsLocked = value;
            if (!value) Unlocked?.Invoke();
        }
    }
    private bool _isLocked;

    /// <summary>Nach dem Entsperren (z. B. zurückgehaltene Meldungen zeigen).</summary>
    public event Action? Unlocked;

    /// <summary>Übernahme der Bibliotheksliste aus dem letzten Einstellungsdialog (läuft asynchron; für Tests).</summary>
    internal Task LibrarySettingsTask { get; private set; } = Task.CompletedTask;

    [RelayCommand]
    private void OpenSettings()
    {
        var editor = new SettingsViewModel(Settings, !string.IsNullOrEmpty(_store.ReadDocument(SettingsViewModel.UpdateTokenDocument)))
        {
            AppVersion = AppVersion,
            CheckForUpdates = CheckForUpdatesAction,
            Backups = BackupService,
            RestoreBackup = RestoreBackupAction,
            LibraryRows = LibraryRows(),
            TeamFiles = Libraries.Where(l => !l.ReadOnly && Team.TeamLibraryFile.Resolve(l.Path) is not null)
                .Select(l => new SettingsViewModel.TeamFileOption(NameOf(l), Team.TeamLibraryFile.Resolve(l.Path)!)).ToList(),
        };
        if (!_dialogs.EditSettings(editor)) return;
        var themeChanged = editor.ThemeChanged;
        editor.Apply();
        SecurityPolicy.Current.Apply(Settings);
        if (editor.UpdateToken.Trim() is { Length: > 0 } token)
        {
            _store.WriteDocument(SettingsViewModel.UpdateTokenDocument, token); // verschlüsselt in der Datenbank
            Settings.LastUpdateCheckUtc = null;
        }
        SaveSettings();
        SettingsApplied?.Invoke();
        if (editor.RetentionChanged) RunSafe(() => BackupService?.ApplyRetention(), "Apply backup retention");
        RunSafe(() => { if (editor.ApplyTeamBackupPolicy()) _ = RunTeamBackupAsync(); }, "Save library backup policy");
        LibrarySettingsTask = ApplyLibrarySettingsAsync(editor.Libraries.ToList());
        if (themeChanged) { CurrentTheme = Settings.Theme; _theme.Apply(Settings.Theme); }
        Reachability?.Invalidate();
        if (!Settings.ShowReachability) foreach (var i in SessionTree.AllItems) i.Reachability = Services.Reachability.Unknown;
        foreach (var t in AllTabs.Select(t => t.Terminal).OfType<TerminalSessionViewModel>()) t.HighlightingEnabled = Settings.TerminalHighlighting;
        StatusText = "Settings saved";
    }

    [RelayCommand]
    private void Backup()
    {
        // Namensvorschlag: Dateiname_Datum.Endung, z. B. HostDeck-Personal-Backup_20261122.hdk
        var suggested = $"HostDeck-Personal-Backup_{DateTime.Now:yyyyMMdd}.hdk";
        if (_dialogs.SaveFile("Create personal backup", "HostDeck personal backup (*.hdk)|*.hdk", suggested) is not { } target) return;
        try
        {
            Persist();
            var file = _store.BackupTo(target);
            _dialogs.ShowInfo("Personal backup created",
                $"{file}\n{file}.key\n\nBoth files belong together. To restore: close HostDeck and copy the files as " +
                "connections.hdk / connections.hdk.key to %APPDATA%\\HostDeck. They open with the master password that was valid at the time of the backup.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            _dialogs.ShowError("Backup failed", ex.Message);
        }
    }

    [RelayCommand]
    private void ManageVault()
    {
        _dialogs.ManageVault(new CredentialVaultViewModel(SessionTree.Tree));
        SessionTree.Load(SessionTree.Tree); // Anzeige (z. B. Benutzer in Tooltips) aktualisieren
        Persist();
    }

    [RelayCommand]
    private void Delete(TreeItemViewModel? item)
    {
        if (item is null || BlockReadOnlyTeam(IsReadOnlyTeamNode(item.Node))) return;
        SessionTree.Delete(item);
        StatusText = $"Deleted: {item.Name}";
    }

    // ---- Layout / Theme ---------------------------------------------------------------------------

    public string ThemeToolTip => CurrentTheme switch
    {
        AppTheme.System => "Theme: System (follows Windows) – click for Dark",
        AppTheme.Dark => "Theme: Dark – click for Light",
        _ => "Theme: Light – click for System",
    };

    partial void OnCurrentThemeChanged(AppTheme value) => OnPropertyChanged(nameof(ThemeToolTip));

    [RelayCommand]
    private void ToggleTheme()
    {
        // System → Dark → Light → System
        CurrentTheme = CurrentTheme switch { AppTheme.System => AppTheme.Dark, AppTheme.Dark => AppTheme.Light, _ => AppTheme.System };
        Settings.Theme = CurrentTheme;
        _theme.Apply(CurrentTheme);
        SaveSettings();
    }

    [RelayCommand]
    private void ToggleMultiExecution() => IsMultiExecutionEnabled = !IsMultiExecutionEnabled;

    // ---- Import / Export --------------------------------------------------------------------------

    [RelayCommand]
    private async Task ImportMRemoteNG()
    {
        var path = _dialogs.OpenFile("Import mRemoteNG connections", "mRemoteNG connection file (*.xml)|*.xml|All files|*.*");
        if (path is not null) await TryImportAsync(path);
    }

    /// <summary>Nur für Aufrufer ohne UI-SynchronizationContext (Tests).</summary>
    public bool TryImport(string path) => TryImportAsync(path).GetAwaiter().GetResult();

    /// <summary>
    /// Import im Hintergrund (Oberfläche bleibt bedienbar). Leerer Bestand ⇒ Import wird übernommen, sonst landet
    /// er in einem neuen Ordner „Import &lt;Datei&gt; &lt;Datum&gt;“ – bestehende Verbindungen werden nie überschrieben.
    /// </summary>
    public async Task<bool> TryImportAsync(string path)
    {
        if (IsImporting) return false;
        // HD-01: Neuaufbau nach Ladefehler. Der Schreibschutz (_loadSucceeded = false) bleibt bestehen, bis der neue
        // Stand vollständig importiert UND in eine neue, geprüfte Datei geschrieben wurde. Ohne Sicherung kein Neuaufbau.
        var rebuild = !_loadSucceeded;
        if (rebuild)
        {
            if (!_dialogs.Confirm("Rebuild?",
                    "The existing database could not be loaded. Import into a new database?\n\n" +
                    "The existing database is backed up to the “backups” folder first."))
                return false;
            try { AppLog.Info($"Backup before rebuild: {_store.Backup(BackupDirectory)}"); }
            catch (Exception ex)
            {
                AppLog.Error("Backup before rebuild", ex);
                StatusText = "Rebuild cancelled – backup failed";
                _dialogs.ShowError("Rebuild cancelled",
                    $"The existing database could not be backed up ({ex.Message}).\n\n" +
                    "To protect your data, nothing was changed. Free disk space or check the “backups” folder and try again.");
                return false;
            }
        }

        IsImporting = true;
        StatusText = $"Importing {Path.GetFileName(path)} …";
        var ui = SynchronizationContext.Current;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // Passwortdialog im UI-Thread, Import selbst im Hintergrund
            string? AskPassword(MasterPasswordRequest r)
            {
                string? answer = null;
                void Ask() => answer = _dialogs.AskMasterPassword(r.SourceName, r.PreviousAttemptFailed, r.Attempt, r.MaxAttempts);
                if (ui is null || SynchronizationContext.Current == ui) Ask();
                else ui.Send(_ => Ask(), null);
                return answer;
            }

            var importer = new ConfConsImporter(new ConfConsImportOptions
            {
                CredentialExtraction = Settings.CredentialExtraction,
                MasterPasswordProvider = AskPassword,
            });

            ConfConsImportResult result;
            try
            {
                result = await Task.Run(() => importer.ImportFile(path));
            }
            catch (ConfConsAuthenticationException ex) when (ex.Cancelled)
            {
                StatusText = "Import cancelled";
                return false;
            }
            catch (Exception ex) when (ex is ConfConsAuthenticationException or ConfConsFormatException or IOException or UnauthorizedAccessException)
            {
                StatusText = "Import failed";
                _dialogs.ShowError("Import failed", ex.Message);
                return false;
            }
            AppLog.Info($"Import read: {result.Statistics.Connections} connections, {result.Statistics.Folders} folders, {sw.ElapsedMilliseconds} ms");

            if (rebuild)
            {
                // Neuer Bestand = nur der Import (nie etwas, das nach dem Ladefehler im Speicher entstanden ist)
                OfferSecurityFixes(result.Tree.Root);
                try { _store.Rebuild(result.Tree); }
                catch (Exception ex)
                {
                    AppLog.Error("Rebuild", ex);
                    StatusText = "Rebuild failed – nothing was changed";
                    _dialogs.ShowError("Rebuild failed",
                        $"{ex.Message}\n\nThe existing database stays unchanged and nothing will be saved.");
                    return false;
                }
                SessionTree.Load(result.Tree);
                _loadSucceeded = true;
                ResetUndo();
                AppLog.Info($"Database rebuilt from import: {sw.ElapsedMilliseconds} ms");
            }
            else
            {
                var current = SessionTree.Tree;
                var selected = SessionTree.SelectedItem?.Node;
                FolderNode? folder = null;
                Guid[] newCredentials = [];
                var saved = false;
                try
                {
                    if (!current.Root.Children.Any() && current.Vault.Count == 0)
                    {
                        OfferSecurityFixes(result.Tree.Root);
                        SessionTree.Load(result.Tree);
                    }
                    else
                    {
                        newCredentials = result.Tree.Vault.Items.Where(c => current.Vault.Get(c.Id) is null).Select(c => c.Id).ToArray();
                        folder = MergeInto(current, result.Tree, $"Import {Path.GetFileNameWithoutExtension(path)} {DateTime.Now:yyyy-MM-dd HH-mm}");
                        OfferSecurityFixes(folder);
                        SessionTree.Load(current);
                    }
                    saved = Persist();
                    if (!saved) return false;
                }
                finally
                {
                    // Ein fehlgeschlagener Import darf auch beim nächsten Speichern nicht mitgeschrieben werden.
                    if (!saved)
                    {
                        if (folder is not null) current.Root.Remove(folder);
                        foreach (var id in newCredentials) current.Vault.Remove(id);
                        SessionTree.Load(current);
                        SessionTree.SelectedItem = selected is null ? null : SessionTree.FindByNode(selected);
                        StatusText = "Import failed. The previous connections were restored.";
                    }
                }
                AppLog.Info($"Import saved: {sw.ElapsedMilliseconds} ms");
            }

            Settings.LastImportPath = path;
            SaveSettings();
            SecurityEvents.Record(SecurityEventKind.Import,
                $"file={Path.GetFileName(path)} connections={result.Statistics.Connections} folders={result.Statistics.Folders} warnings={result.Warnings.Count}");
            StatusText = $"{result.Statistics.Connections} connections in {result.Statistics.Folders} folders imported"
                         + (result.Warnings.Count > 0 ? $" – {result.Warnings.Count} warning(s)" : "");
            if (result.Warnings.Count > 0)
                _dialogs.ShowInfo("Import finished with warnings", string.Join(Environment.NewLine, result.Warnings.Take(30)));
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Import", ex);
            StatusText = "Import failed";
            _dialogs.ShowError("Import failed", ex.Message);
            return false;
        }
        finally
        {
            IsImporting = false;
        }
    }

    /// <summary>
    /// mRemoteNG speichert „Server-Zertifikat nicht prüfen“ als Standard explizit an jedem Knoten. Anbieten,
    /// diese Einträge auf den sicheren HostDeck-Standard (warnen) zurückzusetzen.
    /// </summary>
    internal int OfferSecurityFixes(ConnectionTree imported) => OfferSecurityFixes(imported.Root);

    /// <param name="scope">Teilbaum, der neu übernommen wurde (Import-Ordner oder Wurzel); Vererbung wird dort aufgelöst, wo er hängt.</param>
    internal int OfferSecurityFixes(FolderNode scope)
    {
        var insecure = scope.Descendants().Where(n => n.Settings.Rdp.AuthenticationLevel == RdpAuthenticationLevel.NoAuth).ToList();
        var affectedConnections = scope.Descendants().OfType<ConnectionNode>().Count(c =>
            Core.Inheritance.SettingsResolver.Resolve(c) is { Protocol: ProtocolKind.Rdp, Rdp.AuthenticationLevel: RdpAuthenticationLevel.NoAuth });
        if (affectedConnections == 0) return 0;
        if (!_dialogs.Confirm("Security check",
                $"{affectedConnections} RDP connection(s) do not verify the server certificate (mRemoteNG default). " +
                "This allows man-in-the-middle attacks to go unnoticed.\n\n" +
                "Switch to the secure default “warn on invalid certificate”? (recommended)"))
            return 0;
        foreach (var node in insecure) node.Settings.Rdp.AuthenticationLevel = null; // erbt sicheren Standard
        StatusText = $"{affectedConnections} RDP connection(s) switched to certificate verification";
        return affectedConnections;
    }

    internal static FolderNode MergeInto(ConnectionTree target, ConnectionTree imported, string folderName)
    {
        var existingIds = target.Root.Descendants().Select(n => n.Id).Append(target.Root.Id).ToHashSet();
        // Dieselbe Datei erneut importiert ⇒ IDs kollidieren ⇒ Kopie mit neuen IDs anlegen
        var needsNewIds = imported.Root.Descendants().Any(n => existingIds.Contains(n.Id));

        var folder = target.Root.Add(new FolderNode(folderName) { IsExpanded = true });
        foreach (var child in imported.Root.Children.ToList())
            folder.Add(needsNewIds ? CloneWithNewIds(child) : child);
        foreach (var credential in imported.Vault.Items.ToList())
        {
            if (target.Vault.Get(credential.Id) is null) target.Vault.Add(credential);
        }
        return folder;
    }

    private static TreeNode CloneWithNewIds(TreeNode node)
    {
        TreeNode copy = node switch
        {
            FolderNode f => new FolderNode(f.Name) { IsExpanded = f.IsExpanded },
            ConnectionNode c => new ConnectionNode(c.Name) { Hostname = c.Hostname },
            _ => throw new NotSupportedException(node.GetType().Name),
        };
        copy.Settings = node.Settings; // Quellbaum wird verworfen ⇒ Teilen ist unkritisch
        foreach (var (k, v) in node.Extensions) copy.Extensions[k] = v;
        if (node is FolderNode folder)
            foreach (var child in folder.Children)
                ((FolderNode)copy).Add(CloneWithNewIds(child));
        return copy;
    }

    [RelayCommand]
    private void ExportMRemoteNG()
    {
        if (SecurityPolicy.Current.DisablePasswordExport)
        {
            // M4: the machine policy allows exports only without passwords
            if (!_dialogs.Confirm("Export as mRemoteNG file",
                    "Your administrator's HostDeck policy does not allow exporting passwords.\n\nExport the connections WITHOUT any passwords?"))
                return;
            ExportMRemoteNGTo("");
            return;
        }
        // Ohne eigenes Passwort wären exportierte Passwörter mit dem öffentlich bekannten mRemoteNG-Schlüssel lesbar
        var exportPassword = _dialogs.Prompt("Export as mRemoteNG file",
            "To include stored passwords (also from the vault), enter a password that protects the exported file – " +
            "mRemoteNG will ask for it when opening.\n\nLeave empty to export WITHOUT any passwords.",
            secret: true);
        if (exportPassword is null) return;
        if (exportPassword.Length > 0)
        {
            if (TeamPasswordProblem(exportPassword) is { } problem) { _dialogs.ShowError("Export", problem); return; }
            if (_dialogs.Prompt("Export as mRemoteNG file", "Repeat the export password:", secret: true) != exportPassword)
            {
                _dialogs.ShowError("Export", "The passwords do not match.");
                return;
            }
        }
        ExportMRemoteNGTo(exportPassword);
    }

    private void ExportMRemoteNGTo(string exportPassword)
    {
        var path = _dialogs.SaveFile("Export as mRemoteNG file", "mRemoteNG connection file (*.xml)|*.xml", "Connections.xml");
        if (path is null) return;
        try
        {
            var withSecrets = exportPassword.Length > 0;
            new ConfConsExporter(new ConfConsExportOptions
            {
                IncludeSecrets = withSecrets,
                MasterPassword = withSecrets ? exportPassword : null,
                FullFileEncryption = withSecrets,
                KdfIterations = withSecrets ? 10_000 : Import.MRemoteNG.Crypto.ConfConsDefaults.DefaultKdfIterations,
            }).ExportFile(SessionTree.Tree, path);
            StatusText = withSecrets ? $"Exported with password-protected credentials: {path}" : $"Exported without passwords: {path}";
            SecurityEvents.Record(SecurityEventKind.Export, withSecrets ? "format=mRemoteNG passwords=protected" : "format=mRemoteNG passwords=none");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Export failed", ex.Message);
        }
    }

    private void RunSafe(Action action, string context)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Error(context, ex); }
    }

    public void SaveSettings()
    {
        try { _settingsStore.Save(Settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText = $"Settings not saved: {ex.Message}"; }
    }
}

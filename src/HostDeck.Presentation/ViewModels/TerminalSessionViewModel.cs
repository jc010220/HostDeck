using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HostDeck.Core.Model;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.Terminal;
using HostDeck.Protocols.Ssh;
using Renci.SshNet.Common;

namespace HostDeck.Presentation.ViewModels;

/// <summary>
/// Terminal-Session eines Tabs (SSH). Ausgabe-Events kommen aus Hintergrund-Threads und werden
/// von der View gepuffert; Zustandsänderungen werden auf den UI-Thread gebracht.
/// </summary>
public sealed partial class TerminalSessionViewModel : ObservableObject, IAsyncDisposable
{
    private readonly SessionTabViewModel _tab;
    private readonly IConnectionStore _knownHosts;
    private readonly IDialogService _dialogs;
    private readonly AppSettings _settings;
    private readonly Action<TerminalSessionViewModel, string> _routeInput;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private ITerminalBackend? _session;
    private SessionLog? _log;
    private bool _logTried;
    private CancellationTokenSource? _connectCts;
    private uint _columns = 120, _rows = 32;

    public TerminalSessionViewModel(SessionTabViewModel tab, IConnectionStore knownHosts, IDialogService dialogs,
        AppSettings settings, Action<TerminalSessionViewModel, string> routeInput)
    {
        _tab = tab;
        _knownHosts = knownHosts;
        _dialogs = dialogs;
        _settings = settings;
        _routeInput = routeInput;
    }

    public SessionTabViewModel Tab => _tab;

    private const int MaxHistoryChars = 512 * 1024;
    private readonly System.Text.StringBuilder _history = new();
    private readonly List<Action<string>> _sinks = [];
    private readonly object _outputLock = new();

    /// <summary>
    /// Terminal-Control anmelden: erhält zuerst den bisherigen Verlauf (z. B. Ausgabe vor dem Laden
    /// von WebView2), danach live. Aufruf kommt ggf. aus Hintergrund-Threads.
    /// </summary>
    public IDisposable Subscribe(Action<string> sink)
    {
        lock (_outputLock)
        {
            if (_history.Length > 0) sink(_history.ToString());
            _sinks.Add(sink);
        }
        return new Unsubscriber(() => { lock (_outputLock) _sinks.Remove(sink); });
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private void Publish(string text)
    {
        lock (_outputLock)
        {
            _log?.Write(text);
            _history.Append(text);
            if (_history.Length > MaxHistoryChars)
            {
                // an einem Zeilenumbruch kürzen, um keine Escape-Sequenz zu zerteilen
                var cut = _history.ToString().IndexOf('\n', _history.Length - MaxHistoryChars / 2);
                _history.Remove(0, cut > 0 ? cut + 1 : _history.Length - MaxHistoryChars / 2);
            }
            foreach (var sink in _sinks) sink(text);
        }
    }

    [ObservableProperty] private string? _workingDirectory;
    [ObservableProperty] private SftpBrowserViewModel? _sftp;

    public bool IsConnected => _session?.IsConnected == true;
    // Ein nachträglich umbenannter Eintrag darf das verbundene Ziel in der Vorschau nicht ändern.
    internal string ConnectedEndpoint { get; private set; } = "";

    public bool IsSsh => _tab.Protocol is ProtocolKind.Ssh2 or ProtocolKind.Ssh1;
    public bool IsSerial => _tab.Protocol == ProtocolKind.Serial;

    /// <summary>Datei des Sitzungsprotokolls (null = aus).</summary>
    public string? LogPath => _log?.Path;

    /// <summary>Sitzungsprotokoll beim ersten Verbinden des Tabs öffnen (Neuverbindungen schreiben in dieselbe Datei).</summary>
    private void OpenLogOnce()
    {
        if (_logTried || !_settings.SessionLogging) return;
        _logTried = true;
        var target = IsSerial ? $"{_tab.Connection.Hostname} {_tab.Settings.Serial.Describe()}" : $"{_tab.Protocol.DisplayName()} {_tab.Endpoint}";
        var log = SessionLog.TryOpen(SessionLog.FolderFor(_settings), _tab.Connection.Name, target, out var error);
        lock (_outputLock) _log = log;
        if (log is null) WriteStatus($"Session log could not be created: {error}");
        else WriteStatus($"Logging this session to {log.Path}");
    }

    /// <summary>Break-Signal an die serielle Konsole (z. B. Cisco ROMMON).</summary>
    public async Task SendBreakAsync()
    {
        if (_session is SerialSession serial)
        {
            WriteStatus(await serial.SendBreakAsync() ? "Break sent." : "Break could not be sent (port closed or not supported by the driver).");
        }
    }

    private async Task ConnectSerialAsync(CancellationToken ct)
    {
        var portName = _tab.Connection.Hostname.Trim();
        ConnectedEndpoint = portName;
        var s = _tab.Settings.Serial;
        var d = ConnectionSettings.Defaults.Serial;
        var line = new SerialLine(portName, s.BaudRate ?? d.BaudRate!.Value, s.DataBits ?? d.DataBits!.Value,
            (System.IO.Ports.Parity)(int)(s.Parity ?? d.Parity!.Value),
            (s.StopBits ?? d.StopBits) switch
            {
                SerialStopBits.OnePointFive => System.IO.Ports.StopBits.OnePointFive,
                SerialStopBits.Two => System.IO.Ports.StopBits.Two,
                _ => System.IO.Ports.StopBits.One,
            },
            (s.FlowControl ?? d.FlowControl) switch
            {
                SerialFlowControl.XonXoff => System.IO.Ports.Handshake.XOnXOff,
                SerialFlowControl.RtsCts => System.IO.Ports.Handshake.RequestToSend,
                _ => System.IO.Ports.Handshake.None,
            });
        SetState(SessionState.Connecting);
        WriteStatus($"Opening {portName} ({s.Describe()}{((s.FlowControl ?? d.FlowControl) is { } f && f != SerialFlowControl.None ? ", " + f : "")}) …");
        if (portName.Length == 0)
        {
            SetState(SessionState.Failed);
            WriteStatus($"No serial port set – enter it in the connection properties (e.g. {(OperatingSystem.IsWindows() ? "COM3" : "/dev/ttyUSB0")}).");
            return;
        }
        var session = new SerialSession(line) { HighlightingEnabled = _settings.TerminalHighlighting };
        Wire(session);
        try
        {
            await session.ConnectAsync(ct);
            if (ct.IsCancellationRequested) { await session.DisposeAsync(); return; }
            _session = session;
            SetState(SessionState.Connected);
            WriteStatus("Connected. Press Enter if the device shows nothing yet.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await session.DisposeAsync();
            ReportCancelled();
        }
        catch (Exception ex)
        {
            await session.DisposeAsync();
            SetState(SessionState.Failed);
            var available = SerialSession.AvailablePorts();
            var hint = available.Count == 0 ? "No serial ports found on this PC." : $"Available: {string.Join(", ", available)}.";
            WriteStatus(ex switch
            {
                // Linux: fehlende Rechte sind der häufigste Grund (Gruppe „dialout“), nicht ein belegter Port
                UnauthorizedAccessException when !OperatingSystem.IsWindows()
                    => $"No permission for {portName}. Add your user to the serial port group and log in again: sudo usermod -aG dialout $USER (Arch: uucp). Or another program is using the port.",
                UnauthorizedAccessException => $"{portName} is in use by another program (PuTTY, another tab?). Press Enter to try again.",
                FileNotFoundException or IOException when !available.Contains(portName, StringComparer.OrdinalIgnoreCase)
                    => $"{portName} not found – is the USB console cable plugged in? {hint}",
                ArgumentException => $"Invalid serial settings for {portName}: {ex.Message}",
                _ => $"Could not open {portName}: {ex.Message} {hint}",
            });
            if (ex is not (UnauthorizedAccessException or IOException or ArgumentException or InvalidOperationException))
                AppLog.Error($"Serial {portName}", ex);
        }
    }

    /// <summary>M4: host key decisions go to the local security event log (host, port, key type, fingerprint – no secrets).</summary>
    internal static HostKeyDecision RecordHostKeyDecision(HostKeyInfo info, HostKeyDecision decision)
    {
        var kind = decision == HostKeyDecision.Reject ? SecurityEventKind.HostKeyRejected
            : info.Changed ? SecurityEventKind.HostKeyChanged : SecurityEventKind.HostKeyAccepted;
        SecurityEvents.Record(kind, $"host={info.Host}:{info.Port} type={info.KeyType} fingerprint={info.Fingerprint}"
            + (info.Changed ? $" previous={info.PreviousFingerprint}" : "") + $" decision={decision}");
        return decision;
    }

    [RelayCommand]
    public async Task ConnectAsync()
    {
        if (_tab.State is SessionState.Connecting or SessionState.Connected) return;
        await DisposeSessionAsync();
        if (_tab.PrepareConnect() is { } blocked)
        {
            SetState(SessionState.Failed);
            WriteStatus(blocked);
            return;
        }
        OpenLogOnce();
        var cts = new CancellationTokenSource();
        _connectCts = cts;
        try
        {
            if (IsSsh) await ConnectSshAsync(cts.Token);
            else if (IsSerial) await ConnectSerialAsync(cts.Token);
            else await ConnectTelnetAsync(raw: _tab.Protocol == ProtocolKind.Raw, cts.Token);
        }
        finally
        {
            if (_connectCts == cts) _connectCts = null;
            cts.Dispose();
        }
    }

    /// <summary>Laufenden Verbindungsaufbau abbrechen (Esc/Strg+C im Terminal, Statusleiste, Kontextmenü).</summary>
    public void CancelConnect()
    {
        if (_tab.State != SessionState.Connecting) return;
        try { _connectCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void ReportCancelled()
    {
        SetState(SessionState.Disconnected);
        WriteStatus("Connecting cancelled. Press Enter to try again.");
    }

    private void Wire(ITerminalBackend session)
    {
        session.Output += Publish;
        session.WorkingDirectoryChanged += dir => OnUi(() =>
        {
            WorkingDirectory = dir;
            if (_settings.SftpFollowsTerminal) Sftp?.OnTerminalDirectoryChanged(dir);
        });
        session.Closed += reason => OnUi(() =>
        {
            if (_tab.State != SessionState.Connected) return;
            SetState(SessionState.Disconnected);
            WriteStatus("Connection closed" + (reason is null ? "." : $": {reason}") + " – press Enter or double-click the tab to reconnect.");
            if (reason is null) _tab.ReportEndedNormally(); // exit/logout ⇒ Tab schließen (falls eingestellt)
        });
    }

    private async Task ConnectTelnetAsync(bool raw, CancellationToken ct)
    {
        var host = _tab.Connection.Hostname;
        var port = _tab.Settings.Port ?? 23;
        ConnectedEndpoint = $"{host}:{port}";
        SetState(SessionState.Connecting);
        WriteStatus($"Connecting ({(raw ? "raw TCP" : "Telnet")}) to {host}:{port} …" + (raw ? "" : "  (unencrypted!)") + "  – Esc cancels");
        // Raw-TCP: niemals automatisch Zugangsdaten senden (unverschlüsselt, kein Login-Protokoll).
        // Telnet: gespeichertes Passwort nur nach ausdrücklicher Zustimmung je Eintrag (Klartext im Netz!).
        var username = raw ? null : NullIfEmpty(_tab.Credentials.Username);
        var password = raw ? null : NullIfEmpty(_tab.Credentials.Password);
        if (password is not null && !PlaintextConsent.Ask(_knownHosts, _dialogs, _tab.Connection.Id, host, port, "Telnet", OnUiAndWait))
            password = null;
        var session = new TelnetSession(host, port, raw, username, password)
        {
            HighlightingEnabled = _settings.TerminalHighlighting,
        };
        Wire(session);
        try
        {
            await session.ConnectAsync(_columns, _rows, ct: ct);
            if (ct.IsCancellationRequested) { await session.DisposeAsync(); return; } // Tab inzwischen geschlossen
            _session = session;
            SetState(SessionState.Connected);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await session.DisposeAsync();
            ReportCancelled();
        }
        catch (Exception ex)
        {
            if (ex is not (System.Net.Sockets.SocketException or TimeoutException or OperationCanceledException or IOException))
                AppLog.Error($"Telnet/Raw {host}:{port}", ex);
            await session.DisposeAsync();
            SetState(SessionState.Failed);
            WriteStatus($"Connection failed: {Describe(ex)}");
        }
    }

    private async Task ConnectSshAsync(CancellationToken ct)
    {
        var endpoint = BuildEndpoint();
        ConnectedEndpoint = $"{endpoint.Host}:{endpoint.Port}";
        SetState(SessionState.Connecting);
        WriteStatus($"Connecting to {endpoint.Username}@{endpoint.Host}:{endpoint.Port} …  – Esc cancels");

        // Wie PuTTY: Ohne gespeichertes Passwort (oder wenn es abgelehnt wird) nach dem Passwort fragen und erneut
        // anmelden. Viele Server erlauben nur „password“ (z. B. Ubuntu: KbdInteractiveAuthentication no) – dort käme
        // sonst nie eine Passwortabfrage, sondern sofort „Login rejected“.
        for (var attempt = 1; ; attempt++)
        {
            var session = new SshTerminalSession(endpoint, _knownHosts, new SshSessionOptions
            {
                Columns = _columns,
                Rows = _rows,
                Highlighting = _settings.TerminalHighlighting,
            });
            Wire(session);

            try
            {
                var current = endpoint;
                await session.ConnectAsync(
                    info => RecordHostKeyDecision(info, OnUiAndWait(() => _dialogs.AskHostKey(info))),
                    (prompt, echo) => OnUiAndWait(() => _dialogs.Prompt($"{current.Host}", prompt, secret: !echo)), ct);
                if (ct.IsCancellationRequested) { await session.DisposeAsync(); return; } // Tab inzwischen geschlossen
                _session = session;
                SetState(SessionState.Connected);
                Sftp = new SftpBrowserViewModel(session, _dialogs, _ui);
                _ = Sftp.ConnectAsync();
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await session.DisposeAsync();
                ReportCancelled();
                return;
            }
            catch (SshAuthenticationException) when (attempt <= 3 && string.IsNullOrEmpty(endpoint.PrivateKey))
            {
                await session.DisposeAsync();
                var question = string.IsNullOrEmpty(endpoint.Password)
                    ? $"Password for {endpoint.Username}@{endpoint.Host}:"
                    : $"Access denied. Password for {endpoint.Username}@{endpoint.Host}:";
                var password = OnUiAndWait(() => _dialogs.Prompt(endpoint.Host, question, secret: true));
                if (string.IsNullOrEmpty(password))
                {
                    SetState(SessionState.Failed);
                    WriteStatus("Connection failed: no password entered. Press Enter to try again.");
                    return;
                }
                endpoint = endpoint with { Password = password };
                WriteStatus($"Logging in as {endpoint.Username} …");
            }
            catch (Exception ex)
            {
                if (ex is not (SshException or HostKeyRejectedException or System.Net.Sockets.SocketException or TimeoutException or OperationCanceledException))
                    AppLog.Error($"SSH {endpoint.Host}:{endpoint.Port}", ex);
                else // erwartete Fehler trotzdem protokollieren (ohne Passwörter) – für die Fehlersuche
                    AppLog.Info($"SSH {endpoint.Host}:{endpoint.Port} as '{endpoint.Username}' failed: {ex.GetType().Name}: {ex.Message}" +
                                (ex.InnerException is { } inner ? $" ({inner.GetType().Name}: {inner.Message})" : ""));
                await session.DisposeAsync();
                SetState(SessionState.Failed);
                WriteStatus($"Connection failed: {Describe(ex)}");
                return;
            }
        }
    }

    private SshEndpoint BuildEndpoint()
    {
        var c = _tab.Credentials;
        var username = c.Username;
        if (string.IsNullOrEmpty(username))
            username = _dialogs.Prompt(_tab.Connection.Hostname, "Username:") ?? "";
        return new SshEndpoint(_tab.Connection.Hostname, _tab.Settings.Port ?? 22, username)
        {
            Password = string.IsNullOrEmpty(c.Password) ? null : c.Password,
            PrivateKey = c.VaultEntry?.PrivateKey,
            PrivateKeyPassphrase = c.VaultEntry?.PrivateKeyPassphrase,
        };
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static string Describe(Exception ex) => ex switch
    {
        SshAuthenticationException => "Login rejected (check username/password/key).",
        HostKeyRejectedException h => h.Message,
        System.Net.Sockets.SocketException s => $"Network error ({s.SocketErrorCode}).",
        SshOperationTimeoutException or TimeoutException => "Timed out.",
        _ => ex.Message,
    };

    /// <summary>Tastatureingabe aus dem Terminal-Control. Bei getrennter Session: Enter verbindet neu.</summary>
    public void OnUserInput(string data)
    {
        if (!IsConnected)
        {
            if (_tab.State == SessionState.Connecting && data is "\u001b" or "\u0003") CancelConnect();
            else if (data == "\r" && _tab.State is SessionState.Disconnected or SessionState.Failed) _ = ConnectAsync();
            return;
        }
        _routeInput(this, data); // Multi-Execution-Entscheidung trifft das MainViewModel
    }

    /// <summary>Direkt an diese Session senden (auch von Multi-Exec und Makros genutzt).</summary>
    public void Send(string data)
    {
        if (_session is not { } session) return;
        session.SendInput(data);
        QuotedInsertPending = PastePolicy.QuotedInsertPendingAfter(QuotedInsertPending, data);
    }

    /// <summary>
    /// Zuletzt ging ein einzelnes ^V an den Server (z. B. Strg+V ohne „Strg+V fügt ein“) – die Gegenseite nimmt das nächste
    /// Zeichen wörtlich. Einfügen berücksichtigt das (<see cref="PastePolicy.SplitAfterQuotedInsert"/>).
    /// </summary>
    public bool QuotedInsertPending { get; private set; }

    public void Resize(uint columns, uint rows)
    {
        _columns = columns;
        _rows = rows;
        _session?.Resize(columns, rows);
    }

    public bool HighlightingEnabled
    {
        get => _session?.HighlightingEnabled ?? _settings.TerminalHighlighting;
        set { if (_session is not null) _session.HighlightingEnabled = value; }
    }

    /// <summary>Statuszeile im Terminal (grau), z. B. „Verbinde …“.</summary>
    private void WriteStatus(string text) => Publish($"\r\n\u001b[90m{text}\u001b[0m\r\n");

    private void SetState(SessionState state) => OnUi(() =>
    {
        if (state == SessionState.Connected) QuotedInsertPending = false; // neue Verbindung, neue Shell
        _tab.State = state;
        OnPropertyChanged(nameof(IsConnected));
    });

    private void OnUi(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }

    private T OnUiAndWait<T>(Func<T> func)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) return func();
        T result = default!;
        _ui.Send(_ => result = func(), null);
        return result;
    }

    private async Task DisposeSessionAsync()
    {
        if (Sftp is not null) await Sftp.DisposeAsync();
        Sftp = null;
        if (_session is not null) await _session.DisposeAsync();
        _session = null;
    }

    public async ValueTask DisposeAsync()
    {
        try { _connectCts?.Cancel(); } catch (ObjectDisposedException) { } // Tab während des Aufbaus geschlossen
        await DisposeSessionAsync();
        SessionLog? log;
        lock (_outputLock) { log = _log; _log = null; }
        log?.Dispose();
    }
}

/// <summary>SFTP-Browser in der Seitenleiste (folgt optional dem Terminal-Verzeichnis).</summary>
public sealed partial class SftpBrowserViewModel : ObservableObject, IAsyncDisposable
{
    private readonly SshTerminalSession _terminal;
    private readonly IDialogService _dialogs;
    private readonly SynchronizationContext? _ui;
    private SftpSession? _sftp;
    private CancellationTokenSource? _navigation;

    internal SftpBrowserViewModel(SshTerminalSession terminal, IDialogService dialogs, SynchronizationContext? ui)
    {
        _terminal = terminal;
        _dialogs = dialogs;
        _ui = ui;
        _dateFilter = DateFilters[0];
    }

    public ObservableCollection<RemoteEntry> Entries { get; } = [];

    // ---- Filter (Name, Änderungsdatum) und Sortierung ----
    private List<RemoteEntry> _all = [];

    public sealed record DateFilterOption(string Label, Func<DateTime, DateTime, bool> Matches)
    {
        public override string ToString() => Label;
    }

    public IReadOnlyList<DateFilterOption> DateFilters { get; } =
    [
        new("Any date", (_, _) => true),
        new("Last hour", (t, now) => now - t <= TimeSpan.FromHours(1)),
        new("Today", (t, now) => t.Date == now.Date),
        new("Last 7 days", (t, now) => now - t <= TimeSpan.FromDays(7)),
        new("Last 30 days", (t, now) => now - t <= TimeSpan.FromDays(30)),
        new("Older than 30 days", (t, now) => now - t > TimeSpan.FromDays(30)),
        new("Older than 1 year", (t, now) => now - t > TimeSpan.FromDays(365)),
    ];

    public IReadOnlyList<string> SortOptions { get; } = ["Name", "Newest first", "Oldest first", "Largest first"];

    /// <summary>Name enthält (oder Muster mit * und ?, z. B. „*.log“).</summary>
    [ObservableProperty] private string _nameFilter = "";
    [ObservableProperty] private DateFilterOption? _dateFilter;
    [ObservableProperty] private string _sort = "Name";

    partial void OnNameFilterChanged(string value) => ApplyFilter();
    partial void OnDateFilterChanged(DateFilterOption? value) => ApplyFilter();
    partial void OnSortChanged(string value) => ApplyFilter();

    public bool IsFiltered => NameFilter.Trim().Length > 0 || (DateFilter is { } d && d != DateFilters[0]);

    [RelayCommand]
    private void ClearFilter()
    {
        NameFilter = "";
        DateFilter = DateFilters[0];
    }

    internal static bool NameMatches(string name, string filter)
    {
        filter = filter.Trim();
        if (filter.Length == 0) return true;
        if (filter.Contains('*') || filter.Contains('?'))
        {
            var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(filter).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return System.Text.RegularExpressions.Regex.IsMatch(name, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        return name.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Liste neu aufbauen: Ordner bleiben zum Navigieren sichtbar (nur der Namensfilter gilt für sie).</summary>
    private void ApplyFilter()
    {
        var now = DateTime.Now;
        var date = DateFilter ?? DateFilters[0];
        var visible = _all.Where(e => NameMatches(e.Name, NameFilter) && (e.IsDirectory || date.Matches(e.LastWriteTime, now)));
        visible = Sort switch
        {
            "Newest first" => visible.OrderByDescending(e => e.IsDirectory).ThenByDescending(e => e.LastWriteTime),
            "Oldest first" => visible.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.LastWriteTime),
            "Largest first" => visible.OrderByDescending(e => e.IsDirectory).ThenByDescending(e => e.Size),
            _ => visible,
        };
        var list = visible.ToList();
        Entries.Clear();
        foreach (var e in list) Entries.Add(e);
        Status = IsFiltered ? $"{list.Count} of {_all.Count} entries (filtered)" : $"{_all.Count} entries";
        OnPropertyChanged(nameof(IsFiltered));
    }

    [ObservableProperty] private string _path = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _followTerminal = true;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private double _transferPercent;
    [ObservableProperty] private bool _isTransferring;

    public async Task ConnectAsync()
    {
        try
        {
            IsBusy = true;
            _sftp = _terminal.CreateSftp();
            await _sftp.ConnectAsync();
            await NavigateAsync(_terminal.WorkingDirectory ?? _sftp.HomeDirectory ?? "/");
        }
        catch (Exception ex)
        {
            if (ex is not (SshException or System.Net.Sockets.SocketException)) AppLog.Error("SFTP connection", ex);
            Status = $"SFTP not available: {ex.Message}";
            _sftp = null;
        }
        finally { IsBusy = false; }
    }

    internal void OnTerminalDirectoryChanged(string directory)
    {
        if (FollowTerminal && _sftp is not null && directory != Path) _ = NavigateAsync(directory);
    }

    [RelayCommand]
    public async Task NavigateAsync(string? path)
    {
        if (_sftp is null || string.IsNullOrWhiteSpace(path)) return;
        _navigation?.Cancel();
        var cts = _navigation = new CancellationTokenSource();
        try
        {
            IsBusy = true;
            var entries = await _sftp.ListAsync(path, cts.Token);
            if (cts.IsCancellationRequested) return;
            Post(() =>
            {
                Path = path;
                _all = entries.ToList();
                ApplyFilter();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is SshException or InvalidOperationException)
        {
            Post(() => Status = ex is SftpPermissionDeniedException ? $"No access to {path}" : ex.Message);
        }
        finally { Post(() => IsBusy = false); }
    }

    [RelayCommand] private Task Up() => NavigateAsync(SftpSession.Parent(Path));
    [RelayCommand] private Task Refresh() => NavigateAsync(Path);

    [RelayCommand]
    private Task Open(RemoteEntry? entry) => entry is { IsDirectory: true } ? NavigateAsync(entry.FullPath) : DownloadToAsync([entry!], DownloadsFolder);

    private static string DownloadsFolder => HostDeck.Core.Platform.AppPaths.DownloadsDirectory;

    [RelayCommand]
    private Task Download(IList<object>? selection)
    {
        var entries = selection?.OfType<RemoteEntry>().ToList() ?? [];
        if (entries.Count == 0) return Task.CompletedTask;
        if (entries.All(e => e.IsDirectory)) return DownloadToAsync(entries, "");
        var folder = _dialogs.PickFolder("Target folder for the download");
        return folder is null ? Task.CompletedTask : DownloadToAsync(entries, folder);
    }

    internal async Task DownloadToAsync(IReadOnlyList<RemoteEntry?> entries, string folder)
    {
        // HD-20: Ordner werden (noch) nicht heruntergeladen – nicht still übergehen, sondern melden
        var files = entries.OfType<RemoteEntry>().Where(e => !e.IsDirectory).ToList();
        var skipped = entries.OfType<RemoteEntry>().Where(e => e.IsDirectory).Select(e => (e.Name, "folders are not downloaded")).ToList();
        if (files.Count == 0)
        {
            if (skipped.Count > 0) Report("Download", "downloaded", new TransferReport(0, 0, [], skipped, false), "");
            return;
        }
        if (_sftp is not { } sftp) return;
        var report = await TransferAsync(files.Select(f => f.Name).ToList(), (i, progress) => sftp.DownloadAsync(files[i], folder, progress), skipped);
        Report("Download", "downloaded", report, $" to {folder}");
    }

    /// <summary>Upload, z. B. per Drag &amp; Drop aus dem Explorer.</summary>
    public async Task UploadAsync(IReadOnlyList<string> localFiles)
    {
        if (_sftp is null || localFiles.Count == 0) return;
        var files = localFiles.Where(File.Exists).ToList();
        var skipped = localFiles.Where(f => !File.Exists(f))
            .Select(f => (System.IO.Path.GetFileName(f.TrimEnd('/', '\\')), Directory.Exists(f) ? "folders are not uploaded yet" : "file not found")).ToList();
        var sftp = _sftp;
        var target = Path;
        var report = await TransferAsync(files.Select(f => System.IO.Path.GetFileName(f)).ToList(), (i, progress) => sftp.UploadAsync(files[i], target, progress), skipped);
        await NavigateAsync(Path); // erst aktualisieren – die Liste setzt die Statuszeile, das Ergebnis soll stehen bleiben
        Report("Upload", "uploaded", report, $" to {target}");
    }

    /// <summary>HD-20: Ergebnis einer Sammelübertragung – Teilfehler sind kein Erfolg.</summary>
    internal sealed record TransferReport(int Requested, int Succeeded, IReadOnlyList<(string Name, string Reason)> Failed,
        IReadOnlyList<(string Name, string Reason)> Skipped, bool Cancelled)
    {
        public bool Complete => Failed.Count == 0 && Skipped.Count == 0 && !Cancelled;
    }

    /// <summary>Statuszeile – „N Datei(en) übertragen“ nur, wenn wirklich alle übertragen wurden.</summary>
    internal static string Summary(string verb, TransferReport r, string where)
    {
        var total = r.Requested + r.Skipped.Count;
        if (r.Complete) return $"{r.Succeeded} file(s) {verb}{where}";
        var parts = new List<string>();
        if (r.Failed.Count > 0) parts.Add($"{r.Failed.Count} failed");
        if (r.Skipped.Count > 0) parts.Add($"{r.Skipped.Count} skipped");
        if (r.Cancelled) parts.Add($"{r.Requested - r.Succeeded - r.Failed.Count} not started (cancelled)");
        return $"Only {r.Succeeded} of {total} {verb}{where} – {string.Join(", ", parts)}";
    }

    private void Report(string title, string verb, TransferReport report, string where)
    {
        Status = Summary(verb, report, where);
        if (report.Complete) return;
        var lines = report.Failed.Select(f => $"• {f.Name}: {f.Reason}").Concat(report.Skipped.Select(f => $"• {f.Name}: skipped – {f.Reason}")).ToList();
        _dialogs.ShowError($"{title} incomplete",
            Status + "\n\n" + string.Join("\n", lines.Take(15)) + (lines.Count > 15 ? $"\n… and {lines.Count - 15} more" : ""));
    }

    private async Task<TransferReport> TransferAsync(IReadOnlyList<string> names, Func<int, IProgress<TransferProgress>, Task> transfer,
        IReadOnlyList<(string, string)> skipped)
    {
        IsTransferring = true;
        var failed = new List<(string, string)>();
        var succeeded = 0;
        var cancelled = false;
        try
        {
            var count = names.Count;
            for (var i = 0; i < count; i++)
            {
                var index = i;
                var progress = new Progress<TransferProgress>(p =>
                {
                    TransferPercent = p.Total > 0 ? (index + (double)p.Transferred / p.Total) / count * 100 : 0;
                    Status = $"{p.Name}: {p.Transferred / 1024:N0} / {p.Total / 1024:N0} KB";
                });
                try
                {
                    await transfer(i, progress);
                    succeeded++;
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex) when (ex is SshException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    // HD-20: nicht beim ersten Fehler aufhören und nichts verschweigen – jede Datei einzeln melden
                    failed.Add((names[i], ex is SftpPermissionDeniedException ? "permission denied" : ex.Message));
                    if (ex is SshConnectionException) { cancelled = true; break; } // Verbindung weg ⇒ Rest kann nicht gelingen
                }
            }
        }
        finally
        {
            IsTransferring = false;
            TransferPercent = 0;
        }
        return new TransferReport(names.Count, succeeded, failed, skipped, cancelled);
    }

    [RelayCommand]
    private async Task NewFolder()
    {
        if (_sftp is null || _dialogs.Prompt("New folder", "Name:") is not { Length: > 0 } name) return;
        await Run(() => _sftp.CreateDirectoryAsync(SftpSession.Combine(Path, name)));
    }

    [RelayCommand]
    private async Task Rename(RemoteEntry? entry)
    {
        if (_sftp is null || entry is null || _dialogs.Prompt("Rename", "New name:", entry.Name) is not { Length: > 0 } name || name == entry.Name) return;
        await Run(() => _sftp.RenameAsync(entry.FullPath, SftpSession.Combine(SftpSession.Parent(entry.FullPath), name)));
    }

    [RelayCommand]
    private async Task Delete(IList<object>? selection)
    {
        var entries = selection?.OfType<RemoteEntry>().ToList() ?? [];
        if (_sftp is null || entries.Count == 0) return;
        var what = entries.Count == 1 ? $"“{entries[0].Name}”" : $"{entries.Count} entries";
        if (!_dialogs.Confirm("Delete", $"Delete {what} on the server? (folders only if empty)")) return;
        // HD-20: alle versuchen, Fehler gesammelt melden statt je Eintrag ein Dialog (oder gar keiner)
        var sftp = _sftp;
        var report = await TransferAsync(entries.Select(e => e.Name).ToList(), (i, _) => sftp.DeleteAsync(entries[i]), []);
        await NavigateAsync(Path);
        Report("Delete", "deleted", report, "");
    }

    private async Task Run(Func<Task> action, bool refresh = true)
    {
        try
        {
            await action();
            if (refresh) await NavigateAsync(Path);
        }
        catch (Exception ex) when (ex is SshException or InvalidOperationException)
        {
            _dialogs.ShowError("SFTP", ex.Message);
        }
    }

    private void Post(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }

    public async ValueTask DisposeAsync()
    {
        _navigation?.Cancel();
        if (_sftp is not null) await _sftp.DisposeAsync();
        _sftp = null;
    }
}

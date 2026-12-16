using System.IO;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using Velopack;
using Velopack.Sources;

namespace HostDeck.Desktop;

/// <summary>
/// Automatische Updates über Velopack. Quelle frei wählbar: Netzwerkfreigabe/Ordner (empfohlen im Unternehmen),
/// HTTPS-URL oder GitHub-Repository (bei privatem Repo mit Token aus der verschlüsselten Datenbank).
/// Updates werden im Hintergrund geladen und beim Beenden angewendet – nie mitten in einer Session.
/// </summary>
public sealed class UpdateService(MainViewModel vm, IDialogService dialogs, IConnectionStore store)
{
    /// <summary>Standardquelle: Releases des HostDeck-Repos (öffentlich; ein Token ist nur für private Repositories nötig).</summary>
    public const string DefaultSource = "https://github.com/jc010220/HostDeck";
    private const string TokenDocument = SettingsViewModel.UpdateTokenDocument;
    private IUpdateClient? _manager;
    private (string? Source, string? Token, bool Auto) _configuration;
    private CancellationTokenSource? _active;
    internal Func<IUpdateSource, IUpdateClient> CreateClient { get; init; } = source => new VelopackClient(source);
    private string? _sourceError;
    private UpdateInfo? _pending;

    public void Register()
    {
        // Einmalig die Standardquelle eintragen; leert der Benutzer sie später, bleibt sie leer.
        if (!vm.Settings.UpdateSourceDefaulted)
        {
            vm.Settings.UpdateSource ??= DefaultSource;
            vm.Settings.UpdateSourceDefaulted = true;
            vm.SaveSettings();
        }
        // HD-13: nur bei eingeschalteten automatischen Updates im Hintergrund prüfen (CheckAsync prüft das selbst noch einmal)
        vm.SettingsApplied += () =>
        {
            InvalidateIfChanged();
            if (vm.Settings.AutoUpdate) _ = CheckAsync(interactive: false);
        };

        vm.AppActions.Add(("Check for updates", "update aktualisieren version", () => _ = CheckAsync(interactive: true)));
        vm.AppActions.Add(("Set update source …", "update quelle source share freigabe github", ConfigureSource));
        vm.AppActions.Add(($"Show version ({CurrentVersion})", "version info about über", () =>
            dialogs.ShowInfo("HostDeck", $"Version {CurrentVersion}\nUpdate source: {vm.Settings.UpdateSource ?? "(none)"}\nInstalled: {(Manager?.IsInstalled == true ? "yes" : "no (portable)")}")));
    }

    public string CurrentVersion => Manager?.CurrentVersion
        ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "?";

    // Die Freigabe gilt nur für die konkrete Quelle, das Konto und den Update-Modus.
    // Auch während einer Netzwerkoperation können sich diese Einstellungen ändern.
    private void InvalidateIfChanged()
    {
        var source = vm.Settings.UpdateSource?.Trim();
        var token = IsGithub(source) ? store.ReadDocument(TokenDocument) : null;
        var configuration = (source, token, vm.Settings.AutoUpdate);
        if (_configuration == configuration) return;
        _configuration = configuration;
        _manager = null;
        _sourceError = null;
        _active?.Cancel();
        _active = null;
        ClearPending();
    }

    private void ClearPending()
    {
        _pending = null;
        vm.AppActions.RemoveAll(a => a.Run == ApplyNow);
    }

    private IUpdateClient? Manager
    {
        get
        {
            InvalidateIfChanged();
            var source = _configuration.Source;
            if (string.IsNullOrWhiteSpace(source)) return null;
            if (_manager is not null) return _manager;
            try { _manager = CreateClient(CreateSource(source)); _sourceError = null; }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or InvalidOperationException) { _manager = null; _sourceError = ex.Message; }
            return _manager;
        }
    }

    /// <summary>
    /// Hinweis passend zur Fehlerart: Netzwerk/DNS ⇒ Verbindung prüfen; nur eine Ablehnung durch GitHub (401/403/404)
    /// ohne gespeicherten Token deutet auf ein privates Repository hin – sonst kein Token-Hinweis.
    /// </summary>
    internal static string FailureHint(Exception ex, bool missingToken)
    {
        var chain = new List<Exception>();
        var pending = new Stack<Exception>([ex]);
        while (pending.Count > 0 && chain.Count < 32)
        {
            var e = pending.Pop();
            chain.Add(e);
            if (e is AggregateException agg) foreach (var inner in agg.InnerExceptions) pending.Push(inner);
            else if (e.InnerException is { } inner) pending.Push(inner);
        }
        if (chain.Any(e => e is System.Net.Sockets.SocketException or TimeoutException
                || e is System.Net.Http.HttpRequestException { StatusCode: null }))
            return " The update server could not be reached – check the network connection, VPN, proxy or DNS and try again later.";
        if (missingToken && chain.OfType<System.Net.Http.HttpRequestException>().Any(e =>
                e.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound))
            return " If the GitHub repository is private, an access token is needed (Settings → Updates).";
        return "";
    }

    private static bool IsGithub(string? source) =>
        source?.Trim().StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) == true;

    private IUpdateSource CreateSource(string source)
    {
        source = source.Trim();
        if (source.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            return new GithubSource(source.TrimEnd('/'), _configuration.Token, prerelease: false);
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp)
            // Unverschlüsseltes HTTP: jeder im Netzwerkpfad könnte ein manipuliertes Update unterschieben
            throw new NotSupportedException("HTTP update sources are not allowed (anyone on the network path could inject a manipulated update). Use HTTPS, GitHub or a network share.");
        if (uri is { Scheme: "https" })
            return new SimpleWebSource(source);
        return new SimpleFileSource(new DirectoryInfo(source)); // lokaler Ordner oder \\server\freigabe
    }

    /// <summary>Beim Start (verzögert, höchstens einmal täglich) still prüfen und im Hintergrund laden.</summary>
    public async Task CheckOnStartupAsync()
    {
        if (!vm.Settings.AutoUpdate || Manager is not { IsInstalled: true }) return;
        if (vm.Settings.LastUpdateCheckUtc is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(20)) return;
        await Task.Delay(TimeSpan.FromSeconds(15));
        await CheckAsync(interactive: false);
    }

    /// <summary>Was eine Prüfung darf (HD-13): „Automatische Updates aus“ heißt keine Hintergrundprüfung und kein Download ohne Rückfrage.</summary>
    public enum CheckMode { None, CheckAndAskBeforeDownload, CheckAndDownload }

    public static CheckMode Decide(bool autoUpdate, bool interactive) =>
        autoUpdate ? CheckMode.CheckAndDownload : interactive ? CheckMode.CheckAndAskBeforeDownload : CheckMode.None;

    /// <summary>Wurde je eine Update-Quelle angesprochen (für Tests: „aus“ heißt aus)?</summary>
    internal bool SourceTouched { get; private set; }

    public async Task CheckAsync(bool interactive)
    {
        InvalidateIfChanged();
        var mode = Decide(vm.Settings.AutoUpdate, interactive);
        if (mode == CheckMode.None) return;
        SourceTouched = true;
        var manager = Manager;
        if (manager is null)
        {
            if (interactive) dialogs.ShowInfo("Updates", _sourceError is { } error ? $"The update source cannot be used: {error}" : "No update source is set (Ctrl+K → “Set update source”).");
            return;
        }
        if (!manager.IsInstalled)
        {
            if (interactive) dialogs.ShowInfo("Updates", OperatingSystem.IsWindows()
                ? "This copy of HostDeck was not installed via the installer (portable) – automatic updates are only available for installed versions."
                : "Automatic updates are only available for the AppImage. HostDeck installed from the .deb package is updated with the package (apt).");
            return;
        }
        if (_active is not null) return;
        using var operation = new CancellationTokenSource();
        _active = operation;
        bool StillCurrent()
        {
            InvalidateIfChanged();
            return !operation.IsCancellationRequested && _active == operation && _manager == manager;
        }
        try
        {
            var info = await manager.CheckForUpdatesAsync();
            if (!StillCurrent()) return;
            vm.Settings.LastUpdateCheckUtc = DateTime.UtcNow;
            vm.SaveSettings();
            if (info is null)
            {
                if (interactive) dialogs.ShowInfo("Updates", $"HostDeck {CurrentVersion} is up to date.");
                return;
            }
            if (mode == CheckMode.CheckAndAskBeforeDownload && !dialogs.Confirm("Update available",
                    $"HostDeck {info.TargetFullRelease.Version} is available (installed: {CurrentVersion}).\n\n" +
                    $"Download it now from {vm.Settings.UpdateSource}? Automatic updates are switched off – nothing is downloaded without your consent."))
            {
                vm.StatusText = $"Update {info.TargetFullRelease.Version} available – not downloaded.";
                return;
            }
            if (!StillCurrent()) return;
            ClearPending();
            vm.StatusText = $"Downloading update {info.TargetFullRelease.Version} …";
            await manager.DownloadUpdatesAsync(info, p =>
            {
                if (!operation.IsCancellationRequested)
                    vm.StatusText = $"Downloading update {info.TargetFullRelease.Version} … {p} %";
            }, operation.Token);
            if (!StillCurrent()) return;
            _pending = info;
            var onExit = vm.Settings.AutoUpdate;
            vm.StatusText = $"Update {info.TargetFullRelease.Version} ready" +
                (onExit ? " – installed on exit." : " – choose Update now to install.");
            vm.AppActions.Insert(0, ($"Update now to {info.TargetFullRelease.Version} (restart)", "update neustart restart", ApplyNow));
            if (interactive && dialogs.Confirm("Update ready",
                    $"HostDeck {info.TargetFullRelease.Version} has been downloaded.\n\nRestart now to install it? Open connections will be closed.\n\n" +
                    (onExit ? "If you decline, it will be installed on exit." : "If you decline, it will not be installed on exit.")) && StillCurrent())
                RestartWithPending(info);
        }
        catch (Exception ex) // Hintergrundprüfung darf nie die App stören (Velopack wirft teils eigene Typen)
        {
            if (operation.IsCancellationRequested || _active != operation) return;
            var missingToken = IsGithub(vm.Settings.UpdateSource) && string.IsNullOrEmpty(store.ReadDocument(TokenDocument));
            var hint = FailureHint(ex, missingToken);
            if (interactive) dialogs.ShowError("Updates", $"Update check failed: {ex.Message}{hint}");
            else vm.StatusText = "Update check failed." + hint;
        }
        finally
        {
            if (_active == operation) _active = null;
        }
    }

    private void ApplyNow()
    {
        InvalidateIfChanged();
        if (_pending is not { } info) return;
        if (dialogs.Confirm("Update now", "HostDeck will close, update and restart. Open connections will be disconnected (the workspace is restored).\n\nContinue?"))
            RestartWithPending(info);
    }

    private void RestartWithPending(UpdateInfo info)
    {
        InvalidateIfChanged();
        if (_pending != info || _manager is not { } manager || vm.IsLocked) return;
        ClearPending();
        vm.Shutdown();
        manager.ApplyUpdatesAndRestart(info);
    }

    public void ApplyOnExit()
    {
        try
        {
            _active?.Cancel();
            InvalidateIfChanged();
            if (vm.Settings.AutoUpdate && _pending is { } info && _manager is { } manager)
                manager.ApplyOnExit(info);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Data.Common.DbException)
        {
            AppLog.Error("Apply update on exit", ex);
        }
        finally { ClearPending(); }
    }

    private void ConfigureSource()
    {
        var value = dialogs.Prompt("Update source",
            "Network share (e.g. \\\\server\\software\\HostDeck), HTTPS URL or GitHub repo URL. Empty = no updates.",
            vm.Settings.UpdateSource ?? "");
        if (value is null) return;
        vm.Settings.UpdateSource = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        vm.Settings.LastUpdateCheckUtc = null;
        vm.SaveSettings();
        InvalidateIfChanged();

        if (vm.Settings.UpdateSource?.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) == true &&
            dialogs.Prompt("GitHub token", "Only for private repositories: personal access token (read-only access to releases). Leave empty for public repos.", "", secret: true) is { Length: > 0 } token)
            store.WriteDocument(TokenDocument, token);

        _ = CheckAsync(interactive: true);
    }
}

internal interface IUpdateClient
{
    bool IsInstalled { get; }
    string? CurrentVersion { get; }
    Task<UpdateInfo?> CheckForUpdatesAsync();
    Task DownloadUpdatesAsync(UpdateInfo info, Action<int> progress, CancellationToken token);
    void ApplyUpdatesAndRestart(UpdateInfo info);
    void ApplyOnExit(UpdateInfo info);
}

internal sealed class VelopackClient(IUpdateSource source) : IUpdateClient
{
    private readonly UpdateManager _manager = new(source);
    public bool IsInstalled => _manager.IsInstalled;
    public string? CurrentVersion => _manager.CurrentVersion?.ToString();
    public Task<UpdateInfo?> CheckForUpdatesAsync() => _manager.CheckForUpdatesAsync();
    public Task DownloadUpdatesAsync(UpdateInfo info, Action<int> progress, CancellationToken token) =>
        _manager.DownloadUpdatesAsync(info, progress, token);
    public void ApplyUpdatesAndRestart(UpdateInfo info) => _manager.ApplyUpdatesAndRestart(info);
    public void ApplyOnExit(UpdateInfo info) => _manager.WaitExitThenApplyUpdates(info, silent: true, restart: false);
}

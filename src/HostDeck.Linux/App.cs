using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using HostDeck.Desktop;
using HostDeck.Linux.Services;
using HostDeck.Linux.Views;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using HostDeck.Storage;

namespace HostDeck.Linux;

public sealed class App : Application
{
    private StoreAdapter? _store;
    private BackupService? _backups;
    private LockService? _lock;
    private UpdateService? _updates;
    private MainViewModel? _viewModel;

    /// <summary>Hauptfenster (für Tastenkürzel aus abgelösten Fenstern).</summary>
    public static MainWindow? MainWindowInstance { get; private set; }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Name = "HostDeck";
    }

    private static bool _showingError;

    /// <summary>Wie unter Windows: UI-Fehler protokollieren und weiterlaufen – offene Sitzungen nicht verlieren.</summary>
    private static void OnUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("UI", e.Exception);
        e.Handled = true;
        if (_showingError) return;
        _showingError = true;
        // Dialog nicht innerhalb des fehlerhaften Aufrufs öffnen – sonst Folgefehler
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                new MessageDialog("Unexpected error", $"{e.Exception.Message}\n\nHostDeck keeps running. Details in the error log:\n{Log.Directory}", isError: true)
                    .ShowModal(MainWindowInstance);
            }
            catch (Exception ex) { Log.Error("Error dialog", ex); }
            finally { _showingError = false; }
        }, DispatcherPriority.ApplicationIdle);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown; // Dialoge vor dem Hauptfenster dürfen die App nicht beenden
            desktop.Exit += (_, _) => OnExit();
            Dispatcher.UIThread.Post(() => Start(desktop));
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            var settingsStore = new JsonSettingsStore(JsonSettingsStore.DefaultPath);
            var theme = new ThemeService();
            theme.Apply(settingsStore.Load().Theme); // Entsperr-Dialog bereits im richtigen Theme
            if (Program.PolicyWarning is { } policyWarning)
                new MessageDialog("HostDeck policy", policyWarning, isError: true).ShowModal(null);

            try
            {
                if (RestoreTransaction.RecoverInterrupted(EncryptedConnectionStore.DefaultPath) is { } recovered) Log.Info("Restore: " + recovered);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Log.Error("Recover interrupted restore", ex);
                var message = $"HostDeck could not recover an interrupted restore. The database was not opened.\n\n{ex.Message}\n\n" +
                              "Keep the restore journal and rollback folder for inspection before restarting.";
                new MessageDialog("Restore recovery", message, isError: true).ShowModal(null);
                desktop.Shutdown(1);
                return;
            }
            var store = UnlockOrCreate(EncryptedConnectionStore.DefaultPath);
            Log.Info(store is null ? "Unlock cancelled" : $"Database opened: {store.DatabasePath} ({new FileInfo(store.DatabasePath).Length / 1024} KB)");
            if (store is null)
            {
                desktop.Shutdown();
                return;
            }
            _store = new StoreAdapter(store, deviceProtector: null); // „Auf diesem PC merken“ (Secret Service) folgt in M7

            MainViewModel? lockOwner = null;
            var dialogs = new HostDeck.Presentation.Services.LockAwareDialogService(new LinuxDialogService(), () => lockOwner?.IsLocked == true);
            var viewModel = _viewModel = lockOwner = new MainViewModel(dialogs, settingsStore, theme, _store);
            viewModel.Unlocked += dialogs.FlushDeferred;
            // Updates über Velopack – nur für das AppImage (das .deb-Paket aktualisiert apt)
            _updates = new UpdateService(viewModel, dialogs, _store);
            _updates.Register();
            viewModel.AppVersion = _updates.CurrentVersion;
            viewModel.CheckForUpdatesAction = () => _ = _updates.CheckAsync(interactive: true);
            viewModel.RestoreBackupAction = file => new BackupRestore(viewModel, _store!, _backups, () => { _store = null; }).Run(file);
            viewModel.SecurityEventLog = SecurityStartup.EventLog;
            _lock = new LockService(viewModel, pw => SecurityStartup.RecordUnlock(_store?.VerifyMasterPassword(pw) == true, "lock-screen"));
            viewModel.LockAction = () => _lock.Lock();

            var window = MainWindowInstance = new MainWindow(viewModel);
            desktop.MainWindow = window;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Closing += (_, _) => viewModel.Shutdown();
            window.Show();
            _ = StartAsync(viewModel, store, desktop.Args ?? []);
        }
        catch (Exception ex)
        {
            Log.Error("Start", ex);
            new MessageDialog("HostDeck", $"HostDeck could not start: {ex.Message}\n\nDetails in the log:\n{Log.Directory}", isError: true).ShowModal(null);
            desktop.Shutdown(1);
        }
    }

    /// <summary>Laden, Arbeitsbereich wiederherstellen, ggf. importieren – ohne den UI-Thread zu blockieren.</summary>
    private async Task StartAsync(MainViewModel viewModel, EncryptedConnectionStore store, string[] args)
    {
        try
        {
            _backups = new BackupService(viewModel, _store!, Path.Combine(Path.GetDirectoryName(store.DatabasePath)!, "backups"));
            viewModel.BackupService = _backups;
            await Task.Run(_backups.Start);
            await Task.Run(() =>
            {
                try { if (_store!.CompactIfFragmented()) Log.Info($"Database compacted: {new FileInfo(store.DatabasePath).Length / 1024} KB"); }
                catch (Exception ex) { Log.Error("Compact database", ex); }
            });
            await viewModel.InitializeAsync(mRemoteNgDefaultFile: null); // mRemoteNG gibt es unter Linux nicht
            Log.Info("Startup complete");
            _ = _updates!.CheckOnStartupAsync();
            // Datei per Kommandozeile / „Öffnen mit“ (z. B. hostdeck confCons.xml)
            if (args is [var path, ..] && File.Exists(path)) await viewModel.TryImportAsync(path);
        }
        catch (Exception ex)
        {
            Log.Error("Start", ex);
        }
    }

    /// <summary>Passwortdialog (mit Wiederholung) bzw. Ersteinrichtung.</summary>
    private static EncryptedConnectionStore? UnlockOrCreate(string path)
    {
        if (!EncryptedConnectionStore.Exists(path)) return CreateNew(path);
        string? error = null;
        while (true)
        {
            var dialog = new MasterKeyDialog(MasterKeyDialogMode.Unlock, error);
            if (dialog.ShowModal(null) != true)
            {
                if (!dialog.ResetRequested) return null;
                MoveAside(path);
                return CreateNew(path);
            }
            try
            {
                var store = EncryptedConnectionStore.Open(path, dialog.Password);
                SecurityStartup.RecordUnlock(true, "startup method=password");
                return store;
            }
            catch (WrongMasterPasswordException)
            {
                SecurityStartup.RecordUnlock(false, "startup");
                error = "Wrong master password.";
            }
            catch (InvalidDataException ex)
            {
                new MessageDialog("Database cannot be opened", ex.Message, isError: true).ShowModal(null);
                return null;
            }
        }
    }

    private static EncryptedConnectionStore? CreateNew(string path)
    {
        var dialog = new MasterKeyDialog(MasterKeyDialogMode.Create);
        return dialog.ShowModal(null) == true ? EncryptedConnectionStore.Create(path, dialog.Password) : null;
    }

    /// <summary>„Passwort vergessen“: alte Dateien nicht löschen, sondern mit Zeitstempel sichern.</summary>
    private static void MoveAside(string path)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        foreach (var file in new[] { path, path + ".key", path + "-wal", path + "-shm" })
            if (File.Exists(file)) File.Move(file, $"{file}.{stamp}.bak");
    }

    private void OnExit()
    {
        _updates?.ApplyOnExit();
        _backups?.Dispose();
        _lock?.Dispose();
        _store?.Dispose();
    }
}

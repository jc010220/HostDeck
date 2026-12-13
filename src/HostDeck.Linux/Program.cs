using Avalonia;
using HostDeck.Core.Platform;
using HostDeck.Desktop;

namespace HostDeck.Linux;

internal static class Program
{
    /// <summary>M4: policy file exists but is unusable – shown once the UI is up.</summary>
    internal static string? PolicyWarning;

    private static FileStream? _instanceLock;

    [STAThread]
    public static int Main(string[] args)
    {
        // Velopack (AppImage): Update-Hooks laufen vor allem anderen und beenden den Prozess in diesen Fällen selbst
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled exception", (Exception)e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Background task", e.Exception); e.SetObserved(); };
        HostDeck.Presentation.Services.AppLog.Sink = Log.Error;
        HostDeck.Presentation.Services.AppLog.InfoSink = Log.Info;
        PolicyWarning = SecurityStartup.Initialize();

        // Eigene Ordner nur für den Benutzer lesbar (auch bereits bestehende)
        foreach (var dir in new[] { AppPaths.ConfigDirectory, AppPaths.DataDirectory, AppPaths.StateDirectory })
            AppPaths.EnsurePrivateDirectory(dir, tightenExisting: true);
        Log.Info($"Startup (Linux), version {typeof(Program).Assembly.GetName().Version}");
        Log.Cleanup();

        // Zwei Instanzen würden sich gegenseitig die Datenbank überschreiben
        // Neustart nach „Sicherung wiederherstellen“: die alte Instanz beendet sich gerade
        var waitUntil = Environment.GetEnvironmentVariable("HOSTDECK_WAIT_FOR_INSTANCE") == "1" ? DateTime.UtcNow.AddSeconds(15) : DateTime.UtcNow;
        Environment.SetEnvironmentVariable("HOSTDECK_WAIT_FOR_INSTANCE", null);
        bool acquired;
        while (!(acquired = TryAcquireSingleInstance()) && DateTime.UtcNow < waitUntil) Thread.Sleep(250);
        if (!acquired)
        {
            Console.Error.WriteLine("HostDeck is already running.");
            return 1;
        }

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            _instanceLock?.Dispose();
        }
    }

    /// <summary>Exklusive Sperre (flock) auf eine Datei im Laufzeitordner – wird beim Beenden/Absturz automatisch frei.</summary>
    internal static bool TryAcquireSingleInstance()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var folder = !string.IsNullOrEmpty(runtime) && Directory.Exists(runtime) ? runtime : AppPaths.StateDirectory;
        try
        {
            _instanceLock = new FileStream(Path.Combine(folder, "hostdeck.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // Avalonia: unter Linux X11 (auf Wayland-Sitzungen über XWayland) – nötig für eingebettete FreeRDP-Fenster.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new X11PlatformOptions { WmClass = "hostdeck" })
        .LogToTrace();
}

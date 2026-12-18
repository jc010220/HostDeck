using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using HostDeck.Desktop;
using HostDeck.Linux.Services;
using HostDeck.Linux.Views;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Rdp;

namespace HostDeck.Linux.Controls;

/// <summary>X11-Fenster, in das xfreerdp3 über /parent-window zeichnet.</summary>
public sealed class X11Host : NativeControlHost
{
    public IntPtr Window { get; private set; }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        Window = X11.CreateChild(parent.Handle, (int)(Bounds.Width * scale), (int)(Bounds.Height * scale));
        return new PlatformHandle(Window, "XID");
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        X11.Destroy(control.Handle);
        Window = IntPtr.Zero;
    }
}

/// <summary>
/// RDP-Tab unter Linux: FreeRDP 3 (xfreerdp3) als Kindprozess, eingebettet in ein X11-Fenster des Tabs. Die Auflösung
/// folgt dem Tab (/dynamic-resolution + Größenänderung des FreeRDP-Fensters). Zugangsdaten nie auf der Kommandozeile.
/// </summary>
public sealed class RdpView : Panel, IDisposable
{
    private static readonly List<RdpView> Active = [];

    /// <summary>
    /// Klick in die HostDeck-Oberfläche: liegt die Tastatur noch in einer RDP-Sitzung, bekommt das HostDeck-Fenster sie
    /// zurück (sonst gingen Tastenkürzel weiter an den entfernten Rechner).
    /// </summary>
    public static bool ReleaseKeyboard(TopLevel window)
    {
        if (!Active.Any(v => v._host.Window != IntPtr.Zero && X11.FocusIsInside(v._host.Window))) return false;
        if (window.TryGetPlatformHandle() is { } handle) X11.Focus(handle.Handle);
        return true;
    }

    private readonly RdpSessionViewModel _vm;
    private readonly X11Host _host = new();
    private readonly Border _overlay;
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _connect = new() { Content = "Connect", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
    private FreeRdpProcess? _process;
    private DispatcherTimer? _resizeTimer;
    private bool _autoConnected;
    private bool _disposed;

    public RdpView(RdpSessionViewModel vm)
    {
        _vm = vm;
        Background = Brushes.Black;
        _connect.Classes.Add("accent");
        _connect.Click += (_, _) =>
        {
            if (_vm.Tab.State == SessionState.Connecting) _vm.CancelConnect();
            else Connect();
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_message);
        stack.Children.Add(_connect);
        _overlay = new Border { Child = stack, Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)) };
        _message.Foreground = Brushes.White;
        Children.Add(_host);
        Children.Add(_overlay);
        Active.Add(this);

        vm.ConnectRequested += OnConnectRequested;
        vm.DisconnectRequested += OnDisconnectRequested;
        vm.CancelRequested += OnDisconnectRequested;
        vm.PropertyChanged += OnVmChanged;
        vm.Tab.PropertyChanged += OnVmChanged;
        vm.Tab.Closed += OnTabClosed;
        vm.Tab.FocusRequested += OnFocusRequested;
        UpdateOverlay();

        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_autoConnected || _disposed) return;
            _autoConnected = true;
            Connect();
        }, DispatcherPriority.Background);
    }

    private void OnConnectRequested(object? sender, EventArgs e) => Connect();
    private void OnDisconnectRequested(object? sender, EventArgs e) => _process?.Stop();
    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdateOverlay();
    private bool _tabClosed;
    private void OnTabClosed(object? sender, EventArgs e) { _tabClosed = true; Dispose(); }
    private void OnFocusRequested(object? sender, EventArgs e) => Dispatcher.UIThread.Post(FocusSession, DispatcherPriority.Input);

    private void UpdateOverlay()
    {
        var running = _process is { HasExited: false };
        // Overlay nur ohne laufende Sitzung – über einem nativen Fenster könnte Avalonia ohnehin nicht zeichnen
        _overlay.IsVisible = !running || _vm.Tab.State != SessionState.Connected;
        _host.IsVisible = running;
        _message.Text = _vm.Message ?? (running ? $"Connecting to {_vm.Tab.Connection.Hostname} …" : "Not connected.");
        _connect.Content = _vm.Tab.State == SessionState.Connecting ? "Cancel" : "Connect";
        _connect.IsVisible = !running || _vm.Tab.State == SessionState.Connecting;
    }

    private void Connect()
    {
        if (_disposed || _process is { HasExited: false }) return;
        if (FreeRdpProcess.FindExecutable() is not { } exe)
        {
            _vm.ReportError("RDP needs FreeRDP 3. Install it with:  sudo apt install freerdp3-x11");
            UpdateOverlay();
            return;
        }
        if (!X11.Available)
        {
            _vm.ReportError("RDP needs an X11 display (on Wayland: XWayland).");
            UpdateOverlay();
            return;
        }

        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        RdpPlan plan;
        try { plan = _vm.CreatePlan((int)Math.Round(scale * 100)); }
        catch (RdpPlanException ex) { _vm.ReportError(ex.Message); UpdateOverlay(); return; }

        // Kein gespeichertes Passwort ⇒ wie unter Windows vorher fragen (FreeRDP selbst kann ohne Terminal nicht fragen)
        if (plan.Password is null && plan.Properties.Any(p => p.Name == "EnableCredSspSupport" && p.Value is true))
        {
            if (HostDeck.Presentation.Services.AppLockState.IsLocked) { _vm.ReportError("Connecting cancelled (HostDeck is locked)."); UpdateOverlay(); return; }
            var who = string.IsNullOrEmpty(plan.Domain) ? plan.UserName : $@"{plan.Domain}\{plan.UserName}";
            var password = new LinuxDialogService().Prompt(plan.Server, $"Password for {(who.Length > 0 ? who : "the remote computer")}:", secret: true);
            if (password is null) { _vm.ReportError("Connecting cancelled (no password entered)."); UpdateOverlay(); return; }
            plan = Rebuild(plan, password);
        }

        // Auch eine Team-Datei kann „Alle Laufwerke“ enthalten. Den persönlichen Ordner
        // nur für diese Sitzung und nach einer lokalen, ausdrücklichen Auswahl freigeben.
        string? home = null;
        if (FreeRdpArguments.RequestsHomeDirectory(plan))
        {
            if (HostDeck.Presentation.Services.AppLockState.IsLocked) return;
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var choice = new LinuxDialogService().Choose("Share home directory?",
                $"The RDP settings request drive redirection to {plan.Server}:{plan.Port}. " +
                $"Sharing {folder} gives the remote computer access to your personal files, including hidden folders.",
                ["Connect without sharing files", "Share my entire home directory for this session"]);
            if (choice is null) { _vm.ReportError("Connection cancelled."); UpdateOverlay(); return; }
            if (choice == 1) home = folder;
        }
        _host.IsVisible = true; // Fenster anlegen lassen
        Dispatcher.UIThread.Post(() => StartProcess(exe, plan, scale, home), DispatcherPriority.Background);
    }

    private static RdpPlan Rebuild(RdpPlan plan, string password) => new()
    {
        Server = plan.Server, Port = plan.Port, UserName = plan.UserName, Domain = plan.Domain, Password = password,
        ResolutionMode = plan.ResolutionMode, FixedWidth = plan.FixedWidth, FixedHeight = plan.FixedHeight,
        DynamicResolution = plan.DynamicResolution, DesktopScaleFactor = plan.DesktopScaleFactor, DeviceScaleFactor = plan.DeviceScaleFactor,
        Properties = plan.Properties, NonScriptable = plan.NonScriptable, RedirectDriveLetters = plan.RedirectDriveLetters,
        DriveMode = plan.DriveMode,
    };

    private void StartProcess(string exe, RdpPlan plan, double scale, string? home)
    {
        if (_disposed) return;
        if (HostDeck.Presentation.Services.AppLockState.IsLocked)
        {
            _vm.ReportError("Connecting cancelled (HostDeck is locked).");
            UpdateOverlay();
            return;
        }
        if (_host.Window == IntPtr.Zero)
        {
            _vm.ReportError("The session window could not be created.");
            UpdateOverlay();
            return;
        }
        var args = FreeRdpArguments.Build(plan, new FreeRdpOptions
        {
            ParentWindow = (ulong)_host.Window,
            Width = (int)(Math.Max(200, Bounds.Width) * scale),
            Height = (int)(Math.Max(200, Bounds.Height) * scale),
            HomeDirectory = home,
            Title = $"{_vm.Tab.Title} – HostDeck",
        });
        Log.Info($"RDP: {exe} {FreeRdpArguments.Redact(args)}");
        if (FreeRdpArguments.DriveNotice(plan) is { } notice) Log.Info($"RDP: {notice}");
        try
        {
            var process = _process = FreeRdpProcess.Start(exe, args);
            // Die Zertifikatsfrage gehört zum gestarteten Prozess, auch wenn sich der Baumeintrag ändert.
            var server = plan.Server;
            process.CertificatePrompt += prompt => Dispatcher.UIThread.Post(() => AskCertificate(process, server, prompt));
            process.Exited += code => Dispatcher.UIThread.Post(() => OnExited(process, code));
            _vm.ReportConnecting();
            WatchForWindow(process);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error("Start FreeRDP", ex);
            _vm.ReportError($"FreeRDP could not be started: {ex.Message}");
        }
        UpdateOverlay();
    }

    /// <summary>Sobald FreeRDP sein Fenster angelegt hat, gilt die Sitzung als verbunden (Overlay weg, Größe anpassen).</summary>
    private void WatchForWindow(FreeRdpProcess process)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            if (_disposed || process != _process || process.HasExited) { timer.Stop(); return; }
            if (!X11.HasChildren(_host.Window)) return;
            timer.Stop();
            _vm.ReportConnected();
            ResizeSession();
            FocusSession();
            UpdateOverlay();
        };
        timer.Start();
    }

    private void AskCertificate(FreeRdpProcess process, string server, FreeRdpCertificatePrompt prompt)
    {
        if (process != _process || process.HasExited) return;
        if (HostDeck.Presentation.Services.AppLockState.IsLocked)
        {
            process.AnswerCertificate('N'); // HD-07: keine Rückfrage über dem Sperrbildschirm ⇒ ablehnen
            Log.Info("RDP: certificate prompt rejected while HostDeck is locked");
            return;
        }
        var dialog = new RdpCertificateDialog(server, prompt);
        dialog.ShowModal(TopLevel.GetTopLevel(this) as Window);
        process.AnswerCertificate(dialog.Answer);
    }

    private void OnExited(FreeRdpProcess process, int code)
    {
        if (process != _process) return;
        _process = null;
        process.Dispose();
        if (_disposed) return;
        // Auf die Begriffe des RDP-ViewModels abbilden: 1 = getrennt, 2 = abgemeldet (Tab darf schließen)
        if (FreeRdpExit.IsNormal(code)) _vm.ReportDisconnected(FreeRdpExit.IsLogoff(code) ? 2 : 1, null);
        else _vm.ReportDisconnected(0x10000 + code, FreeRdpExit.Describe(code));
        UpdateOverlay();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // Gebündelt nachführen (Ziehen am Trenner erzeugt viele Größenänderungen)
        _resizeTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => { _resizeTimer!.Stop(); ResizeSession(); });
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    private void ResizeSession()
    {
        if (_process is null || _host.Window == IntPtr.Zero) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        X11.ResizeChildren(_host.Window, (int)(_host.Bounds.Width * scale), (int)(_host.Bounds.Height * scale));
    }

    /// <summary>Tastatur an die Sitzung geben (Klick in den Tab, Tab-Wechsel).</summary>
    public void FocusSession()
    {
        if (_disposed || !IsEffectivelyVisible || _process is null) return;
        _vm.Tab.FocusPending = false;
        X11.FocusFirstChild(_host.Window);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Active.Remove(this);
        _resizeTimer?.Stop();
        _vm.ConnectRequested -= OnConnectRequested;
        _vm.DisconnectRequested -= OnDisconnectRequested;
        _vm.CancelRequested -= OnDisconnectRequested;
        _vm.PropertyChanged -= OnVmChanged;
        _vm.Tab.PropertyChanged -= OnVmChanged;
        _vm.Tab.Closed -= OnTabClosed;
        _vm.Tab.FocusRequested -= OnFocusRequested;
        var process = _process;
        _process = null;
        if (process is not null)
        {
            process.Dispose();
            if (!_tabClosed) _vm.ReportMoved(); // Tab verschoben ⇒ neue Ansicht verbindet neu
        }
    }
}


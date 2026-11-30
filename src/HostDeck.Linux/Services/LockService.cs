using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HostDeck.Linux.Views;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Services;

/// <summary>
/// Sperre wie bei KeePass: nach einstellbarer Inaktivität (Standard: aus) oder manuell. Alle HostDeck-Fenster werden
/// ausgeblendet, bis das Master-Passwort eingegeben wird; laufende Sessions bleiben verbunden.
/// Inaktivität = keine Tastatur-/Mauseingabe in HostDeck (unter Wayland gibt es keine zuverlässige systemweite
/// Leerlaufzeit für XWayland-Programme – „gesperrt mit der Desktop-Sitzung“ folgt später über logind).
/// </summary>
public sealed class LockService : IDisposable
{
    private readonly MainViewModel _vm;
    private readonly Func<string, bool> _verify;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    private DateTime _lastInput = DateTime.UtcNow;
    private bool _locked;

    public LockService(MainViewModel vm, Func<string, bool> verify)
    {
        _vm = vm;
        _verify = verify;
        _timer.Tick += (_, _) => CheckIdle();
        _timer.Start();
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>((_, _) => _lastInput = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerMovedEvent.AddClassHandler<TopLevel>((_, _) => _lastInput = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((_, _) => _lastInput = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    public bool IsLocked => _locked;

    private void CheckIdle()
    {
        var minutes = _vm.Settings.AutoLockMinutes;
        if (minutes <= 0 || _locked) return;
        if (DateTime.UtcNow - _lastInput >= TimeSpan.FromMinutes(minutes))
            Lock($"Locked after {minutes} minute(s) without activity. Enter your master password to continue – open sessions keep running.");
    }

    public void Lock(string? reason = null)
    {
        if (_locked || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        _locked = true;
        _vm.IsLocked = true;
        try
        {
            var hidden = desktop.Windows.Where(w => w.IsVisible).ToList();
            foreach (var w in hidden) w.Hide();
            var dialog = new LockWindow(_verify, reason ?? "Enter your master password to continue. Open sessions keep running.");
            if (dialog.ShowModal(null) == true)
            {
                foreach (var w in hidden) w.Show();
                desktop.MainWindow?.Activate();
            }
            else
            {
                desktop.MainWindow?.Close(); // „Exit“ im Sperrbildschirm
            }
        }
        finally
        {
            _locked = false;
            _vm.IsLocked = false;
            _lastInput = DateTime.UtcNow;
        }
    }

    public void Dispose() => _timer.Stop();
}

/// <summary>Sperrbildschirm: Master-Passwort oder HostDeck beenden.</summary>
public sealed class LockWindow : DialogWindow
{
    private readonly Func<string, bool> _verify;
    private readonly TextBox _box = new() { PasswordChar = '•' };
    private int _failures;

    public LockWindow(Func<string, bool> verify, string reason) : base("HostDeck is locked", 440)
    {
        _verify = verify;
        Body.Children.Add(Heading("HostDeck is locked"));
        Body.Children.Add(Text(reason, 0.8));
        Body.Children.Add(Label("Master password"));
        Body.Children.Add(_box);
        AddButton("Unlock", TryUnlock, isDefault: true, accent: true);
        AddButton("Exit HostDeck", () => Close(false));
        Opened += (_, _) => _box.Focus();
    }

    private void TryUnlock()
    {
        var password = _box.Text ?? "";
        if (password.Length == 0) return;
        if (_verify(password)) { Close(true); return; }
        _box.Text = "";
        ShowError($"Wrong master password ({++_failures}).");
    }
}

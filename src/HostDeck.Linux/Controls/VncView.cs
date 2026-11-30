using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Vnc;

namespace HostDeck.Linux.Controls;

/// <summary>VNC-Anzeige: WriteableBitmap (gebündelte Updates), Maus, Tastatur (X11-Keysyms), Zwischenablage nur auf Wunsch.</summary>
public sealed class VncView : Panel, IDisposable
{
    private readonly VncSessionViewModel _vm;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
    private readonly Border _statusPanel;
    private readonly Button _actionButton;
    private readonly object _dirtyLock = new();
    private RfbClient? _client;
    private WriteableBitmap? _bitmap;
    private PixelRect? _dirty;
    private bool _renderScheduled;
    private byte _buttons;
    private bool _receiveClipboard;
    private bool _fit = true;
    private bool _everConnected;
    private bool _disposed;

    public VncView(VncSessionViewModel vm)
    {
        _vm = vm;
        Focusable = true;
        Background = Brushes.Black;
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);

        _actionButton = new Button { Content = "Connect", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
        _actionButton.Classes.Add("accent");
        _actionButton.Click += (_, _) =>
        {
            if (_vm.Tab.State == SessionState.Connecting) _vm.CancelConnect();
            else _ = _vm.ConnectAsync();
        };
        var statusStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        statusStack.Children.Add(_status);
        statusStack.Children.Add(_actionButton);
        _statusPanel = new Border { Child = statusStack, Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x20, 0x20, 0x20)) };
        _status.Foreground = Brushes.White;

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        bar.Children.Add(BarButton("Ctrl+Alt+Del", () => _ = _vm.CtrlAltDelCommand.ExecuteAsync(null)));
        // Zwischenablage standardmäßig AUS (sonst ginge ein gerade kopiertes Passwort an den Server bzw. der Server
        // könnte die lokale Zwischenablage überschreiben) – je Richtung bewusst freigeben.
        bar.Children.Add(BarButton("Paste clipboard", () => _ = SendClipboardOnceAsync()));
        var receive = new ToggleButton { Content = "Receive clipboard", Padding = new Thickness(8, 3), FontSize = 11, Focusable = false };
        ToolTip.SetTip(receive, "Let the remote computer write into your clipboard (off by default)");
        receive.IsCheckedChanged += (_, _) => _receiveClipboard = receive.IsChecked == true;
        bar.Children.Add(receive);
        bar.Children.Add(BarButton("1:1 / fit", () =>
        {
            _fit = !_fit;
            _image.Stretch = _fit ? Stretch.Uniform : Stretch.None;
            RenderOptions.SetBitmapInterpolationMode(_image, _fit ? BitmapInterpolationMode.HighQuality : BitmapInterpolationMode.None);
        }));

        Children.Add(new ScrollViewer { Content = _image, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        Children.Add(new Border
        {
            Child = bar, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Background = new SolidColorBrush(Color.FromArgb(0xD0, 0xF0, 0xF0, 0xF0)),
        });
        Children.Add(_statusPanel);

        vm.PropertyChanged += OnVmPropertyChanged;
        vm.Tab.PropertyChanged += OnTabPropertyChanged;
        vm.Tab.Closed += OnTabClosed;
        if (vm.Client is not null) { _everConnected = true; BindClient(vm.Client); } // Tab wurde verschoben
        UpdateStatus();
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!_everConnected && _vm.Client is null) { _everConnected = true; _ = _vm.ConnectAsync(); }
        }, DispatcherPriority.Background);
    }

    private static Button BarButton(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 3), FontSize = 11, Focusable = false };
        b.Click += (_, _) => click();
        return b;
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VncSessionViewModel.Client)) BindClient(_vm.Client);
        if (e.PropertyName == nameof(VncSessionViewModel.Message)) UpdateStatus();
    }

    private void OnTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionTabViewModel.State)) UpdateStatus();
    }

    private void OnTabClosed(object? sender, EventArgs e) => Dispose();

    private void UpdateStatus()
    {
        _statusPanel.IsVisible = _client is null;
        _status.Text = _vm.Message ?? "Not connected.";
        _actionButton.Content = _vm.Tab.State == SessionState.Connecting ? "Cancel" : "Connect";
    }

    private void BindClient(RfbClient? client)
    {
        if (_client is not null)
        {
            _client.FramebufferUpdated -= OnFramebufferUpdated;
            _client.DesktopResized -= OnDesktopResized;
            _client.ClipboardReceived -= OnClipboardReceived;
        }
        _client = client;
        if (client is not null)
        {
            client.FramebufferUpdated += OnFramebufferUpdated;
            client.DesktopResized += OnDesktopResized;
            client.ClipboardReceived += OnClipboardReceived;
            CreateBitmap();
            Focus();
        }
        UpdateStatus();
    }

    // ---- Bild ----------------------------------------------------------------------------------------

    private void CreateBitmap()
    {
        if (_client is not { Width: > 0, Height: > 0 } c) return;
        _bitmap = new WriteableBitmap(new PixelSize(c.Width, c.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        _image.Source = _bitmap;
        lock (_dirtyLock) _dirty = new PixelRect(0, 0, c.Width, c.Height);
        ScheduleRender();
    }

    private void OnDesktopResized(int w, int h) => Dispatcher.UIThread.Post(CreateBitmap);

    private void OnFramebufferUpdated(DirtyRect r)
    {
        lock (_dirtyLock)
        {
            var rect = new PixelRect(r.X, r.Y, r.Width, r.Height);
            _dirty = _dirty is { } d ? d.Union(rect) : rect;
        }
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        lock (_dirtyLock)
        {
            if (_renderScheduled) return;
            _renderScheduled = true;
        }
        Dispatcher.UIThread.Post(Render, DispatcherPriority.Render);
    }

    private void Render()
    {
        PixelRect? dirty;
        lock (_dirtyLock)
        {
            dirty = _dirty;
            _dirty = null;
            _renderScheduled = false;
        }
        if (dirty is not { } d || _bitmap is null || _client is null || _disposed) return;
        var bitmap = _bitmap;
        _client.LockFramebuffer((fb, w, h) =>
        {
            if (w != bitmap.PixelSize.Width || h != bitmap.PixelSize.Height) return; // Größenwechsel folgt
            var x = Math.Clamp(d.X, 0, w);
            var y = Math.Clamp(d.Y, 0, h);
            var width = Math.Clamp(d.Width, 0, w - x);
            var height = Math.Clamp(d.Height, 0, h - y);
            if (width <= 0 || height <= 0) return;
            using var locked = bitmap.Lock();
            for (var row = y; row < y + height; row++)
                Marshal.Copy(fb, (row * w + x) * 4, locked.Address + row * locked.RowBytes + x * 4, width * 4);
        });
        _image.InvalidateVisual();
    }

    // ---- Eingabe -------------------------------------------------------------------------------------

    private (int X, int Y)? MapPoint(PointerEventArgs e)
    {
        if (_client is not { Width: > 0, Height: > 0 } c || _image.Bounds.Width <= 0) return null;
        var p = e.GetPosition(_image);
        double scale = 1, offsetX = 0, offsetY = 0;
        if (_fit)
        {
            scale = Math.Min(_image.Bounds.Width / c.Width, _image.Bounds.Height / c.Height);
            offsetX = (_image.Bounds.Width - c.Width * scale) / 2;
            offsetY = (_image.Bounds.Height - c.Height * scale) / 2;
        }
        return (Math.Clamp((int)((p.X - offsetX) / scale), 0, c.Width - 1), Math.Clamp((int)((p.Y - offsetY) / scale), 0, c.Height - 1));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        UpdateButtons(e.GetCurrentPoint(this).Properties);
        SendPointer(e);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        UpdateButtons(e.GetCurrentPoint(this).Properties);
        SendPointer(e);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        SendPointer(e);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (MapPoint(e) is not { } p || _client is null) return;
        var bit = (byte)(e.Delta.Y > 0 ? 8 : 16);
        _ = _client.SendPointerAsync(p.X, p.Y, (byte)(_buttons | bit));
        _ = _client.SendPointerAsync(p.X, p.Y, _buttons);
        e.Handled = true;
    }

    private void UpdateButtons(PointerPointProperties props) =>
        _buttons = (byte)((props.IsLeftButtonPressed ? 1 : 0) | (props.IsMiddleButtonPressed ? 2 : 0) | (props.IsRightButtonPressed ? 4 : 0));

    private void SendPointer(PointerEventArgs e)
    {
        if (MapPoint(e) is { } p && _client is not null) _ = _client.SendPointerAsync(p.X, p.Y, _buttons);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        OnKey(e, true);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        OnKey(e, false);
    }

    private void OnKey(KeyEventArgs e, bool down)
    {
        if (_client is null || e.Handled) return;
        var keysym = SpecialKeysym(e.Key);
        var ctrlOrAlt = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (keysym == 0 && ctrlOrAlt && e.Key is >= Key.A and <= Key.Z) keysym = (uint)('a' + (e.Key - Key.A));
        if (keysym == 0 && ctrlOrAlt && e.Key is >= Key.D0 and <= Key.D9) keysym = (uint)('0' + (e.Key - Key.D0));
        if (keysym == 0) return; // druckbare Zeichen kommen über TextInput (Tastaturlayout!)
        _ = _client.SendKeyAsync(keysym, down);
        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_client is null || string.IsNullOrEmpty(e.Text)) return;
        foreach (var rune in e.Text.EnumerateRunes())
        {
            if (Rune.IsControl(rune)) continue;
            var keysym = rune.Value <= 0xFF ? (uint)rune.Value : 0x01000000u | (uint)rune.Value;
            _ = _client.SendKeyAsync(keysym, true);
            _ = _client.SendKeyAsync(keysym, false);
        }
        e.Handled = true;
    }

    internal static uint SpecialKeysym(Key key) => key switch
    {
        Key.Back => 0xff08, Key.Tab => 0xff09, Key.Enter => 0xff0d, Key.Escape => 0xff1b, Key.Delete => 0xffff,
        Key.Home => 0xff50, Key.Left => 0xff51, Key.Up => 0xff52, Key.Right => 0xff53, Key.Down => 0xff54,
        Key.PageUp => 0xff55, Key.PageDown => 0xff56, Key.End => 0xff57, Key.Insert => 0xff63,
        Key.LeftShift => 0xffe1, Key.RightShift => 0xffe2, Key.LeftCtrl => 0xffe3, Key.RightCtrl => 0xffe4,
        Key.LeftAlt => 0xffe9, Key.RightAlt => 0xffea, Key.LWin => 0xffeb, Key.RWin => 0xffec, Key.CapsLock => 0xffe5,
        >= Key.F1 and <= Key.F12 => 0xffbe + (uint)(key - Key.F1),
        _ => 0,
    };

    // ---- Zwischenablage ------------------------------------------------------------------------------

    private void OnClipboardReceived(string text) => Dispatcher.UIThread.Post(async () =>
    {
        if (!_receiveClipboard || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(text); }
        catch (InvalidOperationException) { }
    });

    private async Task SendClipboardOnceAsync()
    {
        if (_client is null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            var text = await clipboard.TryGetTextAsync();
            if (!string.IsNullOrEmpty(text)) await _client.SendClipboardAsync(text);
        }
        catch (InvalidOperationException) { }
        Focus();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        BindClient(null); // Verbindung lebt im ViewModel weiter (Tab verschoben) bzw. wird vom Tab geschlossen
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.Tab.PropertyChanged -= OnTabPropertyChanged;
        _vm.Tab.Closed -= OnTabClosed;
    }
}

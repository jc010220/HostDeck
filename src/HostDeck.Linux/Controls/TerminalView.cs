using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HostDeck.Linux.Services;
using HostDeck.Linux.Views;
using HostDeck.Presentation.Terminal;
using HostDeck.Presentation.ViewModels;
using HostDeck.Terminal;

namespace HostDeck.Linux.Controls;

/// <summary>Einstellungen und Rückrufe der App für alle Terminals (wie die statischen Eigenschaften der Windows-TerminalView).</summary>
public static class TerminalOptions
{
    public static double FontSize { get; set; } = 14;
    public static Func<bool> RightClickMenu { get; set; } = () => true;
    public static Func<bool> ConfirmMultiLinePaste { get; set; } = () => true;
    public static Action? MultiLinePasteConfirmationTurnedOff { get; set; }
    public static Func<TerminalSessionViewModel?, string?> Recipients { get; set; } = _ => null;
    public static Func<bool> CtrlVPaste { get; set; } = () => false;
    public static Action<double>? FontSizeChanged { get; set; }
    public static Action<SessionTabViewModel>? TabActivated { get; set; }

    internal static event Action? Broadcast;
    /// <summary>Theme/Schriftgröße/Optionen geändert ⇒ alle offenen Terminals aktualisieren.</summary>
    public static void NotifyChanged() => Broadcast?.Invoke();
}

/// <summary>
/// Terminal eines SSH/Telnet-Tabs: eigene Emulation (<see cref="TerminalEmulator"/>) + Suchleiste. Ausgabe aus dem
/// Netzwerk-Thread wird gesammelt und gebündelt im UI-Thread verarbeitet (große Ausgaben wie „cat“ bleiben flüssig).
/// </summary>
public sealed class TerminalView : Panel, IDisposable
{
    private readonly SessionTabViewModel _tab;
    private readonly TerminalSessionViewModel _terminal;
    private readonly TerminalEmulator _emulator = new(120, 32);
    private readonly TerminalControl _control;
    private readonly Border _searchBar;
    private readonly TextBox _searchBox;
    private readonly StringBuilder _pending = new();
    private readonly object _lock = new();
    private bool _flushScheduled;
    private IDisposable? _subscription;
    private bool _disposed;

    public TerminalView(SessionTabViewModel tab)
    {
        _tab = tab;
        _terminal = tab.Terminal!;
        _control = new TerminalControl(_emulator, TerminalOptions.FontSize);
        ApplyTheme();
        Children.Add(_control);

        _searchBox = new TextBox { Width = 220, PlaceholderText = "Find …" };
        var next = new Button { Content = "↓", Padding = new Thickness(8, 2) };
        var prev = new Button { Content = "↑", Padding = new Thickness(8, 2) };
        var close = new Button { Content = "✕", Padding = new Thickness(8, 2) };
        ToolTip.SetTip(next, "Next (Enter)");
        ToolTip.SetTip(prev, "Previous (Shift+Enter)");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(_searchBox);
        row.Children.Add(prev);
        row.Children.Add(next);
        row.Children.Add(close);
        _searchBar = new Border
        {
            Child = row, Padding = new Thickness(6), CornerRadius = new CornerRadius(0, 0, 6, 6), IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 16, 0),
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x3a, 0x3a, 0x3a)),
        };
        Children.Add(_searchBar);
        next.Click += (_, _) => FindNext(backwards: false);
        prev.Click += (_, _) => FindNext(backwards: true);
        close.Click += (_, _) => CloseSearch();
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { FindNext(e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
            else if (e.Key == Key.Escape) { CloseSearch(); e.Handled = true; }
        };
        _searchBox.TextChanged += (_, _) => { _control.ClearSearch(); if (!string.IsNullOrEmpty(_searchBox.Text)) FindNext(false); };

        // Emulator ⇔ Sitzung
        _emulator.Reply += reply => _terminal.Send(reply);       // Antworten (DA/DSR) direkt, nie per Multi-Exec
        _control.Input += data => _terminal.OnUserInput(data);   // Multi-Exec entscheidet das MainViewModel
        _control.GridSizeChanged += (cols, rows) => _terminal.Resize((uint)cols, (uint)rows);
        _control.PasteRequested += () => _ = PasteAsync();
        _control.Copied += text => _ = SetClipboardAsync(text);
        _control.MenuRequested += selection =>
        {
            if (TerminalOptions.RightClickMenu()) ShowContextMenu(selection);
            else _ = PasteAsync();
        };
        _control.SearchRequested += OpenSearch;
        _control.LinkActivated += url => DesktopIntegration.OpenUrl(url);
        _control.FontSizeChangedByUser += size => { TerminalOptions.FontSize = size; TerminalOptions.FontSizeChanged?.Invoke(size); };
        _control.KeyFilter = e =>
        {
            // Strg+V fügt ein, wenn eingestellt (sonst geht ^V an den Server)
            if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control && TerminalOptions.CtrlVPaste()) { _ = PasteAsync(); return true; }
            return false;
        };
        _control.GotFocus += (_, _) => TerminalOptions.TabActivated?.Invoke(_tab);
        TerminalOptions.Broadcast += OnOptionsChanged;
        _tab.FocusRequested += OnFocusRequested;
        _tab.Closed += OnTabClosed;
        ActualThemeVariantChanged += (_, _) => ApplyTheme();

        AttachedToVisualTree += (_, _) =>
        {
            // Verlauf (z. B. „Verbinde …“) nachliefern, danach live
            _subscription ??= _terminal.Subscribe(Enqueue);
            if (_tab.FocusPending) Dispatcher.UIThread.Post(FocusTerminal, DispatcherPriority.Input);
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsVisible && _tab.FocusPending) Dispatcher.UIThread.Post(FocusTerminal, DispatcherPriority.Input);
        };
    }

    private void OnOptionsChanged()
    {
        if (Math.Abs(_control.FontSize - TerminalOptions.FontSize) > 0.01) _control.SetFontSize(TerminalOptions.FontSize);
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        _control.Palette = ThemeService.IsDark ? TerminalTheme.Dark : TerminalTheme.Light;
        _control.InvalidateVisual();
    }

    private void OnFocusRequested(object? sender, EventArgs e) => Dispatcher.UIThread.Post(FocusTerminal, DispatcherPriority.Input);

    /// <summary>Tastatur ins Terminal – nur wenn sichtbar und das Fenster aktiv ist (anderes Programm nicht stören).</summary>
    private void FocusTerminal()
    {
        if (_disposed || !IsEffectivelyVisible) return;
        if (TopLevel.GetTopLevel(this) is Window { IsActive: false }) return;
        _tab.FocusPending = false;
        _control.Focus();
    }

    // ---- Ausgabe ---------------------------------------------------------------------------------------

    private void Enqueue(string text)
    {
        lock (_lock)
        {
            _pending.Append(text);
            if (_flushScheduled) return;
            _flushScheduled = true;
        }
        Dispatcher.UIThread.Post(Flush, DispatcherPriority.Background);
    }

    private void Flush()
    {
        string data;
        lock (_lock)
        {
            data = _pending.ToString();
            _pending.Clear();
            _flushScheduled = false;
        }
        if (_disposed || data.Length == 0) return;
        _emulator.Feed(data);
        _control.InvalidateVisual();
    }

    // ---- Einfügen (gleiche Regeln wie unter Windows: PastePolicy) -------------------------------------

    private async Task PasteAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        string? text;
        try { text = await clipboard.TryGetTextAsync(); }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { return; }
        if (string.IsNullOrEmpty(text) || _disposed) return;

        var recipients = TerminalOptions.Recipients(_terminal);
        var multiExec = recipients is not null;
        var decision = PastePolicy.Prepare(text, multiExec, TerminalOptions.ConfirmMultiLinePaste());
        var toSend = decision.Text;
        if (decision.NeedsConfirmation)
        {
            var dialog = new PasteConfirmDialog(PastePolicy.DialogIntro(decision, multiExec, recipients), decision.DialogText, canSkip: !decision.Forced);
            if (dialog.ShowModal(TopLevel.GetTopLevel(this) as Window) != true) { FocusTerminal(); return; }
            if (dialog.DontAskAgain && !decision.Forced) TerminalOptions.MultiLinePasteConfirmationTurnedOff?.Invoke();
            toSend = dialog.EditedText;
        }
        if (recipients != TerminalOptions.Recipients(_terminal)) return;
        _control.ScrollToBottom();
        _terminal.OnUserInput(PastePolicy.ToTerminalInput(toSend, _emulator.BracketedPaste, _terminal.QuotedInsertPending));
        FocusTerminal();
    }

    private async Task SetClipboardAsync(string? text)
    {
        if (string.IsNullOrEmpty(text) || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { }
    }

    // ---- Kontextmenü und Suche -------------------------------------------------------------------------

    private void ShowContextMenu(string selection)
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, string? gesture, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture is not null) item.InputGesture = KeyGesture.Parse(gesture);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        var connected = _tab.State == SessionState.Connected;
        Item("Copy", "Ctrl+Shift+C", () => _ = SetClipboardAsync(selection), selection.Length > 0);
        Item("Paste", "Ctrl+Shift+V", () => _ = PasteAsync(), connected);
        Item("Select all", null, () => _control.SelectAll());
        menu.Items.Add(new Separator());
        Item("Find …", "Ctrl+Shift+F", OpenSearch);
        Item("Copy all to clipboard", null, () => _ = SetClipboardAsync(_emulator.GetAllText()));
        Item("Clear scrollback", null, () => { _emulator.ClearScrollback(); _control.ScrollToBottom(); });
        Item("Reset terminal", null, () => { _emulator.FullReset(); _control.ScrollToBottom(); });
        menu.Items.Add(new Separator());
        Item("Reconnect", null, () => _tab.ReconnectCommand.Execute(null), !connected && _tab.State != SessionState.Connecting);
        if (_terminal.IsSerial) Item("Send break", null, () => _ = _terminal.SendBreakAsync(), connected);
        if (_terminal.LogPath is { } logPath)
        {
            Item("Open session log", null, () => Services.DesktopIntegration.OpenFile(logPath));
            Item("Show session log folder", null, () => Services.DesktopIntegration.OpenFolder(Path.GetDirectoryName(logPath)!));
        }
        Item("Duplicate session", null, () => _tab.RequestDuplicateCommand.Execute(null));
        Item("Duplicate in split view", "Ctrl+Shift+D", () => _tab.RequestDuplicateSplitCommand.Execute(null));
        Item("Open in new window", null, () => _tab.RequestDetachCommand.Execute(null));
        menu.Closed += (_, _) => FocusTerminal();
        menu.Open(_control);
    }

    private void OpenSearch()
    {
        _searchBar.IsVisible = true;
        _searchBox.Focus();
        _searchBox.SelectAll();
    }

    private void FindNext(bool backwards)
    {
        var query = _searchBox.Text ?? "";
        if (query.Length == 0) return;
        _searchBox.Foreground = _control.Find(query, backwards) ? null : Brushes.IndianRed;
    }

    private void CloseSearch()
    {
        _searchBar.IsVisible = false;
        _control.ClearSearch();
        FocusTerminal();
    }

    private void OnTabClosed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _subscription?.Dispose();
        _subscription = null;
        TerminalOptions.Broadcast -= OnOptionsChanged;
        _tab.FocusRequested -= OnFocusRequested;
        _tab.Closed -= OnTabClosed;
    }
}

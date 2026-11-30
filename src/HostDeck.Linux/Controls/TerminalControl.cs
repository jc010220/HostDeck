using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using HostDeck.Terminal;

namespace HostDeck.Linux.Controls;

/// <summary>
/// Zeichnet einen <see cref="TerminalEmulator"/> und setzt Tastatur/Maus in Terminal-Eingaben um.
/// Was mit Eingaben, Einfügen und Menüs passiert, entscheidet der Besitzer (<see cref="TerminalView"/>).
/// </summary>
public sealed class TerminalControl : Control
{
    private readonly TerminalEmulator _emulator;
    private Typeface _typeface;
    private double _fontSize;
    private double _cellWidth = 8, _cellHeight = 16, _baseline;
    private int _scrollOffset;              // Zeilen über dem Live-Bildschirm (0 = unten)
    private BufferPoint? _selectionAnchor, _selectionActive;
    private bool _selecting;
    private (BufferPoint Start, BufferPoint End)? _searchMatch;
    private bool _mouseButtonDown;
    private MouseButtonKind _mouseButton;

    public TerminalControl(TerminalEmulator emulator, double fontSize)
    {
        _emulator = emulator;
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        _typeface = new Typeface(new FontFamily("DejaVu Sans Mono, Ubuntu Mono, Liberation Mono, Noto Sans Mono, monospace"));
        SetFontSize(fontSize);
        emulator.ScrolledIntoHistory += n => { if (_scrollOffset > 0) _scrollOffset = Math.Min(_scrollOffset + n, emulator.Screen.Scrollback.Count); };
    }

    public TerminalTheme Palette { get; set; } = TerminalTheme.Dark;
    public TerminalEmulator Emulator => _emulator;
    public double FontSize => _fontSize;

    /// <summary>Tastatureingabe für den Server (bereits kodiert).</summary>
    public event Action<string>? Input;
    /// <summary>Neue Größe in Zeichen.</summary>
    public event Action<int, int>? GridSizeChanged;
    public event Action? PasteRequested;
    /// <summary>Rechtsklick (Menü oder Einfügen entscheidet die Ansicht); Argument = aktuelle Auswahl.</summary>
    public event Action<string>? MenuRequested;
    public event Action<string>? Copied;
    public event Action<double>? FontSizeChangedByUser;
    public event Action? SearchRequested;
    public event Action<string>? LinkActivated;
    /// <summary>Tastendruck, den die Ansicht abfangen darf (true = verarbeitet), bevor er ans Terminal geht.</summary>
    public Func<KeyEventArgs, bool>? KeyFilter { get; set; }

    public void SetFontSize(double size)
    {
        _fontSize = Math.Clamp(size, 8, 32);
        var probe = new FormattedText("MMMMMMMMMM", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, Brushes.White);
        _cellWidth = Math.Max(1, probe.WidthIncludingTrailingWhitespace / 10);
        _cellHeight = Math.Ceiling(probe.Height);
        _baseline = probe.Baseline;
        UpdateSize();
        InvalidateVisual();
    }

    // ---- Größe ---------------------------------------------------------------------------------------

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateSize();
    }

    private void UpdateSize()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var cols = Math.Max(2, (int)((Bounds.Width - 4) / _cellWidth));
        var rows = Math.Max(1, (int)((Bounds.Height - 2) / _cellHeight));
        if (cols == _emulator.Columns && rows == _emulator.Rows) return;
        _emulator.Resize(cols, rows);
        _scrollOffset = Math.Min(_scrollOffset, _emulator.Screen.Scrollback.Count);
        GridSizeChanged?.Invoke(cols, rows);
    }

    // ---- Zeichnen ------------------------------------------------------------------------------------

    private long TopLineNumber
    {
        get
        {
            var screen = _emulator.Screen;
            return screen.FirstLineNumber + screen.Scrollback.Count - _scrollOffset;
        }
    }

    public override void Render(DrawingContext context)
    {
        var theme = Palette;
        var reverse = _emulator.ReverseVideo;
        var defaultBg = reverse ? theme.Foreground : theme.Background;
        context.FillRectangle(new SolidColorBrush(defaultBg), new Rect(Bounds.Size));
        var screen = _emulator.Screen;
        var top = TopLineNumber;
        var (selStart, selEnd) = OrderedSelection();
        const double padX = 2;

        for (var row = 0; row < _emulator.Rows; row++)
        {
            var number = top + row;
            var line = BufferText.LineAt(screen, number);
            if (line is null) continue;
            var y = row * _cellHeight;
            var col = 0;
            while (col < line.Length)
            {
                // Lauf gleicher Darstellung sammeln
                var cell = line.Cells[col];
                var (fg, bg, flags) = Colors(cell.Attributes, number, col, selStart, selEnd, theme, reverse);
                var start = col;
                var text = new StringBuilder();
                var simple = true;
                do
                {
                    var c = line.Cells[col];
                    if (c.Width != 0)
                    {
                        var t = c.Text ?? " ";
                        if (t.Length != 1 || t[0] > 0x7E) simple = false;
                        text.Append(t);
                    }
                    col++;
                } while (col < line.Length && SameLook(line.Cells[col], fg, bg, flags, number, col, selStart, selEnd, theme, reverse) && simple && IsSimple(line.Cells[col]));

                var x = padX + start * _cellWidth;
                var width = (col - start) * _cellWidth;
                if (bg != defaultBg) context.FillRectangle(new SolidColorBrush(bg), new Rect(x, y, width, _cellHeight));
                if ((flags & CellFlags.Hidden) != 0) continue;
                var brush = new SolidColorBrush((flags & CellFlags.Dim) != 0 ? Color.FromArgb(0x99, fg.R, fg.G, fg.B) : fg);
                var typeface = new Typeface(_typeface.FontFamily,
                    (flags & CellFlags.Italic) != 0 ? FontStyle.Italic : FontStyle.Normal,
                    (flags & CellFlags.Bold) != 0 ? FontWeight.Bold : FontWeight.Normal);
                if (simple)
                {
                    var s = text.ToString();
                    if (s.Trim().Length > 0) DrawText(context, s, typeface, brush, x, y, flags, width);
                    else if ((flags & (CellFlags.Underline | CellFlags.Strikethrough)) != 0) DrawDecorations(context, brush, x, y, width, flags);
                }
                else
                {
                    // Nicht-ASCII einzeln an seiner Zelle zeichnen (Fallback-Schriften haben andere Breiten)
                    for (var c = start; c < col; c++)
                    {
                        var ce = line.Cells[c];
                        if (ce.Width == 0 || ce.IsBlank) continue;
                        DrawText(context, ce.Text!, typeface, brush, padX + c * _cellWidth, y, flags, ce.Width * _cellWidth);
                    }
                }
            }
        }

        DrawCursor(context, theme, padX);

        // Bildlaufanzeige, wenn hochgescrollt
        if (_scrollOffset > 0 && screen.Scrollback.Count > 0)
        {
            var total = screen.TotalLines;
            var visible = _emulator.Rows;
            var h = Math.Max(20, Bounds.Height * visible / total);
            var pos = (Bounds.Height - h) * (1 - (double)_scrollOffset / screen.Scrollback.Count);
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(0x80, 0x88, 0x88, 0x88)), new Rect(Bounds.Width - 5, pos, 4, h), 2);
        }
    }

    private static bool IsSimple(Cell c) => c.Width == 1 && (c.Text is null || c.Text.Length == 1 && c.Text[0] <= 0x7E);

    private bool SameLook(Cell c, Color fg, Color bg, CellFlags flags, long number, int col, BufferPoint? s, BufferPoint? e, TerminalTheme theme, bool reverse)
    {
        var (f2, b2, fl2) = Colors(c.Attributes, number, col, s, e, theme, reverse);
        return f2 == fg && b2 == bg && fl2 == flags;
    }

    private (Color Fg, Color Bg, CellFlags Flags) Colors(CellAttributes a, long number, int col, BufferPoint? selStart, BufferPoint? selEnd, TerminalTheme theme, bool reverse)
    {
        var bold = a.Has(CellFlags.Bold);
        var fg = theme.Resolve(a.Foreground, true, bold);
        var bg = theme.Resolve(a.Background, false, false);
        if (a.Has(CellFlags.Inverse) ^ reverse) (fg, bg) = (bg, fg);
        if (a.Has(CellFlags.Hidden)) fg = bg;
        var point = new BufferPoint(number, col);
        if (_searchMatch is { } m && point >= m.Start && point <= m.End) { bg = theme.SearchMatch; fg = Avalonia.Media.Colors.Black; }
        else if (selStart is { } s && selEnd is { } e && point >= s && point <= e) { bg = theme.SelectionBackground; fg = theme.SelectionForeground; }
        return (fg, bg, a.Flags & (CellFlags.Bold | CellFlags.Dim | CellFlags.Italic | CellFlags.Underline | CellFlags.Strikethrough | CellFlags.Hidden));
    }

    private void DrawText(DrawingContext context, string text, Typeface typeface, IBrush brush, double x, double y, CellFlags flags, double width)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, _fontSize, brush);
        context.DrawText(formatted, new Point(x, y + (_cellHeight - formatted.Height) / 2));
        DrawDecorations(context, brush, x, y, width, flags);
    }

    private void DrawDecorations(DrawingContext context, IBrush brush, double x, double y, double width, CellFlags flags)
    {
        if ((flags & CellFlags.Underline) != 0) context.FillRectangle(brush, new Rect(x, y + Math.Min(_cellHeight - 1, _baseline + 2), width, 1));
        if ((flags & CellFlags.Strikethrough) != 0) context.FillRectangle(brush, new Rect(x, y + _cellHeight / 2, width, 1));
    }

    private void DrawCursor(DrawingContext context, TerminalTheme theme, double padX)
    {
        if (!_emulator.CursorVisible || _scrollOffset > 0) return;
        var x = padX + _emulator.CursorColumn * _cellWidth;
        var y = _emulator.CursorRow * _cellHeight;
        var line = _emulator.Screen.Lines[_emulator.CursorRow];
        var cell = line.Cells[_emulator.CursorColumn];
        var w = (cell.Width == 2 ? 2 : 1) * _cellWidth;
        var brush = new SolidColorBrush(theme.Cursor);
        if (!IsFocused) { context.DrawRectangle(new Pen(brush, 1), new Rect(x + 0.5, y + 0.5, w - 1, _cellHeight - 1)); return; }
        switch (_emulator.CursorStyle)
        {
            case CursorStyle.Bar: context.FillRectangle(brush, new Rect(x, y, 2, _cellHeight)); break;
            case CursorStyle.Underline: context.FillRectangle(brush, new Rect(x, y + _cellHeight - 2, w, 2)); break;
            default:
                context.FillRectangle(brush, new Rect(x, y, w, _cellHeight));
                if (!cell.IsBlank && cell.Width != 0)
                    DrawText(context, cell.Text!, _typeface, new SolidColorBrush(theme.Background), x, y, CellFlags.None, w);
                break;
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

    // ---- Tastatur ------------------------------------------------------------------------------------

    private static TerminalModifiers Mods(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? TerminalModifiers.Shift : 0) |
        (m.HasFlag(KeyModifiers.Alt) ? TerminalModifiers.Alt : 0) |
        (m.HasFlag(KeyModifiers.Control) ? TerminalModifiers.Control : 0);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (KeyFilter?.Invoke(e) == true) { e.Handled = true; return; }
        var mods = e.KeyModifiers;
        var ctrlShift = KeyModifiers.Control | KeyModifiers.Shift;

        // Kopieren/Einfügen/Suchen/Zoom wie im Windows-Terminal von HostDeck
        if (mods == ctrlShift && e.Key == Key.C) { CopySelection(); e.Handled = true; return; }
        if ((mods == ctrlShift && e.Key == Key.V) || (mods == KeyModifiers.Shift && e.Key == Key.Insert)) { PasteRequested?.Invoke(); e.Handled = true; return; }
        if (mods == ctrlShift && e.Key == Key.F) { SearchRequested?.Invoke(); e.Handled = true; return; }
        if (mods == KeyModifiers.Shift && e.Key is Key.PageUp or Key.PageDown)
        {
            ScrollBy(e.Key == Key.PageUp ? _emulator.Rows - 1 : -(_emulator.Rows - 1));
            e.Handled = true;
            return;
        }

        var key = e.Key switch
        {
            Key.Enter => TerminalKey.Enter, Key.Tab => TerminalKey.Tab, Key.Back => TerminalKey.Backspace, Key.Escape => TerminalKey.Escape,
            Key.Up => TerminalKey.Up, Key.Down => TerminalKey.Down, Key.Left => TerminalKey.Left, Key.Right => TerminalKey.Right,
            Key.Home => TerminalKey.Home, Key.End => TerminalKey.End, Key.PageUp => TerminalKey.PageUp, Key.PageDown => TerminalKey.PageDown,
            Key.Insert => TerminalKey.Insert, Key.Delete => TerminalKey.Delete,
            Key.F1 => TerminalKey.F1, Key.F2 => TerminalKey.F2, Key.F3 => TerminalKey.F3, Key.F4 => TerminalKey.F4,
            Key.F5 => TerminalKey.F5, Key.F6 => TerminalKey.F6, Key.F7 => TerminalKey.F7, Key.F8 => TerminalKey.F8,
            Key.F9 => TerminalKey.F9, Key.F10 => TerminalKey.F10, Key.F11 => TerminalKey.F11, Key.F12 => TerminalKey.F12,
            _ => TerminalKey.None,
        };
        if (key != TerminalKey.None)
        {
            if (InputEncoder.Encode(key, Mods(mods), _emulator.ApplicationCursorKeys) is { } seq) Send(seq);
            e.Handled = true;
            return;
        }

        // Strg/Alt + Taste: Steuerzeichen bzw. ESC-Präfix (Text ohne Modifikatoren kommt über TextInput)
        if (mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Alt))
        {
            var ch = KeyChar(e);
            if (ch is { } c && InputEncoder.EncodeChar(c, Mods(mods)) is { } encoded)
            {
                Send(encoded);
                e.Handled = true;
            }
        }
    }

    /// <summary>Zeichen der Taste (layoutabhängig über KeySymbol, sonst die physische Taste).</summary>
    private static char? KeyChar(KeyEventArgs e)
    {
        if (e.KeySymbol is { Length: 1 } symbol && symbol[0] >= 0x20) return symbol[0];
        return e.Key switch
        {
            >= Key.A and <= Key.Z => (char)('a' + (e.Key - Key.A)),
            >= Key.D0 and <= Key.D9 => (char)('0' + (e.Key - Key.D0)),
            Key.Space => ' ',
            Key.OemOpenBrackets => '[',
            Key.OemCloseBrackets => ']',
            Key.OemPipe or Key.OemBackslash => '\\',
            Key.OemMinus => '-',
            Key.OemQuestion => '/',
            _ => null,
        };
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || string.IsNullOrEmpty(e.Text)) return;
        // Steuerzeichen über TextInput (manche Eingabemethoden) nicht doppelt senden
        var text = new string(e.Text.Where(c => c >= 0x20 && c != 0x7F).ToArray());
        if (text.Length > 0) Send(text);
        e.Handled = true;
    }

    private void Send(string data)
    {
        if (_scrollOffset != 0) { _scrollOffset = 0; InvalidateVisual(); }
        ClearSelection();
        Input?.Invoke(data);
    }

    // ---- Maus ----------------------------------------------------------------------------------------

    private (int Col, int Row) CellAt(Point p) =>
        (Math.Clamp((int)((p.X - 2) / _cellWidth), 0, _emulator.Columns - 1), Math.Clamp((int)(p.Y / _cellHeight), 0, _emulator.Rows - 1));

    private BufferPoint PointAt(Point p)
    {
        var (col, row) = CellAt(p);
        return new BufferPoint(TopLineNumber + row, col);
    }

    /// <summary>Maus an den Server melden? (Umschalt hält die Auswahl wie bei xterm möglich.)</summary>
    private bool ReportsMouse(KeyModifiers mods) => _emulator.MouseTracking != MouseTracking.None && !mods.HasFlag(KeyModifiers.Shift) && _scrollOffset == 0;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        var props = point.Properties;
        var button = props.IsLeftButtonPressed ? MouseButtonKind.Left : props.IsMiddleButtonPressed ? MouseButtonKind.Middle : props.IsRightButtonPressed ? MouseButtonKind.Right : MouseButtonKind.None;

        if (ReportsMouse(e.KeyModifiers) && button != MouseButtonKind.None)
        {
            var (col, row) = CellAt(point.Position);
            _mouseButtonDown = true;
            _mouseButton = button;
            if (InputEncoder.EncodeMouse(_emulator.MouseTracking, _emulator.SgrMouse, MouseEventKind.Press, button, col, row, Mods(e.KeyModifiers), true) is { } seq)
                Input?.Invoke(seq);
            e.Handled = true;
            return;
        }

        if (button == MouseButtonKind.Left)
        {
            var at = PointAt(point.Position);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && LinkAt(at) is { } link) { LinkActivated?.Invoke(link); e.Handled = true; return; }
            if (e.ClickCount == 2 && BufferText.WordAt(_emulator.Screen, at) is { } word)
            {
                _selectionAnchor = word.Start;
                _selectionActive = word.End;
                CopySelection();
            }
            else if (e.ClickCount >= 3)
            {
                _selectionAnchor = new BufferPoint(at.Line, 0);
                _selectionActive = new BufferPoint(at.Line, _emulator.Columns - 1);
                CopySelection();
            }
            else
            {
                _selectionAnchor = at;
                _selectionActive = null;
                _selecting = true;
                e.Pointer.Capture(this);
            }
            InvalidateVisual();
            e.Handled = true;
        }
        else if (button == MouseButtonKind.Middle)
        {
            PasteRequested?.Invoke(); // X11-Gewohnheit: Mittelklick fügt ein (mit denselben Rückfragen)
            e.Handled = true;
        }
        else if (button == MouseButtonKind.Right)
        {
            MenuRequested?.Invoke(SelectedText());
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (_mouseButtonDown || (_emulator.MouseTracking == MouseTracking.AnyEvent && ReportsMouse(e.KeyModifiers)))
        {
            var (col, row) = CellAt(position);
            if (InputEncoder.EncodeMouse(_emulator.MouseTracking, _emulator.SgrMouse, MouseEventKind.Move, _mouseButtonDown ? _mouseButton : MouseButtonKind.None,
                    col, row, Mods(e.KeyModifiers), _mouseButtonDown) is { } seq && seq != _lastMove)
            {
                _lastMove = seq;
                Input?.Invoke(seq);
            }
            return;
        }
        if (!_selecting) return;
        // Am Rand weiterscrollen
        if (position.Y < 0) ScrollBy(1);
        else if (position.Y > Bounds.Height) ScrollBy(-1);
        _selectionActive = PointAt(position);
        InvalidateVisual();
    }

    private string? _lastMove;

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_mouseButtonDown)
        {
            _mouseButtonDown = false;
            var (col, row) = CellAt(e.GetPosition(this));
            if (InputEncoder.EncodeMouse(_emulator.MouseTracking, _emulator.SgrMouse, MouseEventKind.Release, _mouseButton, col, row, Mods(e.KeyModifiers), false) is { } seq)
                Input?.Invoke(seq);
            return;
        }
        if (!_selecting) return;
        _selecting = false;
        e.Pointer.Capture(null);
        if (_selectionActive is { } active && _selectionAnchor is { } anchor && active != anchor) CopySelection(); // Markieren = Kopieren
        else { _selectionAnchor = _selectionActive = null; InvalidateVisual(); }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            SetFontSize(_fontSize + (e.Delta.Y > 0 ? 1 : -1));
            FontSizeChangedByUser?.Invoke(_fontSize);
            e.Handled = true;
            return;
        }
        var lines = (int)Math.Round(e.Delta.Y * 3);
        if (lines == 0) lines = Math.Sign(e.Delta.Y);
        if (ReportsMouse(e.KeyModifiers))
        {
            var (col, row) = CellAt(e.GetPosition(this));
            var button = lines > 0 ? MouseButtonKind.WheelUp : MouseButtonKind.WheelDown;
            for (var i = 0; i < Math.Min(Math.Abs(lines), 5); i++)
                if (InputEncoder.EncodeMouse(_emulator.MouseTracking, _emulator.SgrMouse, MouseEventKind.Press, button, col, row, Mods(e.KeyModifiers), false) is { } seq)
                    Input?.Invoke(seq);
        }
        else if (_emulator.IsAlternateScreen)
        {
            // Alternativbildschirm (less, man, vim ohne Maus): Mausrad als Pfeiltasten (wie VTE)
            var seq = InputEncoder.Encode(lines > 0 ? TerminalKey.Up : TerminalKey.Down, TerminalModifiers.None, _emulator.ApplicationCursorKeys)!;
            Input?.Invoke(string.Concat(Enumerable.Repeat(seq, Math.Abs(lines))));
        }
        else ScrollBy(lines);
        e.Handled = true;
    }

    public void ScrollBy(int lines)
    {
        var max = _emulator.Screen.Scrollback.Count;
        var next = Math.Clamp(_scrollOffset + lines, 0, max);
        if (next == _scrollOffset) return;
        _scrollOffset = next;
        InvalidateVisual();
    }

    public void ScrollToBottom() { _scrollOffset = 0; InvalidateVisual(); }

    // ---- Auswahl, Links, Suche -----------------------------------------------------------------------

    private (BufferPoint? Start, BufferPoint? End) OrderedSelection()
    {
        if (_selectionAnchor is not { } a || _selectionActive is not { } b) return (null, null);
        return a <= b ? (a, b) : (b, a);
    }

    public string SelectedText()
    {
        var (s, e) = OrderedSelection();
        return s is { } start && e is { } end ? BufferText.GetText(_emulator.Screen, start, end) : "";
    }

    public void ClearSelection()
    {
        if (_selectionAnchor is null && _selectionActive is null) return;
        _selectionAnchor = _selectionActive = null;
        InvalidateVisual();
    }

    public void SelectAll()
    {
        var screen = _emulator.Screen;
        _selectionAnchor = new BufferPoint(screen.FirstLineNumber, 0);
        _selectionActive = new BufferPoint(screen.FirstLineNumber + screen.TotalLines - 1, _emulator.Columns - 1);
        InvalidateVisual();
    }

    private void CopySelection()
    {
        var text = SelectedText();
        if (text.Length > 0) Copied?.Invoke(text);
        InvalidateVisual();
    }

    /// <summary>http(s)-Link unter der Position (Strg+Klick öffnet ihn im Browser).</summary>
    private string? LinkAt(BufferPoint at)
    {
        var line = BufferText.LineAt(_emulator.Screen, at.Line);
        if (line is null) return null;
        var text = line.GetText(trimEnd: false);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"https?://[^\s""'<>`]+"))
        {
            // Zeichenindex ≈ Spalte (Links bestehen aus ASCII)
            if (at.Column >= m.Index && at.Column < m.Index + m.Length) return m.Value.TrimEnd('.', ',', ')', ']', ';', ':');
        }
        return null;
    }

    /// <summary>Nächsten Treffer suchen und hinscrollen; false = nichts gefunden.</summary>
    public bool Find(string query, bool backwards)
    {
        var screen = _emulator.Screen;
        var from = _searchMatch?.Start ?? (backwards
            ? new BufferPoint(screen.FirstLineNumber + screen.TotalLines - 1, _emulator.Columns)
            : new BufferPoint(screen.FirstLineNumber, -1));
        var match = BufferText.Find(screen, query, from, backwards);
        _searchMatch = match;
        if (match is { } m)
        {
            // Treffer sichtbar machen
            var top = TopLineNumber;
            if (m.Start.Line < top || m.Start.Line >= top + _emulator.Rows)
            {
                var liveTop = screen.FirstLineNumber + screen.Scrollback.Count;
                _scrollOffset = (int)Math.Clamp(liveTop - m.Start.Line + _emulator.Rows / 2, 0, screen.Scrollback.Count);
            }
        }
        InvalidateVisual();
        return match is not null;
    }

    public void ClearSearch()
    {
        _searchMatch = null;
        InvalidateVisual();
    }
}

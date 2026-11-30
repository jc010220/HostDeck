using System.Text;

namespace HostDeck.Terminal;

public enum MouseTracking { None, X10, Normal, ButtonEvent, AnyEvent }
public enum CursorStyle { Block, Underline, Bar }

/// <summary>
/// VT/xterm-Emulation: wertet die Ausgabe des Servers aus und pflegt den Bildschirm. Bewusst NICHT unterstützt
/// (Sicherheit): OSC 52 (Zwischenablage schreiben/lesen), Fenster-Manipulation und -Abfragen (CSI t), Farbabfragen
/// (OSC 4/10/11 mit „?“), DECRQSS/DCS-Abfragen. Antworten gibt es nur mit festen Werten (DA, DSR/Cursorposition).
/// Nicht threadsicher – Aufrufer synchronisiert (die Ansicht ruft <see cref="Feed"/> im UI-Thread).
/// </summary>
public sealed class TerminalEmulator
{
    public const int DefaultScrollback = 10_000;
    private const int MaxParams = 32;
    private const int MaxOscLength = 4096;

    private ScreenBuffer _main;
    private ScreenBuffer _alternate;
    private CellAttributes _attr;
    private bool[] _tabStops;

    // Cursor
    private int _row, _col;
    private bool _pendingWrap;
    private (int Row, int Col, CellAttributes Attr, bool Origin, bool Wrap, int G0, int G1, int Gl) _saved;

    // Zeichensätze: 0 = ASCII, 1 = DEC Spezialgrafik (Linien)
    private readonly int[] _charsets = new int[2];
    private int _gl;

    private int _scrollTop, _scrollBottom;

    // Parser
    private enum State { Ground, Escape, EscapeIntermediate, CsiEntry, CsiParam, CsiIntermediate, CsiIgnore, OscString, StringIgnore }
    private State _state = State.Ground;
    private readonly List<int> _params = [];
    private int _currentParam = -1;
    private bool _hasSubParams;
    private char _prefix;          // ? > = < bei CSI
    private readonly StringBuilder _intermediates = new();
    private readonly StringBuilder _osc = new();
    private bool _stringEscape;    // ESC innerhalb eines Strings gesehen (möglicher ST)
    private char _highSurrogate;
    private string? _lastPrinted;  // für REP (CSI b)

    public TerminalEmulator(int columns = 80, int rows = 24, int scrollback = DefaultScrollback)
    {
        columns = Math.Max(2, columns);
        rows = Math.Max(1, rows);
        _main = new ScreenBuffer(columns, rows, scrollback);
        _alternate = new ScreenBuffer(columns, rows, 0);
        _tabStops = DefaultTabStops(columns);
        _scrollBottom = rows - 1;
        Screen = _main;
    }

    // ---- Zustand für Ansicht und Eingabe --------------------------------------------------------------

    public ScreenBuffer Screen { get; private set; }
    public bool IsAlternateScreen => Screen == _alternate;
    public int Columns => Screen.Columns;
    public int Rows => Screen.Rows;
    public int CursorRow => _row;
    public int CursorColumn => Math.Min(_col, Columns - 1);
    public bool CursorVisible { get; private set; } = true;
    public CursorStyle CursorStyle { get; private set; } = CursorStyle.Block;
    public bool ApplicationCursorKeys { get; private set; }
    public bool ApplicationKeypad { get; private set; }
    public bool BracketedPaste { get; private set; }
    public bool ReverseVideo { get; private set; }
    public MouseTracking MouseTracking { get; private set; }
    public bool SgrMouse { get; private set; }
    public bool AutoWrap { get; private set; } = true;
    public bool InsertMode { get; private set; }
    public bool OriginMode { get; private set; }
    public bool NewLineMode { get; private set; }
    public string Title { get; private set; } = "";

    /// <summary>Antwort an den Server (Geräteattribute, Cursorposition) – Aufrufer sendet sie als Eingabe.</summary>
    public event Action<string>? Reply;
    public event Action? Bell;
    public event Action<string>? TitleChanged;
    /// <summary>Bildschirm hat sich geändert (Ansicht neu zeichnen).</summary>
    public event Action? Changed;
    /// <summary>Zeilen wurden in den Verlauf geschoben (Ansicht hält eine hochgescrollte Position).</summary>
    public event Action<int>? ScrolledIntoHistory;

    // ---- Eingabe -----------------------------------------------------------------------------------

    public void Feed(string data)
    {
        foreach (var ch in data) Process(ch);
        Changed?.Invoke();
    }

    private void Process(char ch)
    {
        // Ersatzpaare zu einem Codepunkt zusammensetzen
        if (char.IsHighSurrogate(ch)) { _highSurrogate = ch; return; }
        int cp = ch;
        if (char.IsLowSurrogate(ch))
        {
            if (_highSurrogate == 0) return;
            cp = char.ConvertToUtf32(_highSurrogate, ch);
            _highSurrogate = '\0';
        }
        else _highSurrogate = '\0';

        // Strings (OSC/DCS …) zuerst: dort zählen nur BEL, ST und Abbruch
        if (_state is State.OscString or State.StringIgnore)
        {
            ProcessString(cp);
            return;
        }

        // C0-Steuerzeichen wirken in jedem Zustand (außer in Strings)
        if (cp < 0x20)
        {
            if (cp == 0x1B) { EnterEscape(); return; }
            if (cp is 0x18 or 0x1A) { _state = State.Ground; return; } // CAN/SUB brechen Sequenzen ab
            Execute(cp);
            return;
        }
        if (cp == 0x7F) return; // DEL wird ignoriert

        // C1-Steuerzeichen (8 Bit) – nur die gängigen, der Rest wird verworfen
        if (cp is >= 0x80 and <= 0x9F)
        {
            switch (cp)
            {
                case 0x9B: EnterCsi(); break;
                case 0x9D: _osc.Clear(); _state = State.OscString; break;
                case 0x90 or 0x98 or 0x9E or 0x9F: _state = State.StringIgnore; break;
                case 0x84: Index(); break;
                case 0x85: CarriageReturn(); Index(); break;
                case 0x88: _tabStops[Math.Min(_col, Columns - 1)] = true; break;
                case 0x8D: ReverseIndex(); break;
                default: _state = State.Ground; break;
            }
            return;
        }

        switch (_state)
        {
            case State.Ground:
                Print(cp);
                break;
            case State.Escape:
                EscapeChar(cp);
                break;
            case State.EscapeIntermediate:
                if (cp is >= 0x20 and <= 0x2F) _intermediates.Append((char)cp);
                else { EscDispatch((char)cp); _state = State.Ground; }
                break;
            case State.CsiEntry:
            case State.CsiParam:
                CsiChar(cp);
                break;
            case State.CsiIntermediate:
                if (cp is >= 0x20 and <= 0x2F) _intermediates.Append((char)cp);
                else if (cp is >= 0x40 and <= 0x7E) { CsiDispatch((char)cp); _state = State.Ground; }
                else _state = State.CsiIgnore;
                break;
            case State.CsiIgnore:
                if (cp is >= 0x40 and <= 0x7E) _state = State.Ground;
                break;
        }
    }

    private void EnterEscape()
    {
        _state = State.Escape;
        _intermediates.Clear();
    }

    private void EnterCsi()
    {
        _state = State.CsiEntry;
        _params.Clear();
        _currentParam = -1;
        _hasSubParams = false;
        _prefix = '\0';
        _intermediates.Clear();
    }

    private void EscapeChar(int cp)
    {
        switch (cp)
        {
            case '[': EnterCsi(); return;
            case ']': _osc.Clear(); _state = State.OscString; return;
            case 'P' or 'X' or '^' or '_': _state = State.StringIgnore; _stringEscape = false; return; // DCS/SOS/PM/APC
        }
        if (cp is >= 0x20 and <= 0x2F)
        {
            _intermediates.Append((char)cp);
            _state = State.EscapeIntermediate;
            return;
        }
        EscDispatch((char)cp);
        _state = State.Ground;
    }

    private void CsiChar(int cp)
    {
        if (cp is >= '0' and <= '9')
        {
            _state = State.CsiParam;
            if (_currentParam < 0) _currentParam = 0;
            _currentParam = Math.Min(_currentParam * 10 + (cp - '0'), 65535);
        }
        else if (cp is ';' or ':')
        {
            _state = State.CsiParam;
            if (cp == ':') _hasSubParams = true;
            PushParam();
        }
        else if (cp is '?' or '>' or '=' or '<')
        {
            if (_state == State.CsiEntry) _prefix = (char)cp;
            else _state = State.CsiIgnore;
        }
        else if (cp is >= 0x20 and <= 0x2F)
        {
            _intermediates.Append((char)cp);
            _state = State.CsiIntermediate;
        }
        else if (cp is >= 0x40 and <= 0x7E)
        {
            CsiDispatch((char)cp);
            _state = State.Ground;
        }
        else _state = State.CsiIgnore;
    }

    private void PushParam()
    {
        if (_params.Count < MaxParams) _params.Add(Math.Max(_currentParam, -1));
        _currentParam = -1;
    }

    private void ProcessString(int cp)
    {
        if (_stringEscape)
        {
            _stringEscape = false;
            if (cp == '\\') { FinishString(); return; }   // ESC \ = ST
            // ESC gefolgt von etwas anderem: String abbrechen und als neue Sequenz behandeln
            var wasOsc = _state == State.OscString;
            _state = State.Ground;
            if (wasOsc) _osc.Clear();
            EnterEscape();
            EscapeChar(cp);
            return;
        }
        switch (cp)
        {
            case 0x07: FinishString(); return;            // BEL beendet OSC (xterm)
            case 0x9C: FinishString(); return;            // ST (8 Bit)
            case 0x1B: _stringEscape = true; return;
            case 0x18 or 0x1A: _osc.Clear(); _state = State.Ground; return;
        }
        if (_state == State.OscString && _osc.Length < MaxOscLength && cp >= 0x20)
            _osc.Append(char.ConvertFromUtf32(cp));
    }

    private void FinishString()
    {
        if (_state == State.OscString) OscDispatch(_osc.ToString());
        _osc.Clear();
        _state = State.Ground;
    }

    // ---- Steuerzeichen und Sequenzen ---------------------------------------------------------------

    private void Execute(int cp)
    {
        switch (cp)
        {
            case 0x07: Bell?.Invoke(); break;
            case 0x08: if (_col > 0) { _col = Math.Min(_col, Columns - 1) - (_pendingWrap ? 0 : 1); if (_col < 0) _col = 0; } _pendingWrap = false; break;
            case 0x09: Tab(1); break;
            case 0x0A or 0x0B or 0x0C: if (NewLineMode) CarriageReturn(); Index(); break;
            case 0x0D: CarriageReturn(); break;
            case 0x0E: _gl = 1; break; // SO
            case 0x0F: _gl = 0; break; // SI
        }
    }

    private void EscDispatch(char final)
    {
        var inter = _intermediates.ToString();
        if (inter.Length > 0)
        {
            if (inter is "(" or ")") _charsets[inter == "(" ? 0 : 1] = final == '0' ? 1 : 0;
            else if (inter == "#" && final == '8') ScreenAlignment();
            return;
        }
        switch (final)
        {
            case '7': SaveCursor(); break;
            case '8': RestoreCursor(); break;
            case 'D': Index(); break;
            case 'E': CarriageReturn(); Index(); break;
            case 'H': _tabStops[Math.Min(_col, Columns - 1)] = true; break;
            case 'M': ReverseIndex(); break;
            case 'c': FullReset(); break;
            case '=': ApplicationKeypad = true; break;
            case '>': ApplicationKeypad = false; break;
            case '\\': break; // einzelnes ST
        }
    }

    private int Param(int index, int fallback)
    {
        var all = AllParams();
        return index < all.Count && all[index] > 0 ? all[index] : fallback;
    }

    private int RawParam(int index) { var all = AllParams(); return index < all.Count ? all[index] : -1; }

    private List<int>? _allParamsCache;
    private List<int> AllParams()
    {
        if (_allParamsCache is not null) return _allParamsCache;
        var list = new List<int>(_params);
        if (_currentParam >= 0 || list.Count > 0) list.Add(_currentParam);
        return _allParamsCache = list;
    }

    private void CsiDispatch(char final)
    {
        _allParamsCache = null;
        try { CsiDispatchCore(final); }
        finally { _allParamsCache = null; }
    }

    private void CsiDispatchCore(char final)
    {
        var inter = _intermediates.ToString();
        if (_prefix == '?') { PrivateMode(final); return; }
        if (_prefix == '>')
        {
            if (final == 'c') Reply?.Invoke("\u001b[>0;10;0c"); // Sekundäre Geräteattribute (fester Wert)
            return;
        }
        if (_prefix != '\0') return;
        if (inter == " " && final == 'q') { SetCursorStyle(Param(0, 1)); return; }
        if (inter == "!" && final == 'p') { SoftReset(); return; }
        if (inter.Length > 0) return;

        var n = Param(0, 1);
        switch (final)
        {
            case '@': InsertChars(n); break;
            case 'A': MoveCursor(_row - n, _col, clampToRegion: true); break;
            case 'B' or 'e': MoveCursor(_row + n, _col, clampToRegion: true); break;
            case 'C' or 'a': MoveCursor(_row, _col + n); break;
            case 'D': MoveCursor(_row, Math.Min(_col, Columns - 1) - n); break;
            case 'E': MoveCursor(_row + n, 0, clampToRegion: true); break;
            case 'F': MoveCursor(_row - n, 0, clampToRegion: true); break;
            case 'G' or '`': MoveCursor(_row, n - 1); break;
            case 'H' or 'f': CursorPosition(Param(0, 1), Param(1, 1)); break;
            case 'I': Tab(n); break;
            case 'J': EraseDisplay(RawParam(0)); break;
            case 'K': EraseLine(RawParam(0)); break;
            case 'L': InsertLines(n); break;
            case 'M': DeleteLines(n); break;
            case 'P': DeleteChars(n); break;
            case 'S': ScrollUp(n); break;
            case 'T': ScrollDown(n); break;
            case 'X': EraseChars(n); break;
            case 'Z': BackTab(n); break;
            case 'b': if (_lastPrinted is not null) for (var i = 0; i < Math.Min(n, Columns * Rows); i++) PrintText(_lastPrinted); break;
            case 'c': if (RawParam(0) <= 0) Reply?.Invoke("\u001b[?1;2c"); break; // VT100 mit erweitertem Zeichensatz
            case 'd': CursorPosition(n, Math.Min(_col, Columns - 1) + 1 - (OriginMode ? 0 : 0), keepColumn: true); break;
            case 'g': ClearTabStop(RawParam(0)); break;
            case 'h': SetMode(true); break;
            case 'l': SetMode(false); break;
            case 'm': SelectGraphicRendition(); break;
            case 'n': DeviceStatus(RawParam(0), privateQuery: false); break;
            case 'r': SetScrollRegion(Param(0, 1), Param(1, Rows)); break;
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;
            // 't' (Fenster-Manipulation/-Berichte) wird bewusst ignoriert
        }
    }

    private void PrivateMode(char final)
    {
        if (final == 'n') { DeviceStatus(RawParam(0), privateQuery: true); return; }
        if (final is not ('h' or 'l')) return;
        var on = final == 'h';
        foreach (var mode in AllParams())
        {
            switch (mode)
            {
                case 1: ApplicationCursorKeys = on; break;
                case 5: ReverseVideo = on; break;
                case 6: OriginMode = on; CursorPosition(1, 1); break;
                case 7: AutoWrap = on; break;
                case 9: MouseTracking = on ? MouseTracking.X10 : MouseTracking.None; break;
                case 25: CursorVisible = on; break;
                case 47 or 1047: SwitchScreen(on, clear: mode == 1047 && !on); break;
                case 1048: if (on) SaveCursor(); else RestoreCursor(); break;
                case 1049:
                    if (on) { SaveCursor(); SwitchScreen(true, clear: true); }
                    else { SwitchScreen(false, clear: false); RestoreCursor(); }
                    break;
                case 1000: MouseTracking = on ? MouseTracking.Normal : MouseTracking.None; break;
                case 1002: MouseTracking = on ? MouseTracking.ButtonEvent : MouseTracking.None; break;
                case 1003: MouseTracking = on ? MouseTracking.AnyEvent : MouseTracking.None; break;
                case 1006: SgrMouse = on; break;
                case 2004: BracketedPaste = on; break;
                // 1004 (Fokus-Ereignisse), 1005/1015 (alte Mauskodierungen), 2026 (synchronisiertes Zeichnen): ignoriert
            }
        }
    }

    private void SetMode(bool on)
    {
        foreach (var mode in AllParams())
        {
            if (mode == 4) InsertMode = on;
            else if (mode == 20) NewLineMode = on;
        }
    }

    private void DeviceStatus(int request, bool privateQuery)
    {
        if (request == 5 && !privateQuery) Reply?.Invoke("\u001b[0n");
        else if (request == 6)
        {
            var row = OriginMode ? _row - _scrollTop + 1 : _row + 1;
            Reply?.Invoke(privateQuery ? $"\u001b[?{row};{CursorColumn + 1}R" : $"\u001b[{row};{CursorColumn + 1}R");
        }
    }

    private void OscDispatch(string text)
    {
        var sep = text.IndexOf(';');
        var command = sep < 0 ? text : text[..sep];
        var value = sep < 0 ? "" : text[(sep + 1)..];
        switch (command)
        {
            case "0" or "2":
                // Titel nur anzeigen; Steuerzeichen entfernen, Länge begrenzen
                var title = new string(value.Where(c => !char.IsControl(c)).Take(256).ToArray());
                if (title == Title) return;
                Title = title;
                TitleChanged?.Invoke(title);
                break;
            // 7 (Arbeitsverzeichnis) wertet Protocols.Ssh aus; 8 (Links) nur Text; 52 (Zwischenablage) und
            // Farbabfragen (4/10/11/12) werden aus Sicherheitsgründen ignoriert.
        }
    }

    private void SelectGraphicRendition()
    {
        var p = AllParams();
        if (p.Count == 0) { _attr = default; return; }
        for (var i = 0; i < p.Count; i++)
        {
            var code = Math.Max(p[i], 0);
            switch (code)
            {
                case 0: _attr = default; break;
                case 1: _attr = _attr.With(CellFlags.Bold, true); break;
                case 2: _attr = _attr.With(CellFlags.Dim, true); break;
                case 3: _attr = _attr.With(CellFlags.Italic, true); break;
                case 4:
                    // 4:0 = kein Unterstrich (Unterparameter), sonst Unterstrich
                    if (_hasSubParams && i + 1 < p.Count && p[i + 1] == 0) { _attr = _attr.With(CellFlags.Underline, false); i++; }
                    else _attr = _attr.With(CellFlags.Underline, true);
                    break;
                case 5 or 6: _attr = _attr.With(CellFlags.Blink, true); break;
                case 7: _attr = _attr.With(CellFlags.Inverse, true); break;
                case 8: _attr = _attr.With(CellFlags.Hidden, true); break;
                case 9: _attr = _attr.With(CellFlags.Strikethrough, true); break;
                case 21: _attr = _attr.With(CellFlags.Underline, true); break;
                case 22: _attr = _attr.With(CellFlags.Bold, false).With(CellFlags.Dim, false); break;
                case 23: _attr = _attr.With(CellFlags.Italic, false); break;
                case 24: _attr = _attr.With(CellFlags.Underline, false); break;
                case 25: _attr = _attr.With(CellFlags.Blink, false); break;
                case 27: _attr = _attr.With(CellFlags.Inverse, false); break;
                case 28: _attr = _attr.With(CellFlags.Hidden, false); break;
                case 29: _attr = _attr.With(CellFlags.Strikethrough, false); break;
                case >= 30 and <= 37: _attr = _attr with { Foreground = TerminalColor.Palette(code - 30) }; break;
                case 38: _attr = _attr with { Foreground = ExtendedColor(p, ref i) ?? _attr.Foreground }; break;
                case 39: _attr = _attr with { Foreground = TerminalColor.Default }; break;
                case >= 40 and <= 47: _attr = _attr with { Background = TerminalColor.Palette(code - 40) }; break;
                case 48: _attr = _attr with { Background = ExtendedColor(p, ref i) ?? _attr.Background }; break;
                case 49: _attr = _attr with { Background = TerminalColor.Default }; break;
                case >= 90 and <= 97: _attr = _attr with { Foreground = TerminalColor.Palette(code - 90 + 8) }; break;
                case >= 100 and <= 107: _attr = _attr with { Background = TerminalColor.Palette(code - 100 + 8) }; break;
            }
        }
    }

    /// <summary>38;5;n bzw. 38;2;r;g;b (auch mit Doppelpunkten; 38:2::r:g:b mit leerem Farbraum).</summary>
    private TerminalColor? ExtendedColor(List<int> p, ref int i)
    {
        if (i + 1 >= p.Count) return null;
        var kind = p[i + 1];
        if (kind == 5 && i + 2 < p.Count)
        {
            var index = Math.Clamp(p[i + 2], 0, 255);
            i += 2;
            return TerminalColor.Palette(index);
        }
        if (kind == 2)
        {
            // Bei Doppelpunkt-Form kann ein (leerer) Farbraum-Parameter folgen: 38:2::r:g:b
            var offset = _hasSubParams && i + 5 < p.Count ? 3 : 2;
            if (i + offset + 2 >= p.Count) { i = p.Count; return null; }
            var color = TerminalColor.Rgb((byte)Math.Clamp(p[i + offset], 0, 255), (byte)Math.Clamp(p[i + offset + 1], 0, 255), (byte)Math.Clamp(p[i + offset + 2], 0, 255));
            i += offset + 2;
            return color;
        }
        return null;
    }

    // ---- Schreiben ---------------------------------------------------------------------------------

    private static readonly string[] DecSpecialGraphics = BuildDecGraphics();

    private static string[] BuildDecGraphics()
    {
        // 0x5F–0x7E im DEC-Spezialzeichensatz (Linien für htop, mc, dialog …)
        const string map = " ◆▒␉␌␍␊°±␤␋┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│≤≥π≠£·";
        var table = new string[map.Length];
        for (var i = 0; i < map.Length; i++) table[i] = map[i].ToString();
        return table;
    }

    private void Print(int cp)
    {
        string text;
        if (_charsets[_gl] == 1 && cp is >= 0x5F and <= 0x7E) text = DecSpecialGraphics[cp - 0x5F];
        else text = cp <= 0xFFFF ? ((char)cp).ToString() : char.ConvertFromUtf32(cp);
        PrintText(text, CharWidth.Of(cp));
    }

    private void PrintText(string text) => PrintText(text, CharWidth.Of(text.EnumerateRunes().FirstOrDefault().Value));

    private void PrintText(string text, int width)
    {
        var lines = Screen.Lines;
        if (width == 0)
        {
            // Kombinierendes Zeichen: an das vorherige Zeichen hängen
            var c = _pendingWrap ? Columns - 1 : _col - 1;
            if (c < 0) return;
            ref var prev = ref lines[_row].Cells[c];
            if (prev.Width == 0 && c > 0) prev = ref lines[_row].Cells[c - 1];
            if (prev.Text is not null && prev.Text.Length < 32) prev.Text += text;
            return;
        }

        if (_pendingWrap)
        {
            if (AutoWrap)
            {
                lines[_row].Wrapped = true;
                CarriageReturn();
                Index();
            }
            _pendingWrap = false;
        }
        if (width == 2 && _col >= Columns - 1)
        {
            if (Columns < 2) return;
            if (AutoWrap)
            {
                lines[_row].Cells[Columns - 1] = Cell.Blank(_attr);
                lines[_row].Wrapped = true;
                CarriageReturn();
                Index();
            }
            else _col = Columns - 2;
        }

        var line = lines[_row];
        if (InsertMode) ShiftRight(line, _col, width);
        ClearWideRemnants(line, _col, width);
        line.Cells[_col] = new Cell { Text = text, Attributes = _attr, Width = (byte)width };
        if (width == 2) line.Cells[_col + 1] = new Cell { Text = null, Attributes = _attr, Width = 0 };
        _lastPrinted = text;

        if (_col + width >= Columns)
        {
            _col = Columns - 1;
            _pendingWrap = true;
        }
        else _col += width;
    }

    /// <summary>Überschreibt man eine Hälfte eines breiten Zeichens, verliert die andere ihren Sinn ⇒ leeren.</summary>
    private void ClearWideRemnants(TerminalLine line, int col, int width)
    {
        var cells = line.Cells;
        if (cells[col].Width == 0 && col > 0) cells[col - 1] = Cell.Blank(cells[col - 1].Attributes);
        var end = col + width - 1;
        if (end < cells.Length && cells[end].Width == 2 && end + 1 < cells.Length) cells[end + 1] = Cell.Blank(cells[end + 1].Attributes);
    }

    private void ShiftRight(TerminalLine line, int col, int count)
    {
        var cells = line.Cells;
        for (var i = cells.Length - 1; i >= col + count; i--) cells[i] = cells[i - count];
        for (var i = col; i < Math.Min(col + count, cells.Length); i++) cells[i] = Cell.Blank(_attr);
    }

    // ---- Cursor ------------------------------------------------------------------------------------

    private void CarriageReturn()
    {
        _col = 0;
        _pendingWrap = false;
    }

    private void MoveCursor(int row, int col, bool clampToRegion = false)
    {
        _pendingWrap = false;
        int top = 0, bottom = Rows - 1;
        if (clampToRegion && _row >= _scrollTop && _row <= _scrollBottom) { top = _scrollTop; bottom = _scrollBottom; }
        _row = Math.Clamp(row, top, bottom);
        _col = Math.Clamp(col, 0, Columns - 1);
    }

    private void CursorPosition(int row, int col, bool keepColumn = false)
    {
        _pendingWrap = false;
        var r = row - 1;
        if (OriginMode) r = Math.Clamp(r + _scrollTop, _scrollTop, _scrollBottom);
        _row = Math.Clamp(r, 0, Rows - 1);
        _col = keepColumn ? Math.Clamp(col - 1, 0, Columns - 1) : Math.Clamp(col - 1, 0, Columns - 1);
    }

    private void SaveCursor() => _saved = (_row, _col, _attr, OriginMode, _pendingWrap, _charsets[0], _charsets[1], _gl);

    private void RestoreCursor()
    {
        (_row, _col, _attr, OriginMode, _pendingWrap, _charsets[0], _charsets[1], _gl) = _saved;
        _row = Math.Clamp(_row, 0, Rows - 1);
        _col = Math.Clamp(_col, 0, Columns - 1);
    }

    private void Tab(int count)
    {
        _pendingWrap = false;
        for (var i = 0; i < count; i++)
        {
            var c = _col + 1;
            while (c < Columns - 1 && !_tabStops[c]) c++;
            _col = Math.Min(c, Columns - 1);
        }
    }

    private void BackTab(int count)
    {
        _pendingWrap = false;
        for (var i = 0; i < count && _col > 0; i++)
        {
            var c = _col - 1;
            while (c > 0 && !_tabStops[c]) c--;
            _col = c;
        }
    }

    private void ClearTabStop(int mode)
    {
        if (mode <= 0) _tabStops[Math.Min(_col, Columns - 1)] = false;
        else if (mode == 3) Array.Clear(_tabStops);
    }

    private static bool[] DefaultTabStops(int columns)
    {
        var stops = new bool[columns];
        for (var i = 8; i < columns; i += 8) stops[i] = true;
        return stops;
    }

    private void SetCursorStyle(int style) => CursorStyle = style switch
    {
        3 or 4 => CursorStyle.Underline,
        5 or 6 => CursorStyle.Bar,
        _ => CursorStyle.Block,
    };

    // ---- Scrollen ----------------------------------------------------------------------------------

    /// <summary>Zeilenvorschub; unten im Scrollbereich wird gescrollt.</summary>
    private void Index()
    {
        _pendingWrap = false;
        if (_row == _scrollBottom) ScrollUp(1);
        else if (_row < Rows - 1) _row++;
    }

    private void ReverseIndex()
    {
        _pendingWrap = false;
        if (_row == _scrollTop) ScrollDown(1);
        else if (_row > 0) _row--;
    }

    private void ScrollUp(int count)
    {
        count = Math.Min(count, _scrollBottom - _scrollTop + 1);
        var lines = Screen.Lines;
        var toHistory = _scrollTop == 0 && Screen.HasScrollback;
        var pushed = 0;
        for (var n = 0; n < count; n++)
        {
            var top = lines[_scrollTop];
            for (var r = _scrollTop; r < _scrollBottom; r++) lines[r] = lines[r + 1];
            if (toHistory) { Screen.PushToScrollback(top); pushed++; lines[_scrollBottom] = new TerminalLine(Columns, _attr with { Flags = CellFlags.None }); }
            else { top.Clear(BlankAttr); lines[_scrollBottom] = top; }
        }
        if (pushed > 0) ScrolledIntoHistory?.Invoke(pushed);
    }

    private void ScrollDown(int count)
    {
        count = Math.Min(count, _scrollBottom - _scrollTop + 1);
        var lines = Screen.Lines;
        for (var n = 0; n < count; n++)
        {
            var bottom = lines[_scrollBottom];
            for (var r = _scrollBottom; r > _scrollTop; r--) lines[r] = lines[r - 1];
            bottom.Clear(BlankAttr);
            lines[_scrollTop] = bottom;
        }
    }

    private void SetScrollRegion(int top, int bottom)
    {
        top = Math.Clamp(top, 1, Rows) - 1;
        bottom = Math.Clamp(bottom, 1, Rows) - 1;
        if (bottom <= top) return;
        _scrollTop = top;
        _scrollBottom = bottom;
        CursorPosition(1, 1);
    }

    /// <summary>Gelöschte Zellen behalten die Hintergrundfarbe (xterm „Background Color Erase“), sonst nichts.</summary>
    private CellAttributes BlankAttr => new(TerminalColor.Default, _attr.Background, _attr.Flags & CellFlags.Inverse);

    // ---- Löschen / Einfügen ------------------------------------------------------------------------

    private void EraseDisplay(int mode)
    {
        var lines = Screen.Lines;
        var col = Math.Min(_col, Columns - 1);
        switch (mode)
        {
            case <= 0:
                lines[_row].Fill(col, Columns, BlankAttr);
                for (var r = _row + 1; r < Rows; r++) lines[r].Clear(BlankAttr);
                break;
            case 1:
                for (var r = 0; r < _row; r++) lines[r].Clear(BlankAttr);
                lines[_row].Fill(0, col + 1, BlankAttr);
                break;
            case 2:
                // Wie xterm/VTE: sichtbaren Inhalt in den Verlauf schieben statt verlieren („clear“ in bash)
                if (Screen.HasScrollback && !IsAlternateScreen)
                {
                    var lastUsed = Rows - 1;
                    while (lastUsed >= 0 && lines[lastUsed].GetText().Length == 0) lastUsed--;
                    for (var r = 0; r <= lastUsed; r++) Screen.PushToScrollback(lines[r].Clone());
                    if (lastUsed >= 0) ScrolledIntoHistory?.Invoke(lastUsed + 1);
                }
                foreach (var line in lines) line.Clear(BlankAttr);
                break;
            case 3:
                Screen.ClearScrollback();
                break;
        }
        _pendingWrap = false;
    }

    private void EraseLine(int mode)
    {
        var line = Screen.Lines[_row];
        var col = Math.Min(_col, Columns - 1);
        switch (mode)
        {
            case <= 0: line.Fill(col, Columns, BlankAttr); line.Wrapped = false; break;
            case 1: line.Fill(0, col + 1, BlankAttr); break;
            case 2: line.Clear(BlankAttr); break;
        }
        _pendingWrap = false;
    }

    private void EraseChars(int count)
    {
        var col = Math.Min(_col, Columns - 1);
        Screen.Lines[_row].Fill(col, col + count, BlankAttr);
        _pendingWrap = false;
    }

    private void InsertChars(int count)
    {
        var col = Math.Min(_col, Columns - 1);
        var cells = Screen.Lines[_row].Cells;
        count = Math.Min(count, Columns - col);
        for (var i = Columns - 1; i >= col + count; i--) cells[i] = cells[i - count];
        for (var i = col; i < col + count; i++) cells[i] = Cell.Blank(BlankAttr);
        _pendingWrap = false;
    }

    private void DeleteChars(int count)
    {
        var col = Math.Min(_col, Columns - 1);
        var cells = Screen.Lines[_row].Cells;
        count = Math.Min(count, Columns - col);
        for (var i = col; i < Columns - count; i++) cells[i] = cells[i + count];
        for (var i = Columns - count; i < Columns; i++) cells[i] = Cell.Blank(BlankAttr);
        _pendingWrap = false;
    }

    private void InsertLines(int count)
    {
        if (_row < _scrollTop || _row > _scrollBottom) return;
        var lines = Screen.Lines;
        count = Math.Min(count, _scrollBottom - _row + 1);
        for (var n = 0; n < count; n++)
        {
            var bottom = lines[_scrollBottom];
            for (var r = _scrollBottom; r > _row; r--) lines[r] = lines[r - 1];
            bottom.Clear(BlankAttr);
            lines[_row] = bottom;
        }
        _col = 0;
        _pendingWrap = false;
    }

    private void DeleteLines(int count)
    {
        if (_row < _scrollTop || _row > _scrollBottom) return;
        var lines = Screen.Lines;
        count = Math.Min(count, _scrollBottom - _row + 1);
        for (var n = 0; n < count; n++)
        {
            var top = lines[_row];
            for (var r = _row; r < _scrollBottom; r++) lines[r] = lines[r + 1];
            top.Clear(BlankAttr);
            lines[_scrollBottom] = top;
        }
        _col = 0;
        _pendingWrap = false;
    }

    private void ScreenAlignment()
    {
        foreach (var line in Screen.Lines)
            for (var i = 0; i < line.Cells.Length; i++) line.Cells[i] = new Cell { Text = "E", Width = 1 };
        _row = _col = 0;
    }

    // ---- Bildschirme, Reset, Größe -----------------------------------------------------------------

    private void SwitchScreen(bool alternate, bool clear)
    {
        var target = alternate ? _alternate : _main;
        if (target == Screen)
        {
            if (clear && alternate) foreach (var line in _alternate.Lines) line.Clear(default);
            return;
        }
        Screen = target;
        if (alternate) foreach (var line in _alternate.Lines) line.Clear(default);
        else if (clear) foreach (var line in _alternate.Lines) line.Clear(default);
        _pendingWrap = false;
    }

    private void SoftReset()
    {
        CursorVisible = true;
        InsertMode = OriginMode = false;
        AutoWrap = true;
        ApplicationCursorKeys = ApplicationKeypad = false;
        _scrollTop = 0;
        _scrollBottom = Rows - 1;
        _attr = default;
        _charsets[0] = _charsets[1] = 0;
        _gl = 0;
        _saved = default;
    }

    public void FullReset()
    {
        SoftReset();
        if (IsAlternateScreen) Screen = _main;
        foreach (var line in _main.Lines) line.Clear(default);
        foreach (var line in _alternate.Lines) line.Clear(default);
        _row = _col = 0;
        _pendingWrap = false;
        BracketedPaste = ReverseVideo = SgrMouse = NewLineMode = false;
        MouseTracking = MouseTracking.None;
        CursorStyle = CursorStyle.Block;
        _tabStops = DefaultTabStops(Columns);
        _state = State.Ground;
        Changed?.Invoke();
    }

    /// <summary>Verlauf leeren (Menü „Clear scrollback“) – die aktuelle Zeile bleibt.</summary>
    public void ClearScrollback()
    {
        _main.ClearScrollback();
        if (!IsAlternateScreen)
        {
            var current = _main.Lines[_row];
            for (var r = 0; r < Rows; r++) if (r != _row) _main.Lines[r].Clear(default);
            if (_row != 0) { _main.Lines[0] = current; _main.Lines[_row] = new TerminalLine(Columns, default); _row = 0; }
        }
        Changed?.Invoke();
    }

    public void Resize(int columns, int rows)
    {
        columns = Math.Max(2, columns);
        rows = Math.Max(1, rows);
        if (columns == Columns && rows == Rows) return;
        var mainCursor = IsAlternateScreen ? _saved.Row : _row;
        var newMainCursor = _main.Resize(columns, rows, mainCursor, default);
        var newAltCursor = _alternate.Resize(columns, rows, IsAlternateScreen ? _row : 0, default);
        if (IsAlternateScreen) { _row = newAltCursor; _saved.Row = Math.Min(newMainCursor, rows - 1); }
        else _row = newMainCursor;
        _col = Math.Min(_col, columns - 1);
        _pendingWrap = false;
        var oldStops = _tabStops;
        _tabStops = DefaultTabStops(columns);
        for (var i = 0; i < Math.Min(oldStops.Length, columns); i++) _tabStops[i] = oldStops[i];
        _scrollTop = 0;
        _scrollBottom = rows - 1;
        Changed?.Invoke();
    }

    // ---- Text für Kopieren/Suchen ------------------------------------------------------------------

    /// <summary>Gesamter Text (Verlauf + Bildschirm), umgebrochene Zeilen zusammengefügt, Leerzeilen am Ende entfernt.</summary>
    public string GetAllText()
    {
        var sb = new StringBuilder();
        var screen = Screen;
        for (var i = 0; i < screen.TotalLines; i++)
        {
            var line = screen.GetLine(i);
            sb.Append(line.GetText(trimEnd: !line.Wrapped));
            if (!line.Wrapped) sb.Append('\n');
        }
        return sb.ToString().TrimEnd('\n', ' ');
    }
}

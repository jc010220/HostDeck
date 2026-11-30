namespace HostDeck.Terminal;

/// <summary>Position im Gesamtbestand: laufende Zeilennummer (stabil, siehe <see cref="ScreenBuffer.FirstLineNumber"/>) und Spalte.</summary>
public readonly record struct BufferPoint(long Line, int Column) : IComparable<BufferPoint>
{
    public int CompareTo(BufferPoint other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
    public static bool operator <(BufferPoint a, BufferPoint b) => a.CompareTo(b) < 0;
    public static bool operator >(BufferPoint a, BufferPoint b) => a.CompareTo(b) > 0;
    public static bool operator <=(BufferPoint a, BufferPoint b) => a.CompareTo(b) <= 0;
    public static bool operator >=(BufferPoint a, BufferPoint b) => a.CompareTo(b) >= 0;
}

/// <summary>Auswahl, Wortgrenzen und Suche über Verlauf + Bildschirm.</summary>
public static class BufferText
{
    /// <summary>Wie im Windows-Terminal (xterm.js wordSeparator): auch an &lt; &gt; | ; = trennen.</summary>
    public const string WordSeparators = " ()[]{}<>'\",`|;=";

    public static TerminalLine? LineAt(ScreenBuffer screen, long lineNumber)
    {
        var index = lineNumber - screen.FirstLineNumber;
        return index >= 0 && index < screen.TotalLines ? screen.GetLine((int)index) : null;
    }

    /// <summary>Text zwischen zwei Positionen (inklusive Ende); umgebrochene Zeilen ohne Zeilenumbruch, sonst \n.</summary>
    public static string GetText(ScreenBuffer screen, BufferPoint start, BufferPoint end)
    {
        if (end < start) (start, end) = (end, start);
        var sb = new System.Text.StringBuilder();
        for (var n = start.Line; n <= end.Line; n++)
        {
            var line = LineAt(screen, n);
            if (line is null) continue;
            var from = n == start.Line ? start.Column : 0;
            var to = n == end.Line ? end.Column + 1 : line.Length;
            var lastLine = n == end.Line;
            sb.Append(line.GetText(from, to, trimEnd: !line.Wrapped || lastLine));
            if (!lastLine && !line.Wrapped) sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Wort unter der Position (Doppelklick). Satzzeichen am Wortende werden nicht mitgenommen („enp10s0f0:“ ⇒
    /// „enp10s0f0“); Doppelpunkte innerhalb bleiben (MAC-Adressen, IPv6, host:port).
    /// </summary>
    public static (BufferPoint Start, BufferPoint End)? WordAt(ScreenBuffer screen, BufferPoint point)
    {
        var line = LineAt(screen, point.Line);
        if (line is null || point.Column < 0 || point.Column >= line.Length) return null;
        bool IsWordChar(int col) => line.Cells[col].Width == 0 || (line.Cells[col].Text is { } t && !WordSeparators.Contains(t[0]) && !char.IsWhiteSpace(t[0]));
        var col0 = point.Column;
        if (line.Cells[col0].Width == 0 && col0 > 0) col0--;
        if (!IsWordChar(col0)) return null;
        var start = col0;
        while (start > 0 && IsWordChar(start - 1)) start--;
        var end = col0;
        while (end < line.Length - 1 && IsWordChar(end + 1)) end++;
        while (end > start && line.Cells[end].Text is { Length: 1 } last && ":.,!?".Contains(last[0])) end--;
        return (new BufferPoint(point.Line, start), new BufferPoint(point.Line, end));
    }

    /// <summary>
    /// Nächster Treffer ab einer Position (vorwärts/rückwärts, ohne Groß-/Kleinschreibung), Suche läuft am Ende herum.
    /// Treffer über automatisch umgebrochene Zeilen hinweg werden nicht gefunden (selten, hält es einfach).
    /// </summary>
    public static (BufferPoint Start, BufferPoint End)? Find(ScreenBuffer screen, string query, BufferPoint from, bool backwards)
    {
        if (string.IsNullOrEmpty(query) || screen.TotalLines == 0) return null;
        var total = screen.TotalLines;
        var first = screen.FirstLineNumber;
        var startIndex = (int)Math.Clamp(from.Line - first, 0, total - 1);
        for (var step = 0; step <= total; step++)
        {
            var index = backwards ? ((startIndex - step) % total + total) % total : (startIndex + step) % total;
            var line = screen.GetLine(index);
            var text = line.GetText(trimEnd: false);
            var map = ColumnMap(line);
            int found;
            if (backwards)
            {
                var limit = step == 0 ? CharIndexForColumn(map, from.Column) - 1 : text.Length - 1;
                found = limit < 0 ? -1 : text.LastIndexOf(query, Math.Min(limit, text.Length - 1), StringComparison.OrdinalIgnoreCase);
                // LastIndexOf findet nur Treffer, die bei limit enden können – Start muss < from sein
            }
            else
            {
                var startChar = step == 0 ? CharIndexForColumn(map, from.Column) + 1 : 0;
                found = startChar > text.Length ? -1 : text.IndexOf(query, Math.Min(startChar, text.Length), StringComparison.OrdinalIgnoreCase);
            }
            if (found >= 0)
            {
                var number = first + index;
                return (new BufferPoint(number, map[found]), new BufferPoint(number, map[found + query.Length - 1]));
            }
        }
        return null;
    }

    /// <summary>Zeichenindex im Zeilentext ⇒ Spalte (breite Zeichen belegen zwei Spalten, kombinierende keine).</summary>
    private static int[] ColumnMap(TerminalLine line)
    {
        var map = new List<int>();
        for (var col = 0; col < line.Length; col++)
        {
            var cell = line.Cells[col];
            if (cell.Width == 0) continue;
            foreach (var _ in cell.Text ?? " ") map.Add(col);
        }
        map.Add(line.Length);
        return map.ToArray();
    }

    private static int CharIndexForColumn(int[] map, int column)
    {
        if (column < 0) return -1; // vor dem Zeilenanfang (Suche ab Anfang)
        for (var i = 0; i < map.Length; i++) if (map[i] >= column) return map[i] == column ? i : Math.Max(0, i - 1);
        return map.Length - 1;
    }
}

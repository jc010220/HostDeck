namespace HostDeck.Terminal;

/// <summary>
/// Ein Bildschirm (Haupt- oder Alternativbildschirm): sichtbare Zeilen + (nur Hauptbildschirm) Verlauf.
/// Zeilen im Verlauf werden mit einer laufenden Nummer adressiert (<see cref="FirstLineNumber"/>), damit Auswahl und
/// Suchtreffer stabil bleiben, auch wenn alte Zeilen am Anfang wegfallen.
/// </summary>
public sealed class ScreenBuffer
{
    private readonly List<TerminalLine> _scrollback = [];
    private readonly int _maxScrollback;

    public ScreenBuffer(int columns, int rows, int maxScrollback)
    {
        Columns = columns;
        Rows = rows;
        _maxScrollback = maxScrollback;
        Lines = new TerminalLine[rows];
        for (var i = 0; i < rows; i++) Lines[i] = new TerminalLine(columns, default);
    }

    public int Columns { get; private set; }
    public int Rows { get; private set; }
    /// <summary>Sichtbare Zeilen (Index = Bildschirmzeile).</summary>
    public TerminalLine[] Lines { get; private set; }
    public IReadOnlyList<TerminalLine> Scrollback => _scrollback;
    public bool HasScrollback => _maxScrollback > 0;

    /// <summary>Laufende Nummer der ältesten noch vorhandenen Verlaufszeile.</summary>
    public long FirstLineNumber { get; private set; }
    /// <summary>Gesamtzahl der Zeilen (Verlauf + Bildschirm).</summary>
    public int TotalLines => _scrollback.Count + Rows;

    /// <summary>Zeile über ihren Index im Gesamtbestand (0 = älteste Verlaufszeile).</summary>
    public TerminalLine GetLine(int index) => index < _scrollback.Count ? _scrollback[index] : Lines[index - _scrollback.Count];

    /// <summary>Oberste Zeile in den Verlauf schieben (beim Scrollen des ganzen Bildschirms).</summary>
    internal void PushToScrollback(TerminalLine line)
    {
        if (_maxScrollback <= 0) return;
        _scrollback.Add(line);
        if (_scrollback.Count > _maxScrollback)
        {
            var drop = _scrollback.Count - _maxScrollback;
            _scrollback.RemoveRange(0, drop);
            FirstLineNumber += drop;
        }
    }

    internal TerminalLine? PopFromScrollback()
    {
        if (_scrollback.Count == 0) return null;
        var line = _scrollback[^1];
        _scrollback.RemoveAt(_scrollback.Count - 1);
        return line;
    }

    public void ClearScrollback()
    {
        FirstLineNumber += _scrollback.Count;
        _scrollback.Clear();
    }

    /// <summary>
    /// Größe ändern (ohne Neuumbruch): Spalten werden abgeschnitten/aufgefüllt. Weniger Zeilen ⇒ oberste Zeilen wandern
    /// in den Verlauf, soweit der Cursor sonst verschwände; mehr Zeilen ⇒ aus dem Verlauf zurückholen.
    /// Liefert die neue Cursorzeile.
    /// </summary>
    internal int Resize(int columns, int rows, int cursorRow, CellAttributes fill)
    {
        foreach (var line in _scrollback) line.Resize(columns, fill);
        var lines = Lines.ToList();
        foreach (var line in lines) line.Resize(columns, fill);

        while (lines.Count > rows)
        {
            // Leere Zeilen unter dem Cursor zuerst entfernen, sonst oben in den Verlauf schieben
            if (lines.Count - 1 > cursorRow && lines[^1].GetText().Length == 0) { lines.RemoveAt(lines.Count - 1); continue; }
            var top = lines[0];
            lines.RemoveAt(0);
            PushToScrollback(top);
            cursorRow--;
        }
        while (lines.Count < rows)
        {
            var back = HasScrollback ? PopFromScrollback() : null;
            if (back is not null) { lines.Insert(0, back); cursorRow++; }
            else lines.Add(new TerminalLine(columns, fill));
        }
        Lines = lines.ToArray();
        Columns = columns;
        Rows = rows;
        return Math.Clamp(cursorRow, 0, rows - 1);
    }
}

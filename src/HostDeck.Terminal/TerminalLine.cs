namespace HostDeck.Terminal;

/// <summary>Eine Zeile: Zellen + ob sie durch automatischen Umbruch in die nächste Zeile weiterläuft.</summary>
public sealed class TerminalLine
{
    public Cell[] Cells;
    /// <summary>Automatisch umgebrochen (gehört logisch mit der nächsten Zeile zusammen – wichtig für Kopieren/Suchen).</summary>
    public bool Wrapped;

    public TerminalLine(int columns, CellAttributes fill)
    {
        Cells = new Cell[columns];
        Clear(fill);
    }

    public int Length => Cells.Length;

    public void Clear(CellAttributes fill)
    {
        for (var i = 0; i < Cells.Length; i++) Cells[i] = Cell.Blank(fill);
        Wrapped = false;
    }

    public void Fill(int from, int to, CellAttributes fill)
    {
        from = Math.Max(0, from);
        to = Math.Min(Cells.Length, to);
        for (var i = from; i < to; i++) Cells[i] = Cell.Blank(fill);
    }

    public void Resize(int columns, CellAttributes fill)
    {
        if (columns == Cells.Length) return;
        var old = Cells;
        Cells = new Cell[columns];
        for (var i = 0; i < columns; i++) Cells[i] = i < old.Length ? old[i] : Cell.Blank(fill);
        // Breites Zeichen am neuen Rand abgeschnitten ⇒ Hälfte entfernen
        if (columns > 0 && Cells[columns - 1].Width == 2) Cells[columns - 1] = Cell.Blank(fill);
    }

    public TerminalLine Clone()
    {
        var copy = new TerminalLine(0, default) { Cells = (Cell[])Cells.Clone(), Wrapped = Wrapped };
        return copy;
    }

    /// <summary>Text der Zeile (ohne Platzhalter breiter Zeichen); <paramref name="trimEnd"/> entfernt Leerzeichen am Ende.</summary>
    public string GetText(int from = 0, int to = int.MaxValue, bool trimEnd = true)
    {
        var sb = new System.Text.StringBuilder();
        to = Math.Min(to, Cells.Length);
        for (var i = Math.Max(0, from); i < to; i++)
            if (Cells[i].Width != 0) sb.Append(Cells[i].Text ?? " ");
        return trimEnd ? sb.ToString().TrimEnd(' ') : sb.ToString();
    }
}

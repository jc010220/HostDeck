namespace HostDeck.Presentation.ViewModels;

/// <summary>
/// Lage der Einfügelinie beim Ziehen im Baum: immer genau in der Mitte zwischen zwei sichtbaren Zeilen – egal ob die
/// Maus über der unteren Hälfte der oberen oder der oberen Hälfte der unteren Zeile steht („dahinter“ und „davor“
/// meinen dieselbe Lücke und sollen gleich aussehen). Ohne Nachbarn (erste/letzte Zeile) bleibt sie am Rand.
/// </summary>
public static class DropLine
{
    /// <summary>
    /// Y-Position der Linie im selben Koordinatensystem wie die Zeilen. <paramref name="row"/> = Zeile unter der Maus,
    /// <paramref name="others"/> = übrige sichtbare Zeilen (Reihenfolge egal; die Zeile selbst darf enthalten sein).
    /// </summary>
    public static double Y(DropPosition position, (double Top, double Bottom) row, IEnumerable<(double Top, double Bottom)> others)
    {
        const double tolerance = 0.5;
        if (position == DropPosition.Before)
        {
            var above = others.Where(o => o.Bottom <= row.Top + tolerance && o != row)
                              .Select(o => (double?)o.Bottom).Max();
            return above is { } bottom && row.Top - bottom < (row.Bottom - row.Top) ? (bottom + row.Top) / 2 : row.Top + 1;
        }
        if (position == DropPosition.After)
        {
            var below = others.Where(o => o.Top >= row.Bottom - tolerance && o != row)
                              .Select(o => (double?)o.Top).Min();
            return below is { } top && top - row.Bottom < (row.Bottom - row.Top) ? (row.Bottom + top) / 2 : row.Bottom - 1;
        }
        return (row.Top + row.Bottom) / 2;
    }
}

using HostDeck.Presentation.ViewModels;

namespace HostDeck.Tests.Presentation;

/// <summary>Einfügelinie beim Ziehen: dieselbe Lücke ergibt dieselbe Linie, immer mittig zwischen zwei Zeilen.</summary>
public sealed class DropLineTests
{
    // Drei Zeilen à 28 px mit 4 px Abstand (wie Kopfzeilen mit Rand im Baum)
    private static readonly (double Top, double Bottom)[] Rows = [(0, 28), (32, 60), (64, 92)];

    [Fact]
    public void After_the_upper_row_and_before_the_lower_row_give_the_same_line_in_the_middle_of_the_gap()
    {
        var after = DropLine.Y(DropPosition.After, Rows[1], Rows);
        var before = DropLine.Y(DropPosition.Before, Rows[2], Rows);
        Assert.Equal(62, after);
        Assert.Equal(after, before);
        Assert.Equal(30, DropLine.Y(DropPosition.Before, Rows[1], Rows));
        Assert.Equal(30, DropLine.Y(DropPosition.After, Rows[0], Rows));
    }

    [Fact]
    public void Without_a_neighbour_the_line_stays_at_the_edge_of_the_row()
    {
        Assert.Equal(1, DropLine.Y(DropPosition.Before, Rows[0], Rows));
        Assert.Equal(91, DropLine.Y(DropPosition.After, Rows[2], Rows));
        // weit entfernte „Nachbarn“ (z. B. außerhalb des sichtbaren Bereichs) zählen nicht
        Assert.Equal(91, DropLine.Y(DropPosition.After, Rows[2], [.. Rows, (400, 428)]));
    }

    [Fact]
    public void Into_marks_the_middle_of_the_row_and_the_order_of_rows_does_not_matter()
    {
        Assert.Equal(46, DropLine.Y(DropPosition.Into, Rows[1], Rows));
        Assert.Equal(62, DropLine.Y(DropPosition.After, Rows[1], Rows.Reverse()));
    }
}

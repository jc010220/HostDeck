using HostDeck.Presentation.Terminal;

namespace HostDeck.Tests.Presentation;

/// <summary>
/// Einfügen nach einem einzelnen ^V (bash „quoted-insert“): Sonst nimmt die Shell das ESC von ESC[200~ wörtlich und zeigt
/// „^[[200~text~“ (gemeldet unter Windows; Linux hat denselben Weg).
/// </summary>
public class QuotedInsertPasteTests
{
    private const string Start = "\u001b[200~", End = "\u001b[201~";

    [Theory]
    [InlineData("", false)]
    [InlineData("\u0016", true)]
    [InlineData("\u0016\u0016", false)]           // ^V^V = wörtliches ^V, nichts mehr offen
    [InlineData("\u0016\u0016\u0016", true)]
    [InlineData("\u0016a", false)]
    [InlineData("a\u0016", true)]
    [InlineData("ls\r", false)]
    public void Pending_state_follows_what_was_sent(string sent, bool pending) =>
        Assert.Equal(pending, PastePolicy.QuotedInsertPendingAfter(false, sent));

    [Fact]
    public void Pending_state_is_cleared_by_the_next_character()
    {
        Assert.False(PastePolicy.QuotedInsertPendingAfter(true, "x"));
        Assert.False(PastePolicy.QuotedInsertPendingAfter(true, "\u0016"));   // das zweite ^V wird selbst wörtlich genommen
        Assert.True(PastePolicy.QuotedInsertPendingAfter(true, ""));
    }

    [Fact]
    public void After_a_pending_ctrl_v_the_first_character_goes_ahead_without_brackets()
    {
        Assert.Equal("d" + Start + "ocker logs web" + End,
            PastePolicy.ToTerminalInput("docker logs web", bracketedPaste: true, quotedInsertPending: true));
        // ohne offenes ^V unverändert
        Assert.Equal(Start + "docker logs web" + End, PastePolicy.ToTerminalInput("docker logs web", bracketedPaste: true));
        // ohne Bracketed-Paste-Modus ohnehin nichts eingerahmt
        Assert.Equal("docker logs web", PastePolicy.ToTerminalInput("docker logs web", bracketedPaste: false, quotedInsertPending: true));
    }

    [Fact]
    public void The_split_keeps_surrogate_pairs_and_single_characters_whole()
    {
        Assert.Equal(("😀", "x"), PastePolicy.SplitAfterQuotedInsert("😀x", true));
        Assert.Equal("x", PastePolicy.ToTerminalInput("x", bracketedPaste: true, quotedInsertPending: true));
        Assert.Equal(("", ""), PastePolicy.SplitAfterQuotedInsert("", true));
        Assert.Equal(("", "abc"), PastePolicy.SplitAfterQuotedInsert("abc", false));
    }

    [Fact]
    public void Line_breaks_after_the_first_character_stay_inside_the_brackets()
    {
        Assert.Equal("a" + Start + "\rb" + End, PastePolicy.ToTerminalInput("a\r\nb", bracketedPaste: true, quotedInsertPending: true));
    }
}

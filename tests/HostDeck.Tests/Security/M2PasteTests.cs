using HostDeck.Presentation.Terminal;

namespace HostDeck.Tests.Security;

/// <summary>HD-08: Ein Zeilenumbruch am Ende führt in Multi-Exec sofort auf allen Sitzungen aus ⇒ immer bestätigen.</summary>
public sealed class M2PasteTests
{
    [Theory]
    [InlineData("reboot\n")]
    [InlineData("reboot\r\n")]
    [InlineData("reboot\r")]
    [InlineData("reboot\n\n\n")]
    public void HD08_trailing_line_break_in_multi_exec_always_asks(string clipboard)
    {
        var d = PastePolicy.Prepare(clipboard, multiExecActive: true, confirmMultiLine: false);
        Assert.True(d.NeedsConfirmation);
        Assert.True(d.Forced);                                  // „Nicht mehr fragen“ wird nicht angeboten
        Assert.Contains("executed immediately", PastePolicy.DialogIntro(d, multiExecActive: true));
        Assert.Contains("ALL sessions", PastePolicy.DialogIntro(d, multiExecActive: true));
    }

    [Fact]
    public void HD08_unicode_line_separator_counts_as_line_break()
    {
        var d = PastePolicy.Prepare("reboot" + (char)0x2028, multiExecActive: true, confirmMultiLine: false);
        Assert.True(d.NeedsConfirmation);
    }

    [Fact]
    public void HD08_single_line_without_line_break_in_multi_exec_is_pasted_directly()
    {
        var d = PastePolicy.Prepare("uptime", multiExecActive: true, confirmMultiLine: true);
        Assert.False(d.NeedsConfirmation);
        Assert.Equal("uptime", d.Text);
    }

    [Fact]
    public void HD08_single_session_behaviour_is_unchanged()
    {
        Assert.False(PastePolicy.Prepare("ls\n", multiExecActive: false, confirmMultiLine: true).NeedsConfirmation);
        Assert.True(PastePolicy.Prepare("a\nb", multiExecActive: false, confirmMultiLine: true).NeedsConfirmation);
    }
}

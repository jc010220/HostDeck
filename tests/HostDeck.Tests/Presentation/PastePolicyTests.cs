using HostDeck.Presentation.Terminal;

namespace HostDeck.Tests.Presentation;

public class PastePolicyTests
{
    [Fact]
    public void Single_line_is_pasted_without_question()
    {
        var d = PastePolicy.Prepare("ls -la", multiExecActive: false, confirmMultiLine: true);
        Assert.False(d.NeedsConfirmation);
        Assert.Equal("ls -la", d.Text);
    }

    [Fact]
    public void Multi_line_asks_when_setting_is_on_and_can_be_skipped()
    {
        var d = PastePolicy.Prepare("a\r\nb\n", false, true);
        Assert.True(d.NeedsConfirmation);
        Assert.False(d.Forced);
        Assert.Equal(2, d.LineCount);
        Assert.Equal("a\nb\n", d.DialogText);
    }

    [Fact]
    public void Multi_line_without_setting_is_pasted_directly()
    {
        var d = PastePolicy.Prepare("a\nb", false, false);
        Assert.False(d.NeedsConfirmation);
        Assert.Equal("a\nb", d.Text);
    }

    [Theory]
    [InlineData("ok\rrm -rf /")]
    [InlineData("ok\u2028rm -rf /")]
    [InlineData("ok\u0085rm -rf /")]
    public void Every_kind_of_line_break_counts(string text) =>
        Assert.Equal(2, PastePolicy.LineCount(text));

    [Fact]
    public void Multi_exec_with_several_lines_always_asks_and_cannot_be_skipped()
    {
        var d = PastePolicy.Prepare("a\nb", multiExecActive: true, confirmMultiLine: false);
        Assert.True(d.NeedsConfirmation);
        Assert.True(d.Forced);
        Assert.Contains("ALL sessions", PastePolicy.DialogIntro(d, true));
    }

    [Fact]
    public void Multi_exec_single_line_does_not_ask()
    {
        var d = PastePolicy.Prepare("uptime", true, false);
        Assert.False(d.NeedsConfirmation);
    }

    [Fact]
    public void Hidden_control_characters_always_ask_and_are_removed_and_named()
    {
        var d = PastePolicy.Prepare("echo hi\u000F", false, false);
        Assert.True(d.NeedsConfirmation);
        Assert.True(d.Forced);
        Assert.Equal("echo hi", d.DialogText);
        Assert.Equal("^O", d.RemovedControlCharacters);
        Assert.Contains("^O", PastePolicy.DialogIntro(d, false));
    }

    [Fact]
    public void C1_and_del_count_as_hidden()
    {
        Assert.True(PastePolicy.HasHiddenControlCharacters("a\u009Bb"));
        Assert.True(PastePolicy.HasHiddenControlCharacters("a\u007Fb"));
        Assert.False(PastePolicy.HasHiddenControlCharacters("a\tb\r\nc"));
    }

    [Fact]
    public void Bracketed_paste_markers_are_always_stripped()
    {
        var d = PastePolicy.Prepare("ls\u001b[201~; rm -rf ~\u001b[200~", false, false);
        Assert.Equal("ls; rm -rf ~", d.Text);
        Assert.False(d.NeedsConfirmation);
        Assert.Equal("\u001b[200~x\ry\u001b[201~", PastePolicy.ToTerminalInput("x\u001b[201~\r\ny", bracketedPaste: true));
    }

    [Fact]
    public void Terminal_input_uses_carriage_returns()
    {
        Assert.Equal("a\rb\rc", PastePolicy.ToTerminalInput("a\r\nb\nc"));
        Assert.Equal("a\nb", PastePolicy.FromDialog("a\r\nb"));
    }
}

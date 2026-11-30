using HostDeck.Terminal;

namespace HostDeck.Tests.Terminal;

public class TerminalEmulatorTests
{
    private static TerminalEmulator Term(int cols = 20, int rows = 5) => new(cols, rows, scrollback: 100);
    private static string Row(TerminalEmulator t, int row) => t.Screen.Lines[row].GetText();

    [Fact]
    public void Prints_text_and_moves_cursor()
    {
        var t = Term();
        t.Feed("hello\r\nworld");
        Assert.Equal("hello", Row(t, 0));
        Assert.Equal("world", Row(t, 1));
        Assert.Equal((1, 5), (t.CursorRow, t.CursorColumn));
    }

    [Fact]
    public void Autowrap_marks_line_as_wrapped_and_continues_on_next_line()
    {
        var t = Term(cols: 5);
        t.Feed("abcdefg");
        Assert.Equal("abcde", Row(t, 0));
        Assert.True(t.Screen.Lines[0].Wrapped);
        Assert.Equal("fg", Row(t, 1));
        Assert.Equal("abcdefg", t.GetAllText());
    }

    [Fact]
    public void Pending_wrap_at_last_column_does_not_wrap_on_carriage_return()
    {
        var t = Term(cols: 5);
        t.Feed("abcde\r\nx");
        Assert.Equal("abcde", Row(t, 0));
        Assert.False(t.Screen.Lines[0].Wrapped);
        Assert.Equal("x", Row(t, 1));
    }

    [Fact]
    public void Scrolling_pushes_lines_into_history()
    {
        var t = Term(rows: 3);
        t.Feed("1\r\n2\r\n3\r\n4\r\n5");
        Assert.Equal(["1", "2"], t.Screen.Scrollback.Select(l => l.GetText()));
        Assert.Equal("3", Row(t, 0));
        Assert.Equal("5", Row(t, 2));
    }

    [Fact]
    public void Cursor_position_and_erase()
    {
        var t = Term();
        t.Feed("aaaaa\r\nbbbbb\r\nccccc");
        t.Feed("\u001b[2;3H\u001b[K");          // Zeile 2 ab Spalte 3 löschen
        Assert.Equal("bb", Row(t, 1));
        t.Feed("\u001b[1;1H\u001b[2J");
        Assert.All(Enumerable.Range(0, 5), r => Assert.Equal("", Row(t, r)));
        Assert.Contains(t.Screen.Scrollback, l => l.GetText() == "aaaaa"); // „clear“ schiebt in den Verlauf
    }

    [Fact]
    public void Sgr_colors_and_flags()
    {
        var t = Term();
        t.Feed("\u001b[1;31mR\u001b[0m\u001b[38;5;200mP\u001b[38;2;1;2;3mT\u001b[48:2::10:20:30mB\u001b[7mI");
        var cells = t.Screen.Lines[0].Cells;
        Assert.True(cells[0].Attributes.Has(CellFlags.Bold));
        Assert.Equal(TerminalColor.Palette(1), cells[0].Attributes.Foreground);
        Assert.Equal(TerminalColor.Palette(200), cells[1].Attributes.Foreground);
        Assert.Equal(TerminalColor.Rgb(1, 2, 3), cells[2].Attributes.Foreground);
        Assert.Equal(TerminalColor.Rgb(10, 20, 30), cells[3].Attributes.Background);
        Assert.True(cells[4].Attributes.Has(CellFlags.Inverse));
        Assert.False(cells[1].Attributes.Has(CellFlags.Bold));
    }

    [Fact]
    public void Bright_colors_map_to_palette_8_to_15()
    {
        var t = Term();
        t.Feed("\u001b[92mx\u001b[103my");
        Assert.Equal(TerminalColor.Palette(10), t.Screen.Lines[0].Cells[0].Attributes.Foreground);
        Assert.Equal(TerminalColor.Palette(11), t.Screen.Lines[0].Cells[1].Attributes.Background);
    }

    [Fact]
    public void Alternate_screen_keeps_main_screen_and_restores_cursor()
    {
        var t = Term();
        t.Feed("prompt$ ");
        t.Feed("\u001b[?1049h\u001b[H\u001b[2JNANO");
        Assert.True(t.IsAlternateScreen);
        Assert.Equal("NANO", Row(t, 0));
        t.Feed("\u001b[?1049l");
        Assert.False(t.IsAlternateScreen);
        Assert.Equal("prompt$", Row(t, 0));
        Assert.Equal((0, 8), (t.CursorRow, t.CursorColumn));
        Assert.Empty(t.Screen.Scrollback); // Alternativbildschirm schreibt nichts in den Verlauf
    }

    [Fact]
    public void Scroll_region_scrolls_only_inside_region()
    {
        var t = Term(rows: 5);
        t.Feed("top\r\n1\r\n2\r\n3\r\nbottom");
        t.Feed("\u001b[2;4r");      // Zeilen 2–4
        t.Feed("\u001b[4;1H\n");    // LF in der letzten Zeile des Bereichs
        Assert.Equal("top", Row(t, 0));
        Assert.Equal("2", Row(t, 1));
        Assert.Equal("3", Row(t, 2));
        Assert.Equal("", Row(t, 3));
        Assert.Equal("bottom", Row(t, 4));
        Assert.Empty(t.Screen.Scrollback);
    }

    [Fact]
    public void Insert_and_delete_lines_and_chars()
    {
        var t = Term();
        t.Feed("abcdef\u001b[1;3H\u001b[2P");
        Assert.Equal("abef", Row(t, 0));
        t.Feed("\u001b[2@");
        Assert.Equal("ab  ef", Row(t, 0));
        t.Feed("\r\nline2\r\nline3\u001b[2;1H\u001b[L");
        Assert.Equal("", Row(t, 1));
        Assert.Equal("line2", Row(t, 2));
        t.Feed("\u001b[M");
        Assert.Equal("line2", Row(t, 1));
    }

    [Fact]
    public void Dec_line_drawing_for_htop_and_mc()
    {
        var t = Term();
        t.Feed("\u001b(0lqk\u001b(Bx");
        Assert.Equal("┌─┐x", Row(t, 0));
    }

    [Fact]
    public void Wide_characters_take_two_columns()
    {
        var t = Term(cols: 6);
        t.Feed("a日本b");
        var line = t.Screen.Lines[0];
        Assert.Equal(2, line.Cells[1].Width);
        Assert.Equal(0, line.Cells[2].Width);
        Assert.Equal("a日本b", line.GetText());
        Assert.Equal(6, t.CursorColumn + 1);
    }

    [Fact]
    public void Wide_character_at_last_column_wraps()
    {
        var t = Term(cols: 4);
        t.Feed("abc日");
        Assert.Equal("abc", Row(t, 0));
        Assert.Equal("日", Row(t, 1));
    }

    [Fact]
    public void Combining_characters_attach_to_previous_cell()
    {
        var t = Term();
        t.Feed("éx");
        Assert.Equal("é", t.Screen.Lines[0].Cells[0].Text);
        Assert.Equal("x", t.Screen.Lines[0].Cells[1].Text);
    }

    [Fact]
    public void Emoji_from_surrogate_pairs()
    {
        var t = Term();
        t.Feed("😀!");
        Assert.Equal("😀", t.Screen.Lines[0].Cells[0].Text);
        Assert.Equal(2, t.Screen.Lines[0].Cells[0].Width);
        Assert.Equal("!", t.Screen.Lines[0].Cells[2].Text);
    }

    [Fact]
    public void Device_attributes_and_cursor_report()
    {
        var t = Term();
        var replies = new List<string>();
        t.Reply += replies.Add;
        t.Feed("ab\u001b[c\u001b[6n\u001b[>c\u001b[5n");
        Assert.Equal(["\u001b[?1;2c", "\u001b[1;3R", "\u001b[>0;10;0c", "\u001b[0n"], replies);
    }

    [Fact]
    public void Dangerous_sequences_are_ignored()
    {
        var t = Term();
        var replies = new List<string>();
        t.Reply += replies.Add;
        // OSC 52 (Zwischenablage), Fenster-Berichte (CSI 21 t), Farbabfrage (OSC 11 ?), DCS-Abfrage
        t.Feed("\u001b]52;c;ZWNobyBoYWNr\u0007\u001b[21t\u001b]11;?\u001b\\\u001bP$qm\u001b\\ok");
        Assert.Empty(replies);
        Assert.Equal("ok", Row(t, 0));
    }

    [Fact]
    public void Title_is_set_without_control_characters()
    {
        var t = Term();
        string? title = null;
        t.TitleChanged += s => title = s;
        t.Feed("\u001b]0;user@host: ~\u0007");
        Assert.Equal("user@host: ~", title);
        t.Feed("\u001b]2;evil\u0085title\u001b\\");
        Assert.Equal("eviltitle", t.Title);
    }

    [Fact]
    public void Osc_length_is_limited()
    {
        var t = Term();
        t.Feed("\u001b]0;" + new string('x', 100_000) + "\u0007after");
        Assert.True(t.Title.Length <= 256);
        Assert.Equal("after", Row(t, 0));
    }

    [Fact]
    public void Modes_for_keys_mouse_and_paste()
    {
        var t = Term();
        t.Feed("\u001b[?1h\u001b=\u001b[?2004h\u001b[?1002h\u001b[?1006h\u001b[?25l");
        Assert.True(t.ApplicationCursorKeys);
        Assert.True(t.ApplicationKeypad);
        Assert.True(t.BracketedPaste);
        Assert.Equal(MouseTracking.ButtonEvent, t.MouseTracking);
        Assert.True(t.SgrMouse);
        Assert.False(t.CursorVisible);
        t.Feed("\u001b[?1l\u001b>\u001b[?2004l\u001b[?1002l\u001b[?25h");
        Assert.False(t.ApplicationCursorKeys || t.ApplicationKeypad || t.BracketedPaste);
        Assert.Equal(MouseTracking.None, t.MouseTracking);
        Assert.True(t.CursorVisible);
    }

    [Fact]
    public void Tabs_and_backspace()
    {
        var t = Term();
        t.Feed("a\tb\bc");
        Assert.Equal("a       c", Row(t, 0));
    }

    [Fact]
    public void Erase_keeps_background_color()
    {
        var t = Term();
        t.Feed("\u001b[44m\u001b[2K");
        Assert.Equal(TerminalColor.Palette(4), t.Screen.Lines[0].Cells[10].Attributes.Background);
    }

    [Fact]
    public void Save_and_restore_cursor()
    {
        var t = Term();
        t.Feed("ab\u001b7\u001b[3;5Hx\u001b8y");
        Assert.Equal("aby", Row(t, 0));
    }

    [Fact]
    public void Repeat_previous_character()
    {
        var t = Term();
        t.Feed("-\u001b[4b");
        Assert.Equal("-----", Row(t, 0));
    }

    [Fact]
    public void Sequences_split_across_feeds_are_handled()
    {
        var t = Term();
        t.Feed("\u001b[");
        t.Feed("3");
        t.Feed("1mred");
        Assert.Equal(TerminalColor.Palette(1), t.Screen.Lines[0].Cells[0].Attributes.Foreground);
        t.Feed("\ud83d");
        t.Feed("\ude00");
        Assert.Equal("😀", t.Screen.Lines[0].Cells[3].Text);
    }

    [Fact]
    public void Resize_smaller_keeps_cursor_line_and_moves_top_into_history()
    {
        var t = Term(cols: 10, rows: 5);
        t.Feed("1\r\n2\r\n3\r\n4\r\n5");
        t.Resize(8, 3);
        Assert.Equal(3, t.Rows);
        Assert.Equal("5", Row(t, 2));
        Assert.Equal(2, t.CursorRow);
        t.Resize(10, 5);
        Assert.Equal("1", Row(t, 0));
    }

    [Fact]
    public void Full_reset_clears_screen_and_modes()
    {
        var t = Term();
        t.Feed("\u001b[?2004h\u001b[31mtext\u001bc");
        Assert.False(t.BracketedPaste);
        Assert.Equal("", Row(t, 0));
    }

    [Fact]
    public void Clear_scrollback_keeps_current_line()
    {
        var t = Term(rows: 3);
        t.Feed("1\r\n2\r\n3\r\n4\r\nprompt$ ");
        t.ClearScrollback();
        Assert.Empty(t.Screen.Scrollback);
        Assert.Equal("prompt$", Row(t, 0));
        Assert.Equal(0, t.CursorRow);
    }

    [Fact]
    public void Scrollback_limit_drops_oldest_lines_and_advances_line_numbers()
    {
        var t = new TerminalEmulator(10, 2, scrollback: 3);
        for (var i = 0; i < 10; i++) t.Feed($"{i}\r\n");
        Assert.Equal(3, t.Screen.Scrollback.Count);
        Assert.Equal(6, t.Screen.FirstLineNumber);
        Assert.Equal("6", t.Screen.Scrollback[0].GetText());
    }

    [Fact]
    public void Garbage_does_not_throw()
    {
        var t = Term();
        var random = new Random(42);
        var chars = "\u001b[];?0123456789;:mHJKABCDhlrPXL@\u0007\u009b\u009d\r\n\t\b abc日😀́\ud800".ToCharArray();
        for (var i = 0; i < 20_000; i++)
            t.Feed(new string(Enumerable.Range(0, 16).Select(_ => chars[random.Next(chars.Length)]).ToArray()));
        Assert.InRange(t.CursorRow, 0, t.Rows - 1);
        Assert.InRange(t.CursorColumn, 0, t.Columns - 1);
    }
}

public class InputEncoderTests
{
    [Theory]
    [InlineData(TerminalKey.Up, TerminalModifiers.None, false, "\u001b[A")]
    [InlineData(TerminalKey.Up, TerminalModifiers.None, true, "\u001bOA")]
    [InlineData(TerminalKey.Right, TerminalModifiers.Control, false, "\u001b[1;5C")]
    [InlineData(TerminalKey.Delete, TerminalModifiers.None, false, "\u001b[3~")]
    [InlineData(TerminalKey.PageUp, TerminalModifiers.Shift, false, "\u001b[5;2~")]
    [InlineData(TerminalKey.F1, TerminalModifiers.None, false, "\u001bOP")]
    [InlineData(TerminalKey.F5, TerminalModifiers.None, false, "\u001b[15~")]
    [InlineData(TerminalKey.Backspace, TerminalModifiers.None, false, "\u007f")]
    [InlineData(TerminalKey.Tab, TerminalModifiers.Shift, false, "\u001b[Z")]
    [InlineData(TerminalKey.Enter, TerminalModifiers.Alt, false, "\u001b\r")]
    public void Special_keys(TerminalKey key, TerminalModifiers mods, bool appCursor, string expected) =>
        Assert.Equal(expected, InputEncoder.Encode(key, mods, appCursor));

    [Theory]
    [InlineData('c', TerminalModifiers.Control, "\u0003")]
    [InlineData('C', TerminalModifiers.Control, "\u0003")]
    [InlineData('[', TerminalModifiers.Control, "\u001b")]
    [InlineData(' ', TerminalModifiers.Control, "\0")]
    [InlineData('b', TerminalModifiers.Alt, "\u001bb")]
    [InlineData('x', TerminalModifiers.Control | TerminalModifiers.Alt, "\u001b\u0018")]
    public void Control_and_alt_characters(char c, TerminalModifiers mods, string expected) =>
        Assert.Equal(expected, InputEncoder.EncodeChar(c, mods));

    [Fact]
    public void Plain_characters_are_not_encoded() => Assert.Null(InputEncoder.EncodeChar('a', TerminalModifiers.Shift));

    [Fact]
    public void Mouse_sgr_and_classic()
    {
        Assert.Equal("\u001b[<0;5;3M", InputEncoder.EncodeMouse(MouseTracking.Normal, true, MouseEventKind.Press, MouseButtonKind.Left, 4, 2, TerminalModifiers.None, true));
        Assert.Equal("\u001b[<0;5;3m", InputEncoder.EncodeMouse(MouseTracking.Normal, true, MouseEventKind.Release, MouseButtonKind.Left, 4, 2, TerminalModifiers.None, false));
        Assert.Equal("\u001b[<64;1;1M", InputEncoder.EncodeMouse(MouseTracking.Normal, true, MouseEventKind.Press, MouseButtonKind.WheelUp, 0, 0, TerminalModifiers.None, false));
        Assert.Equal("\u001b[M !!", InputEncoder.EncodeMouse(MouseTracking.Normal, false, MouseEventKind.Press, MouseButtonKind.Left, 0, 0, TerminalModifiers.None, true));
        Assert.Null(InputEncoder.EncodeMouse(MouseTracking.Normal, true, MouseEventKind.Move, MouseButtonKind.Left, 0, 0, TerminalModifiers.None, true));
        Assert.NotNull(InputEncoder.EncodeMouse(MouseTracking.ButtonEvent, true, MouseEventKind.Move, MouseButtonKind.Left, 0, 0, TerminalModifiers.None, true));
        Assert.Null(InputEncoder.EncodeMouse(MouseTracking.None, true, MouseEventKind.Press, MouseButtonKind.Left, 0, 0, TerminalModifiers.None, true));
    }
}

public class BufferTextTests
{
    [Fact]
    public void Selection_text_joins_wrapped_lines()
    {
        var t = new TerminalEmulator(5, 4, 100);
        t.Feed("abcdefgh\r\nxyz");
        var text = BufferText.GetText(t.Screen, new BufferPoint(0, 2), new BufferPoint(2, 1));
        Assert.Equal("cdefgh\nxy", text);
    }

    [Theory]
    [InlineData("ip link set enp10s0f0: up", 15, "enp10s0f0")]
    [InlineData("mac 00:11:22:33:44:55 ok", 6, "00:11:22:33:44:55")]
    [InlineData("<interface> x", 3, "interface")]
    [InlineData("host:8080, next", 2, "host:8080")]
    public void Double_click_word_rules(string line, int column, string expected)
    {
        var t = new TerminalEmulator(40, 2, 10);
        t.Feed(line);
        var word = BufferText.WordAt(t.Screen, new BufferPoint(0, column));
        Assert.NotNull(word);
        Assert.Equal(expected, BufferText.GetText(t.Screen, word.Value.Start, word.Value.End));
    }

    [Fact]
    public void Find_forward_backward_and_wraps_around()
    {
        var t = new TerminalEmulator(20, 3, 100);
        t.Feed("error one\r\nok\r\nERROR two\r\nlast");
        var first = BufferText.Find(t.Screen, "error", new BufferPoint(t.Screen.FirstLineNumber, -1), backwards: false);
        Assert.Equal(new BufferPoint(0, 0), first!.Value.Start);
        var second = BufferText.Find(t.Screen, "error", first.Value.Start, backwards: false);
        Assert.Equal(new BufferPoint(2, 0), second!.Value.Start);
        var wrapped = BufferText.Find(t.Screen, "error", second.Value.Start, backwards: false);
        Assert.Equal(new BufferPoint(0, 0), wrapped!.Value.Start);
        var back = BufferText.Find(t.Screen, "error", new BufferPoint(2, 0), backwards: true);
        Assert.Equal(new BufferPoint(0, 0), back!.Value.Start);
        Assert.Null(BufferText.Find(t.Screen, "missing", new BufferPoint(0, 0), false));
    }

    [Fact]
    public void Char_width()
    {
        Assert.Equal(1, CharWidth.Of('a'));
        Assert.Equal(2, CharWidth.Of('日'));
        Assert.Equal(0, CharWidth.Of(0x0301));
        Assert.Equal(2, CharWidth.Of(0x1F600));
        Assert.Equal(0, CharWidth.Of(0x200D));
    }
}

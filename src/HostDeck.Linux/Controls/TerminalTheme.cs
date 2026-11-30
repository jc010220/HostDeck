using Avalonia.Media;
using HostDeck.Terminal;

namespace HostDeck.Linux.Controls;

/// <summary>Farben wie im Windows-Terminal von HostDeck (terminal.js): dunkel und hell, Auswahl in GNOME-Blau.</summary>
public sealed class TerminalTheme
{
    public required Color Background { get; init; }
    public required Color Foreground { get; init; }
    public required Color Cursor { get; init; }
    public Color SelectionBackground { get; init; } = Color.Parse("#3584e4");
    public Color SelectionForeground { get; init; } = Colors.White;
    public Color SearchMatch { get; init; } = Color.Parse("#f7b500");
    public required Color[] Ansi { get; init; }

    public static readonly TerminalTheme Dark = new()
    {
        Background = Color.Parse("#1e1e1e"), Foreground = Color.Parse("#d4d4d4"), Cursor = Color.Parse("#aeafad"),
        Ansi =
        [
            Color.Parse("#000000"), Color.Parse("#cd3131"), Color.Parse("#0dbc79"), Color.Parse("#e5e510"),
            Color.Parse("#2472c8"), Color.Parse("#bc3fbc"), Color.Parse("#11a8cd"), Color.Parse("#e5e5e5"),
            Color.Parse("#666666"), Color.Parse("#f14c4c"), Color.Parse("#23d18b"), Color.Parse("#f5f543"),
            Color.Parse("#3b8eea"), Color.Parse("#d670d6"), Color.Parse("#29b8db"), Color.Parse("#e5e5e5"),
        ],
    };

    public static readonly TerminalTheme Light = new()
    {
        Background = Color.Parse("#fbfbfb"), Foreground = Color.Parse("#1e1e1e"), Cursor = Color.Parse("#1e1e1e"),
        Ansi =
        [
            Color.Parse("#000000"), Color.Parse("#cd3131"), Color.Parse("#107c10"), Color.Parse("#946c00"),
            Color.Parse("#0451a5"), Color.Parse("#bc05bc"), Color.Parse("#0598bc"), Color.Parse("#555555"),
            Color.Parse("#666666"), Color.Parse("#e51400"), Color.Parse("#14ce14"), Color.Parse("#b5a000"),
            Color.Parse("#0451a5"), Color.Parse("#bc05bc"), Color.Parse("#0598bc"), Color.Parse("#a5a5a5"),
        ],
    };

    /// <summary>Palettenfarbe 0–255 (16 Theme-Farben, 6×6×6-Würfel, 24 Graustufen).</summary>
    public Color PaletteColor(int index)
    {
        if (index < 16) return Ansi[index];
        if (index < 232)
        {
            var i = index - 16;
            static byte Level(int v) => (byte)(v == 0 ? 0 : 55 + v * 40);
            return Color.FromRgb(Level(i / 36), Level(i / 6 % 6), Level(i % 6));
        }
        var gray = (byte)(8 + (index - 232) * 10);
        return Color.FromRgb(gray, gray, gray);
    }

    public Color Resolve(TerminalColor color, bool foreground, bool bold)
    {
        if (color.IsDefault) return foreground ? Foreground : Background;
        if (color.IsRgb) return Color.FromRgb(color.R, color.G, color.B);
        var index = color.PaletteIndex;
        if (foreground && bold && index < 8) index += 8; // fett = hell (wie xterm.js)
        return PaletteColor(index);
    }
}

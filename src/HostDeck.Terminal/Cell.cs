namespace HostDeck.Terminal;

[Flags]
public enum CellFlags : ushort
{
    None = 0,
    Bold = 1 << 0,
    Dim = 1 << 1,
    Italic = 1 << 2,
    Underline = 1 << 3,
    Blink = 1 << 4,
    Inverse = 1 << 5,
    Hidden = 1 << 6,
    Strikethrough = 1 << 7,
}

/// <summary>
/// Farbe einer Zelle: Standard (Vorder-/Hintergrund des Themes), Palettenindex 0–255 oder RGB.
/// Kodiert in 32 Bit: Bits 24–25 = Art, Rest = Wert.
/// </summary>
public readonly record struct TerminalColor(uint Value)
{
    private const uint KindMask = 0x0300_0000;
    private const uint PaletteKind = 0x0100_0000;
    private const uint RgbKind = 0x0200_0000;

    public static TerminalColor Default => default;
    public static TerminalColor Palette(int index) => new(PaletteKind | (uint)(index & 0xFF));
    public static TerminalColor Rgb(byte r, byte g, byte b) => new(RgbKind | (uint)(r << 16 | g << 8 | b));

    public bool IsDefault => (Value & KindMask) == 0;
    public bool IsPalette => (Value & KindMask) == PaletteKind;
    public bool IsRgb => (Value & KindMask) == RgbKind;
    public int PaletteIndex => (int)(Value & 0xFF);
    public byte R => (byte)(Value >> 16);
    public byte G => (byte)(Value >> 8);
    public byte B => (byte)Value;
}

/// <summary>Darstellungsattribute (SGR).</summary>
public readonly record struct CellAttributes(TerminalColor Foreground, TerminalColor Background, CellFlags Flags)
{
    public static CellAttributes Default => default;
    public bool Has(CellFlags flag) => (Flags & flag) != 0;
    public CellAttributes With(CellFlags flag, bool on) => this with { Flags = on ? Flags | flag : Flags & ~flag };
}

/// <summary>
/// Eine Zelle des Bildschirms. <see cref="Width"/>: 1 = normal, 2 = erste Hälfte eines breiten Zeichens (CJK, Emoji),
/// 0 = zweite Hälfte (leer). <see cref="Text"/> enthält das Zeichen samt kombinierender Zeichen; leer = Leerzeichen.
/// </summary>
public struct Cell
{
    public string? Text;
    public CellAttributes Attributes;
    public byte Width;

    public static Cell Blank(CellAttributes attributes) => new() { Text = null, Attributes = attributes, Width = 1 };

    public readonly bool IsBlank => Text is null or " ";
    public readonly string Display => Width == 0 ? "" : Text ?? " ";
}

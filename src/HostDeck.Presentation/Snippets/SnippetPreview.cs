using System.Globalization;
using System.Text;

namespace HostDeck.Presentation.Snippets;

/// <summary>
/// HD-14: Vorschau eines geteilten Snippets vor dem Ausführen – vollständig (nie abgeschnitten, sonst ließe sich ein
/// schädliches Ende verstecken), jede Zeile nummeriert, unsichtbare und täuschende Zeichen sichtbar gemacht
/// (Steuerzeichen wie ^O/␛, Bidi-Steuerzeichen, Zero-Width-Zeichen, BOM).
/// </summary>
public static class SnippetPreview
{
    /// <summary>Längere Befehle sind im Dialog nicht mehr sinnvoll prüfbar ⇒ nicht aus der Seitenleiste ausführen.</summary>
    public const int MaxReviewLength = 4000;

    public sealed record Result(bool Reviewable, string Text, bool HasSuspiciousCharacters, int LineCount);

    public static Result Build(string command, bool execute, bool multiExec)
    {
        var lines = Terminal.PastePolicy.Normalize(command).Split('\n');
        var suspicious = false;
        var sb = new StringBuilder();
        for (var i = 0; i < lines.Length; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{i + 1,3} │ ");
            foreach (var c in lines[i])
            {
                if (Invisible(c)) { suspicious = true; sb.Append(CultureInfo.InvariantCulture, $"<U+{(int)c:X4}>"); }
                else if (c < 0x20 && c != '\t' || c == 0x7F || c is >= '\u0080' and <= '\u009F') { suspicious = true; sb.Append(Terminal.PastePolicy.Visible(c.ToString())); }
                else sb.Append(c);
            }
            sb.Append('\n');
        }
        var text = sb.ToString().TrimEnd('\n');
        var footer = new StringBuilder();
        footer.Append(CultureInfo.InvariantCulture, $"\n\n{lines.Length} line(s), {command.Length} character(s).");
        if (suspicious) footer.Append(" Warning: hidden or deceptive characters are shown as <U+…>, ^X or ␛ – do not run it unless you know why they are there.");
        if (execute || lines.Length > 1) footer.Append(" Each line is executed immediately.");
        if (multiExec) footer.Append(" Multi-exec is on: it runs on ALL sessions receiving multi-exec input.");
        return new Result(command.Length <= MaxReviewLength, text + footer, suspicious, lines.Length);
    }

    /// <summary>Unsichtbare/täuschende Unicode-Zeichen (Bidi-Steuerung, Zero-Width, BOM, Soft Hyphen …).</summary>
    public static bool Invisible(char c) =>
        c is '\u00AD' or '\u061C' or '\u180E' or '\uFEFF' or '\u2060' or '\u2061' or '\u2062' or '\u2063' or '\u2064'
        || c is >= '\u200B' and <= '\u200F'
        || c is >= '\u202A' and <= '\u202E'
        || c is >= '\u2066' and <= '\u2069';
}

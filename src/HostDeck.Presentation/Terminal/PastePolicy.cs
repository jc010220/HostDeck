namespace HostDeck.Presentation.Terminal;

/// <summary>Was beim Einfügen in ein Terminal passieren soll (Ergebnis von <see cref="PastePolicy.Prepare"/>).</summary>
/// <param name="Text">Ohne Rückfrage einzufügender Text (nur gültig, wenn <see cref="NeedsConfirmation"/> false ist).</param>
/// <param name="NeedsConfirmation">Dialog zeigen.</param>
/// <param name="Forced">Sicherheitsrelevant (versteckte Steuerzeichen, Multi-Exec): „Nicht mehr fragen“ nicht anbieten.</param>
/// <param name="LineCount">Anzahl Zeilen (jede Art Zeilenumbruch zählt).</param>
/// <param name="DialogText">Text für den Dialog: Zeilenumbrüche als \n, versteckte Steuerzeichen entfernt.</param>
/// <param name="RemovedControlCharacters">Sichtbar gemachte entfernte Steuerzeichen (z. B. „^O ␛“), sonst <c>null</c>.</param>
public sealed record PasteDecision(
    string Text, bool NeedsConfirmation, bool Forced, int LineCount, string DialogText, string? RemovedControlCharacters);

/// <summary>
/// Regeln für das Einfügen ins Terminal – gemeinsam für Windows (xterm.js) und Linux (eigenes Terminal):
/// <list type="bullet">
/// <item>Bracketed-Paste-Markierungen werden immer entfernt (würden den Schutz der Shell aushebeln).</item>
/// <item>Versteckte Steuerzeichen (C0 außer Tab/Zeilenumbruch, DEL, C1) ⇒ immer fragen (wirken wie Tastendrücke, z. B. ^O).</item>
/// <item>Multi-Exec aktiv und mehrere Zeilen oder ein Zeilenumbruch (auch am Ende) ⇒ immer fragen (ginge sofort an alle Server).</item>
/// <item>Sonst mehrere Zeilen ⇒ fragen, wenn die Einstellung „Vor dem Einfügen mehrerer Zeilen fragen“ an ist.</item>
/// </list>
/// </summary>
public static class PastePolicy
{
    public static PasteDecision Prepare(string clipboardText, bool multiExecActive, bool confirmMultiLine)
    {
        var raw = Clean(clipboardText);
        var lineCount = LineCount(raw);
        var hidden = HasHiddenControlCharacters(raw);
        // HD-08: Jeder Zeilenumbruch (auch ein einzelner am Ende) führt sofort aus – bei Multi-Exec auf ALLEN Sitzungen.
        var executes = ContainsLineBreak(raw);
        var force = hidden || multiExecActive && (lineCount > 1 || executes);
        if (!force && (!confirmMultiLine || lineCount < 2))
            return new PasteDecision(raw, false, false, lineCount, "", null);

        var normalized = Normalize(raw);
        string? removed = null;
        if (HasHiddenControlCharacters(normalized))
        {
            removed = string.Join(" ", normalized.Where(IsHiddenAfterNormalize).Distinct().Take(8).Select(c => Visible(c.ToString())));
            normalized = new string(normalized.Where(c => !IsHiddenAfterNormalize(c)).ToArray());
        }
        return new PasteDecision(raw, true, force, lineCount, normalized, removed);
    }

    /// <summary>Text aus dem Bestätigungsdialog (ggf. bearbeitet) vereinheitlichen: Zeilenumbrüche als \n.</summary>
    public static string FromDialog(string edited) => edited.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Was das Terminal sendet: Zeilenumbrüche als CR (Enter), wie xterm.js <c>paste()</c>.</summary>
    public static string ToTerminalInput(string text) => Clean(text).Replace("\r\n", "\r").Replace('\n', '\r');

    /// <summary>
    /// Für Terminals im Bracketed-Paste-Modus (DECSET 2004): Text einrahmen, damit die Shell nichts sofort ausführt.
    /// <paramref name="quotedInsertPending"/>: zuletzt ging ein einzelnes ^V an den Server (siehe <see cref="SplitAfterQuotedInsert"/>).
    /// </summary>
    public static string ToTerminalInput(string text, bool bracketedPaste, bool quotedInsertPending = false)
    {
        var data = ToTerminalInput(text);
        if (!bracketedPaste) return data;
        var (lead, rest) = SplitAfterQuotedInsert(data, quotedInsertPending);
        return rest.Length == 0 ? lead : lead + "\u001b[200~" + rest + "\u001b[201~";
    }

    /// <summary>
    /// Nach einem einzelnen ^V (bash/readline „quoted-insert“, tty „lnext“, vim „wörtlich“) nimmt die Gegenseite das nächste
    /// Zeichen wörtlich. Wäre das das ESC von <c>ESC[200~</c>, stünde „^[[200~text~“ in der Zeile (Fehlerbild unter Windows
    /// und Linux: Strg+V ohne „Strg+V fügt ein“ schickt ^V, danach Einfügen per Strg+Umschalt+V/Rechtsklick).
    /// Daher geht das erste Zeichen ungerahmt vorweg (es wird wie getippt eingefügt), der Rest eingerahmt.
    /// </summary>
    /// <returns>Lead: ungerahmt vorweg (leer, wenn kein ^V offen ist), Tail: wie üblich einzurahmen.</returns>
    public static (string Lead, string Tail) SplitAfterQuotedInsert(string data, bool quotedInsertPending)
    {
        if (!quotedInsertPending || data.Length == 0) return ("", data);
        var length = data.Length > 1 && char.IsHighSurrogate(data[0]) && char.IsLowSurrogate(data[1]) ? 2 : 1;
        return (data[..length], data[length..]);
    }

    /// <summary>
    /// Ist nach dieser Eingabe ein ^V offen, d. h. nimmt die Gegenseite das nächste Zeichen wörtlich?
    /// ^V^V ist ein wörtliches ^V und schließt wieder ab.
    /// </summary>
    public static bool QuotedInsertPendingAfter(bool pending, string data)
    {
        foreach (var c in data) pending = !pending && c == '\u0016';
        return pending;
    }

    /// <summary>Bracketed-Paste-Markierungen entfernen – auch ohne Rückfrage.</summary>
    public static string Clean(string text) => text.Replace("\u001b[201~", "").Replace("\u001b[200~", "");

    /// <summary>Steuerzeichen außer Tab/Zeilenumbruch (C0, DEL, C1) – wirken im Terminal wie Tastendrücke.</summary>
    public static bool HasHiddenControlCharacters(string text) =>
        text.Any(c => (c < 0x20 && c is not '\t' and not '\r' and not '\n') || c == 0x7F || c is >= '\u0080' and <= '\u009F');

    private static bool IsHiddenAfterNormalize(char c) =>
        (c < 0x20 && c is not '\t' and not '\n') || c == 0x7F || c is >= '\u0080' and <= '\u009F';

    /// <summary>Jede Art Zeilenumbruch (CRLF, CR, U+2028/2029, U+0085) als \n – sonst gälte „ok\rrm -rf …“ als eine Zeile.</summary>
    public static string Normalize(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\u2028', '\n').Replace('\u2029', '\n').Replace('\u0085', '\n');

    /// <summary>Enthält der Text einen Zeilenumbruch (jede Art) – dann wird beim Einfügen sofort ausgeführt.</summary>
    public static bool ContainsLineBreak(string text) => Normalize(text).Contains('\n');

    public static int LineCount(string text) => Normalize(text).TrimEnd('\n').Split('\n').Length;

    /// <summary>Steuerzeichen in der Vorschau sichtbar machen (^O, ␛ …).</summary>
    public static string Visible(string line) => new(line.SelectMany(c =>
        c == 0x1B ? "␛" : c < 0x20 && c != '\t' ? "^" + (char)(c + 64) : c == 0x7F ? "^?" : c is >= '\u0080' and <= '\u009F' ? $"<{(int)c:X2}>" : c.ToString()).ToArray());

    /// <summary>Einleitungstext des Bestätigungsdialogs (identisch auf allen Plattformen).</summary>
    public static string DialogIntro(PasteDecision decision, bool multiExecActive, string? recipients = null)
    {
        var intro = decision.LineCount > 1 ? $"You are pasting {decision.LineCount} lines. Each line is executed immediately"
            : ContainsLineBreak(decision.Text) ? "You are pasting a command that ends with a line break – it is executed immediately"
            : "You are pasting text";
        if (multiExecActive) intro += " – on ALL sessions receiving multi-exec input";
        intro += ". You can check and edit the text below:";
        if (decision.RemovedControlCharacters is not null)
            intro += $"\n\nHidden control characters were removed ({decision.RemovedControlCharacters}). They act like key presses – e.g. ^O runs the line in bash.";
        return multiExecActive && recipients is not null ? intro + "\n\n" + recipients : intro;
    }
}

namespace HostDeck.Terminal;

/// <summary>Tasten unabhängig vom UI-Toolkit.</summary>
public enum TerminalKey
{
    None, Enter, Tab, Backspace, Escape, Up, Down, Left, Right, Home, End, PageUp, PageDown, Insert, Delete,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
}

[Flags]
public enum TerminalModifiers { None = 0, Shift = 1, Alt = 2, Control = 4 }

public enum MouseButtonKind { Left = 0, Middle = 1, Right = 2, None = 3, WheelUp = 64, WheelDown = 65 }
public enum MouseEventKind { Press, Release, Move }

/// <summary>Übersetzt Tasten und Mausereignisse in die Byte-Folgen, die xterm senden würde.</summary>
public static class InputEncoder
{
    /// <summary>Sondertaste ⇒ Escape-Folge (null = keine Sondertaste).</summary>
    public static string? Encode(TerminalKey key, TerminalModifiers mods, bool applicationCursor)
    {
        // xterm-Modifikatorcode: 1 + Shift(1) + Alt(2) + Ctrl(4)
        var m = 1 + ((mods & TerminalModifiers.Shift) != 0 ? 1 : 0) + ((mods & TerminalModifiers.Alt) != 0 ? 2 : 0) + ((mods & TerminalModifiers.Control) != 0 ? 4 : 0);
        string Csi(char final) => m > 1 ? $"\u001b[1;{m}{final}" : applicationCursor ? $"\u001bO{final}" : $"\u001b[{final}";
        string Tilde(int code) => m > 1 ? $"\u001b[{code};{m}~" : $"\u001b[{code}~";
        string Ss3(char final) => m > 1 ? $"\u001b[1;{m}{final}" : $"\u001bO{final}";
        var alt = (mods & TerminalModifiers.Alt) != 0 ? "\u001b" : "";
        return key switch
        {
            TerminalKey.Enter => alt + "\r",
            TerminalKey.Tab => (mods & TerminalModifiers.Shift) != 0 ? "\u001b[Z" : alt + "\t",
            TerminalKey.Backspace => alt + ((mods & TerminalModifiers.Control) != 0 ? "\b" : "\u007f"),
            TerminalKey.Escape => alt + "\u001b",
            TerminalKey.Up => Csi('A'),
            TerminalKey.Down => Csi('B'),
            TerminalKey.Right => Csi('C'),
            TerminalKey.Left => Csi('D'),
            TerminalKey.Home => Csi('H'),
            TerminalKey.End => Csi('F'),
            TerminalKey.Insert => Tilde(2),
            TerminalKey.Delete => Tilde(3),
            TerminalKey.PageUp => Tilde(5),
            TerminalKey.PageDown => Tilde(6),
            TerminalKey.F1 => Ss3('P'),
            TerminalKey.F2 => Ss3('Q'),
            TerminalKey.F3 => Ss3('R'),
            TerminalKey.F4 => Ss3('S'),
            TerminalKey.F5 => Tilde(15),
            TerminalKey.F6 => Tilde(17),
            TerminalKey.F7 => Tilde(18),
            TerminalKey.F8 => Tilde(19),
            TerminalKey.F9 => Tilde(20),
            TerminalKey.F10 => Tilde(21),
            TerminalKey.F11 => Tilde(23),
            TerminalKey.F12 => Tilde(24),
            _ => null,
        };
    }

    /// <summary>
    /// Strg/Alt + Buchstabe/Zeichen: Strg+A…Z ⇒ 0x01…0x1A, Strg+[ \ ] ^ _ ⇒ 0x1B…0x1F, Strg+Leertaste/@ ⇒ NUL,
    /// Alt ⇒ ESC davor. Liefert null, wenn das Zeichen normal als Text gesendet werden soll.
    /// </summary>
    public static string? EncodeChar(char c, TerminalModifiers mods)
    {
        var ctrl = (mods & TerminalModifiers.Control) != 0;
        var alt = (mods & TerminalModifiers.Alt) != 0;
        if (!ctrl && !alt) return null;
        string? result = null;
        if (ctrl)
        {
            var upper = char.ToUpperInvariant(c);
            if (upper is >= 'A' and <= 'Z') result = ((char)(upper - 'A' + 1)).ToString();
            else result = c switch
            {
                ' ' or '@' or '2' => "\0",
                '[' or '3' => "\u001b",
                '\\' or '4' => "\u001c",
                ']' or '5' => "\u001d",
                '^' or '6' => "\u001e",
                '_' or '-' or '7' => "\u001f",
                '8' or '?' => "\u007f",
                '/' => "\u001f",
                _ => null,
            };
            if (result is null) return null;
        }
        result ??= c.ToString();
        return alt ? "\u001b" + result : result;
    }

    /// <summary>Mausereignis kodieren (SGR 1006 oder klassisch X10); null = in diesem Modus nicht melden.</summary>
    public static string? EncodeMouse(MouseTracking tracking, bool sgr, MouseEventKind kind, MouseButtonKind button,
        int column, int row, TerminalModifiers mods, bool anyButtonDown)
    {
        if (tracking == MouseTracking.None) return null;
        if (kind == MouseEventKind.Move && tracking switch
            {
                MouseTracking.AnyEvent => false,
                MouseTracking.ButtonEvent => !anyButtonDown,
                _ => true,
            }) return null;
        if (tracking == MouseTracking.X10 && kind != MouseEventKind.Press) return null;

        var code = (int)button;
        if (kind == MouseEventKind.Move) code = (anyButtonDown ? (int)button : 3) + 32;
        if (tracking != MouseTracking.X10)
        {
            if ((mods & TerminalModifiers.Shift) != 0) code += 4;
            if ((mods & TerminalModifiers.Alt) != 0) code += 8;
            if ((mods & TerminalModifiers.Control) != 0) code += 16;
        }
        var x = column + 1;
        var y = row + 1;
        if (sgr) return $"\u001b[<{code};{x};{y}{(kind == MouseEventKind.Release ? 'm' : 'M')}";
        if (kind == MouseEventKind.Release) code = 3 + (code & ~3 & ~64); // klassisch: Loslassen = Taste 3
        if (x > 223 || y > 223) return null; // klassische Kodierung reicht nur bis Spalte/Zeile 223
        return $"\u001b[M{(char)(32 + code)}{(char)(32 + x)}{(char)(32 + y)}";
    }
}

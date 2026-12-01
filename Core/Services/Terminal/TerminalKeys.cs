namespace NetStuff.Services.Terminal;

public enum TermKey
{
    None, Up, Down, Left, Right, Home, End, PageUp, PageDown, Insert, Delete,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    Enter, Tab, Backspace, Escape,
}

/// <summary>Tasten → Zeichenfolgen wie xterm (Umschalt/Alt/Strg als Modifikator-Parameter).</summary>
public static class TerminalKeys
{
    public static string Encode(TermKey key, bool shift, bool alt, bool ctrl, bool appCursor)
    {
        int mod = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);
        string Csi(string final) => mod > 1 ? $"\x1b[1;{mod}{final}" : (appCursor ? "\x1bO" : "\x1b[") + final;
        string Tilde(int n) => mod > 1 ? $"\x1b[{n};{mod}~" : $"\x1b[{n}~";
        string Ss3(string final) => mod > 1 ? $"\x1b[1;{mod}{final}" : "\x1bO" + final;

        var s = key switch
        {
            TermKey.Up => Csi("A"),
            TermKey.Down => Csi("B"),
            TermKey.Right => Csi("C"),
            TermKey.Left => Csi("D"),
            TermKey.Home => Csi("H"),
            TermKey.End => Csi("F"),
            TermKey.Insert => Tilde(2),
            TermKey.Delete => Tilde(3),
            TermKey.PageUp => Tilde(5),
            TermKey.PageDown => Tilde(6),
            TermKey.F1 => Ss3("P"),
            TermKey.F2 => Ss3("Q"),
            TermKey.F3 => Ss3("R"),
            TermKey.F4 => Ss3("S"),
            TermKey.F5 => Tilde(15),
            TermKey.F6 => Tilde(17),
            TermKey.F7 => Tilde(18),
            TermKey.F8 => Tilde(19),
            TermKey.F9 => Tilde(20),
            TermKey.F10 => Tilde(21),
            TermKey.F11 => Tilde(23),
            TermKey.F12 => Tilde(24),
            TermKey.Enter => "\r",
            TermKey.Tab => shift ? "\x1b[Z" : "\t",
            TermKey.Backspace => ctrl ? "\b" : "\x7f",
            TermKey.Escape => "\x1b",
            _ => null,
        };
        // Alt + Taste: ESC davor (wie xterm mit metaSendsEscape)
        if (s != null && alt && key is TermKey.Enter or TermKey.Backspace or TermKey.Escape) s = "\x1b" + s;
        return s;
    }

    /// <summary>Strg + Buchstabe/Zeichen → Steuerzeichen (Strg+C = 0x03 …); null = keine Entsprechung.</summary>
    public static string Control(char c)
    {
        c = char.ToUpperInvariant(c);
        if (c >= 'A' && c <= 'Z') return ((char)(c - 'A' + 1)).ToString();
        return c switch
        {
            ' ' or '@' or '2' => "\0",
            '[' or '3' => "\x1b",
            '\\' or '4' => "\x1c",
            ']' or '5' => "\x1d",
            '^' or '6' => "\x1e",
            '_' or '-' or '7' => "\x1f",
            '8' or '?' => "\x7f",
            _ => null,
        };
    }

    /// <summary>Eingefügter Text: Zeilenenden als CR, bei Bracketed Paste eingerahmt (Shell führt dann nichts ungewollt aus).</summary>
    public static string Paste(string text, bool bracketed)
    {
        text = text.Replace("\r\n", "\r").Replace('\n', '\r');
        return bracketed ? "\x1b[200~" + text.Replace("\x1b[201~", "") + "\x1b[201~" : text;
    }
}

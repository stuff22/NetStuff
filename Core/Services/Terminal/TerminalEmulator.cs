using System.Text;

namespace NetStuff.Services.Terminal;

[Flags]
public enum CellAttr : byte
{
    None = 0,
    Bold = 1,
    Dim = 2,
    Italic = 4,
    Underline = 8,
    Inverse = 16,
    Hidden = 32,
    Strike = 64,
}

/// <summary>Eine Zeichenzelle. Farben: -1 = Standard, 0–255 = Palette, 0x1000000 | RGB = TrueColor.</summary>
public struct TermCell
{
    public string Text;   // null = Leerzeichen
    public int Fg;
    public int Bg;
    public CellAttr Attr;

    public static readonly TermCell Blank = new() { Fg = -1, Bg = -1 };
    public readonly bool IsBlank => (Text == null || Text == " ") && Bg == -1 && (Attr & CellAttr.Inverse) == 0;
}

/// <summary>
/// Terminal-Emulator (xterm-256color-Teilmenge, wie sie bash, vim, nano, htop, mc, top, less und tmux verwenden):
/// VT-Parser nach vt100.net, Bildschirm- und Zweitpuffer, Scrollbereich, Farben (16/256/TrueColor), Zeilenzeichen,
/// Tabulatoren, Bracketed Paste, Cursor-Abfragen. Plattformunabhängig – WPF und Avalonia zeichnen nur.
/// Thread-sicher über <see cref="Sync"/>: Daten kommen aus dem Netzwerk-Thread, gezeichnet wird im UI-Thread.
/// </summary>
public sealed class TerminalEmulator
{
    public object Sync { get; } = new();

    public int Cols { get; private set; }
    public int Rows { get; private set; }
    public int MaxScrollback { get; set; } = 5000;

    // Hauptpuffer: Scrollback + Bildschirm (die letzten Rows Zeilen); Zweitpuffer ohne Scrollback
    private List<TermCell[]> _main = new();
    private List<TermCell[]> _alt;
    private List<TermCell[]> Lines => _alt ?? _main;

    public int CursorX { get; private set; }
    public int CursorY { get; private set; }
    public bool CursorVisible { get; private set; } = true;
    public bool ApplicationCursorKeys { get; private set; }
    public bool BracketedPaste { get; private set; }
    public bool IsAltScreen => _alt != null;
    public string Title { get; private set; } = "";

    /// <summary>Zahl der Zeilen oberhalb des Bildschirms (Scrollback) im aktuellen Puffer.</summary>
    public int ScrollbackCount => Lines.Count - Rows;

    /// <summary>Daten, die an den Server zurückgehen (Antworten auf Cursor-/Geräteabfragen).</summary>
    public event Action<string> Response;
    public event Action<string> TitleChanged;
    public event Action Bell;
    /// <summary>Inhalt geändert – die Oberfläche fasst mehrere Meldungen zusammen.</summary>
    public event Action Changed;

    private int _fg = -1, _bg = -1;
    private CellAttr _attr;
    private bool _wrapPending, _autoWrap = true, _originMode, _insertMode;
    private int _top, _bottom;   // Scrollbereich (inklusive)
    private bool[] _tabs;
    private (int X, int Y, int Fg, int Bg, CellAttr Attr, bool Origin, bool LineDrawing) _saved;
    private bool _g0LineDrawing, _g1LineDrawing, _shiftOut;
    private string _lastPrinted;

    private readonly Decoder _utf8 = new UTF8Encoding(false).GetDecoder();
    private char[] _chars = new char[8192];

    public TerminalEmulator(int cols = 80, int rows = 24)
    {
        Cols = Math.Max(2, cols);
        Rows = Math.Max(2, rows);
        for (int i = 0; i < Rows; i++) _main.Add(NewLine());
        _bottom = Rows - 1;
        ResetTabs();
    }

    private TermCell[] NewLine()
    {
        var l = new TermCell[Cols];
        var blank = BlankCell();
        Array.Fill(l, blank);
        return l;
    }

    /// <summary>Leerzelle mit aktueller Hintergrundfarbe (wie xterm beim Löschen).</summary>
    private TermCell BlankCell() => new() { Fg = -1, Bg = _bg };

    private void ResetTabs()
    {
        _tabs = new bool[Cols];
        for (int i = 8; i < Cols; i += 8) _tabs[i] = true;
    }

    /// <summary>Zeile des Bildschirms (0 = oben) bzw. negativ = Scrollback.</summary>
    public TermCell[] GetLine(int screenRow)
    {
        var lines = Lines;
        int i = lines.Count - Rows + screenRow;
        return i >= 0 && i < lines.Count ? lines[i] : null;
    }

    private TermCell[] Row(int y) => Lines[Lines.Count - Rows + y];

    /* ------------------------------------------------------------------ Eingang */

    public void Feed(byte[] data, int offset, int count)
    {
        lock (Sync)
        {
            if (_chars.Length < count + 4) _chars = new char[count + 4];
            int n = _utf8.GetChars(data, offset, count, _chars, 0, false);
            for (int i = 0; i < n; i++) Process(_chars[i], i + 1 < n ? _chars[i + 1] : '\0', ref i);
        }
        Changed?.Invoke();
    }

    public void Feed(string text)
    {
        lock (Sync)
            for (int i = 0; i < text.Length; i++) Process(text[i], i + 1 < text.Length ? text[i + 1] : '\0', ref i);
        Changed?.Invoke();
    }

    /* ------------------------------------------------------------------ Parser */

    private enum State { Ground, Escape, EscInter, Csi, Osc, OscEsc, Dcs, DcsEsc, Charset }

    private State _state;
    private readonly StringBuilder _params = new();
    private char _csiPrefix, _inter, _charsetTarget;
    private readonly StringBuilder _osc = new();

    private void Process(char c, char next, ref int i)
    {
        switch (_state)
        {
            case State.Ground:
                if (c < 0x20 || c == 0x7F) Control(c);
                else if (char.IsHighSurrogate(c) && char.IsLowSurrogate(next)) { Print(new string(new[] { c, next })); i++; }
                else Print(c);
                break;

            case State.Escape:
                Escape(c);
                break;

            case State.EscInter:
                // ESC SP F, ESC # 8 … – Testmuster DECALN
                if (_inter == '#' && c == '8') FillE();
                _state = State.Ground;
                break;

            case State.Charset:
                bool line = c == '0';
                if (_charsetTarget == '(') _g0LineDrawing = line; else _g1LineDrawing = line;
                _state = State.Ground;
                break;

            case State.Csi:
                if (c >= 0x40 && c <= 0x7E) { Csi(c); _state = State.Ground; }
                else if (c is '?' or '>' or '<' or '=' && _params.Length == 0) _csiPrefix = c;
                else if (c >= 0x20 && c <= 0x2F) _inter = c;
                else if (c < 0x20) Control(c);   // Steuerzeichen mitten in der Sequenz ausführen (wie xterm)
                else _params.Append(c);
                break;

            case State.Osc:
                if (c == '\a') { Osc(); _state = State.Ground; }
                else if (c == '\x1b') _state = State.OscEsc;
                else if (_osc.Length < 4096) _osc.Append(c);
                break;

            case State.OscEsc:
                Osc();
                _state = State.Ground;
                if (c != '\\') Process(c, next, ref i);
                break;

            case State.Dcs:   // Gerätesteuerung (z. B. Sixel, tmux-Passthrough) – ignorieren bis ST
                if (c == '\x1b') _state = State.DcsEsc;
                else if (c == '\a') _state = State.Ground;
                break;

            case State.DcsEsc:
                _state = c == '\\' ? State.Ground : State.Dcs;
                break;
        }
    }

    private void Control(char c)
    {
        switch (c)
        {
            case '\a': Bell?.Invoke(); break;
            case '\b':
                _wrapPending = false;
                if (CursorX > 0) CursorX--;
                break;
            case '\t': Tab(1); break;
            case '\n' or '\v' or '\f': LineFeed(); break;
            case '\r': CursorX = 0; _wrapPending = false; break;
            case '\x0E': _shiftOut = true; break;
            case '\x0F': _shiftOut = false; break;
            case '\x1b':
                _state = State.Escape;
                break;
        }
    }

    private void Escape(char c)
    {
        _state = State.Ground;
        switch (c)
        {
            case '[':
                _params.Clear(); _csiPrefix = '\0'; _inter = '\0';
                _state = State.Csi;
                break;
            case ']': _osc.Clear(); _state = State.Osc; break;
            case 'P' or 'X' or '^' or '_': _state = State.Dcs; break;
            case '(' or ')' or '*' or '+': _charsetTarget = c; _state = State.Charset; break;
            case '#' or ' ' or '%': _inter = c; _state = State.EscInter; break;
            case '7': SaveCursor(); break;
            case '8': RestoreCursor(); break;
            case 'D': LineFeed(); break;
            case 'E': CursorX = 0; LineFeed(); break;
            case 'M': ReverseIndex(); break;
            case 'H': if (CursorX < Cols) _tabs[CursorX] = true; break;
            case 'c': Reset(); break;
            case '=' or '>': break;   // Ziffernblock-Modus – keine Auswirkung auf normale Tasten
        }
    }

    /* ------------------------------------------------------------------ Ausgabe */

    private static readonly Dictionary<char, char> LineDrawing = new()
    {
        ['`'] = '◆', ['a'] = '▒', ['f'] = '°', ['g'] = '±', ['j'] = '┘', ['k'] = '┐', ['l'] = '┌', ['m'] = '└',
        ['n'] = '┼', ['o'] = '⎺', ['p'] = '⎻', ['q'] = '─', ['r'] = '⎼', ['s'] = '⎽', ['t'] = '├', ['u'] = '┤',
        ['v'] = '┴', ['w'] = '┬', ['x'] = '│', ['y'] = '≤', ['z'] = '≥', ['{'] = 'π', ['|'] = '≠', ['}'] = '£', ['~'] = '·',
    };

    private static readonly string[] Ascii = Enumerable.Range(0, 128).Select(i => ((char)i).ToString()).ToArray();

    private void Print(char c)
    {
        if ((_shiftOut ? _g1LineDrawing : _g0LineDrawing) && LineDrawing.TryGetValue(c, out var d)) c = d;
        // Kombinierende Zeichen (Akzente) an das vorige Zeichen hängen
        if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark
            or System.Globalization.UnicodeCategory.EnclosingMark)
        {
            int x = _wrapPending ? CursorX : CursorX - 1;
            if (x >= 0) { var row = Row(CursorY); row[x].Text = (row[x].Text ?? " ") + c; }
            return;
        }
        Print(c < 128 ? Ascii[c] : c.ToString());
    }

    private void Print(string s)
    {
        if (_wrapPending)
        {
            if (_autoWrap) { CursorX = 0; LineFeed(); }
            _wrapPending = false;
        }
        var row = Row(CursorY);
        if (_insertMode)
        {
            Array.Copy(row, CursorX, row, CursorX + 1, Cols - CursorX - 1);
        }
        row[CursorX] = new TermCell { Text = s, Fg = _fg, Bg = _bg, Attr = _attr };
        _lastPrinted = s;
        if (IsWide(s) && CursorX + 1 < Cols)
        {
            // Doppelt breite Zeichen (CJK, Emoji) belegen zwei Zellen; die zweite bleibt leer
            CursorX++;
            row[CursorX] = new TermCell { Text = "", Fg = _fg, Bg = _bg, Attr = _attr };
        }
        if (CursorX >= Cols - 1) _wrapPending = true;
        else CursorX++;
    }

    private static bool IsWide(string s)
    {
        int cp = char.ConvertToUtf32(s, 0);
        return cp >= 0x1100 && (cp <= 0x115F || cp is >= 0x2E80 and <= 0xA4CF and not 0x303F || cp is >= 0xAC00 and <= 0xD7A3
            || cp is >= 0xF900 and <= 0xFAFF || cp is >= 0xFE30 and <= 0xFE4F || cp is >= 0xFF00 and <= 0xFF60 || cp is >= 0xFFE0 and <= 0xFFE6
            || cp is >= 0x1F300 and <= 0x1F64F || cp is >= 0x1F900 and <= 0x1F9FF || cp is >= 0x20000 and <= 0x3FFFD);
    }

    private void LineFeed()
    {
        _wrapPending = false;
        if (CursorY == _bottom) ScrollUp(1);
        else if (CursorY < Rows - 1) CursorY++;
    }

    private void ReverseIndex()
    {
        _wrapPending = false;
        if (CursorY == _top) ScrollDown(1);
        else if (CursorY > 0) CursorY--;
    }

    /// <summary>Scrollbereich um n Zeilen nach oben; ganzer Bildschirm im Hauptpuffer → oberste Zeile wandert ins Scrollback.</summary>
    private void ScrollUp(int n)
    {
        var lines = Lines;
        int baseIdx = lines.Count - Rows;
        for (int k = 0; k < n; k++)
        {
            if (_top == 0 && _bottom == Rows - 1 && _alt == null)
            {
                lines.Add(NewLine());
                if (lines.Count - Rows > MaxScrollback) lines.RemoveAt(0);
                baseIdx = lines.Count - Rows;
            }
            else
            {
                lines.RemoveAt(baseIdx + _top);
                lines.Insert(baseIdx + _bottom, NewLine());
            }
        }
    }

    private void ScrollDown(int n)
    {
        var lines = Lines;
        int baseIdx = lines.Count - Rows;
        for (int k = 0; k < n; k++)
        {
            lines.RemoveAt(baseIdx + _bottom);
            lines.Insert(baseIdx + _top, NewLine());
        }
    }

    private void Tab(int n)
    {
        _wrapPending = false;
        for (int k = 0; k < n; k++)
        {
            int x = CursorX + 1;
            while (x < Cols - 1 && !_tabs[x]) x++;
            CursorX = Math.Min(x, Cols - 1);
        }
    }

    private void BackTab(int n)
    {
        for (int k = 0; k < n; k++)
        {
            int x = CursorX - 1;
            while (x > 0 && !_tabs[x]) x--;
            CursorX = Math.Max(x, 0);
        }
    }

    /* ------------------------------------------------------------------ CSI */

    private int[] Params(int defaultValue, int min = 0)
    {
        if (_params.Length == 0) return new[] { defaultValue };
        var parts = _params.ToString().Split(';');
        var result = new int[parts.Length];
        for (int k = 0; k < parts.Length; k++)
        {
            var p = parts[k];
            int colon = p.IndexOf(':');
            if (colon >= 0) p = p[..colon];
            result[k] = int.TryParse(p, out var v) ? v : defaultValue;
            if (result[k] < min) result[k] = defaultValue;
        }
        return result;
    }

    private int P(int index, int def)
    {
        var p = Params(def, 0);
        return index < p.Length && p[index] > 0 ? p[index] : def;
    }

    private void Csi(char final)
    {
        if (_csiPrefix == '?') { PrivateMode(final); return; }
        if (_csiPrefix is '>' or '<' or '=')
        {
            if (final == 'c' && _csiPrefix == '>') Response?.Invoke("\x1b[>0;10;1c");   // sekundäre Geräteerkennung
            return;
        }
        if (_inter == ' ' && final == 'q') return;   // Cursorform
        if (_inter == '!' && final == 'p') { SoftReset(); return; }

        int n = P(0, 1);
        switch (final)
        {
            case '@': InsertChars(n); break;
            case 'A': CursorY = Math.Max(CursorY < _top ? 0 : _top, CursorY - n); _wrapPending = false; break;
            case 'B': CursorY = Math.Min(CursorY > _bottom ? Rows - 1 : _bottom, CursorY + n); _wrapPending = false; break;
            case 'C' or 'a': CursorX = Math.Min(Cols - 1, CursorX + n); _wrapPending = false; break;
            case 'D': CursorX = Math.Max(0, CursorX - n); _wrapPending = false; break;
            case 'E': CursorX = 0; CursorY = Math.Min(_bottom, CursorY + n); _wrapPending = false; break;
            case 'F': CursorX = 0; CursorY = Math.Max(_top, CursorY - n); _wrapPending = false; break;
            case 'G' or '`': CursorX = Math.Clamp(n - 1, 0, Cols - 1); _wrapPending = false; break;
            case 'H' or 'f': MoveTo(P(1, 1) - 1, P(0, 1) - 1); break;
            case 'I': Tab(n); break;
            case 'J': EraseDisplay(Params(0)[0]); break;
            case 'K': EraseLine(Params(0)[0]); break;
            case 'L': if (CursorY >= _top && CursorY <= _bottom) InsertLines(n); break;
            case 'M': if (CursorY >= _top && CursorY <= _bottom) DeleteLines(n); break;
            case 'P': DeleteChars(n); break;
            case 'S': ScrollUp(n); break;
            case 'T': ScrollDown(n); break;
            case 'X': EraseChars(n); break;
            case 'Z': BackTab(n); break;
            case 'b': if (_lastPrinted != null) for (int k = 0; k < Math.Min(n, 2000); k++) Print(_lastPrinted); break;
            case 'c': Response?.Invoke("\x1b[?62;22c"); break;   // VT220 mit Farbe
            case 'd': CursorY = Math.Clamp(n - 1, 0, Rows - 1); _wrapPending = false; break;
            case 'e': CursorY = Math.Min(Rows - 1, CursorY + n); _wrapPending = false; break;
            case 'g':
                int mode = Params(0)[0];
                if (mode == 0 && CursorX < Cols) _tabs[CursorX] = false;
                else if (mode == 3) Array.Clear(_tabs);
                break;
            case 'h' or 'l':
                foreach (var m in Params(0)) if (m == 4) _insertMode = final == 'h';
                break;
            case 'm': Sgr(); break;
            case 'n':
                int q = Params(0)[0];
                if (q == 5) Response?.Invoke("\x1b[0n");
                else if (q == 6) Response?.Invoke($"\x1b[{CursorY - (_originMode ? _top : 0) + 1};{CursorX + 1}R");
                break;
            case 'r':
                int t = P(0, 1) - 1, b = P(1, Rows) - 1;
                if (t < b && b < Rows) { _top = t; _bottom = b; MoveTo(0, 0); }
                break;
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;
            case 't':   // Fensterabfragen: Größe in Zeichen melden
                if (Params(0)[0] == 18) Response?.Invoke($"\x1b[8;{Rows};{Cols}t");
                break;
        }
    }

    private void PrivateMode(char final)
    {
        if (final is not ('h' or 'l')) return;
        bool on = final == 'h';
        foreach (var m in Params(0))
        {
            switch (m)
            {
                case 1: ApplicationCursorKeys = on; break;
                case 6: _originMode = on; MoveTo(0, 0); break;
                case 7: _autoWrap = on; break;
                case 25: CursorVisible = on; break;
                case 47 or 1047: SetAltScreen(on, false); break;
                case 1049: SetAltScreen(on, true); break;
                case 2004: BracketedPaste = on; break;
            }
        }
    }

    private void SetAltScreen(bool on, bool saveCursor)
    {
        if (on == (_alt != null)) return;
        if (on)
        {
            if (saveCursor) SaveCursor();
            _alt = new List<TermCell[]>();
            for (int k = 0; k < Rows; k++) _alt.Add(NewLine());
        }
        else
        {
            _alt = null;
            if (saveCursor) RestoreCursor();
        }
        _top = 0; _bottom = Rows - 1;
    }

    private void MoveTo(int x, int y)
    {
        if (_originMode) y += _top;
        CursorX = Math.Clamp(x, 0, Cols - 1);
        CursorY = Math.Clamp(y, _originMode ? _top : 0, _originMode ? _bottom : Rows - 1);
        _wrapPending = false;
    }

    private void SaveCursor() => _saved = (CursorX, CursorY, _fg, _bg, _attr, _originMode, _g0LineDrawing);

    private void RestoreCursor()
    {
        (CursorX, CursorY, _fg, _bg, _attr, _originMode, _g0LineDrawing) = _saved;
        CursorX = Math.Min(CursorX, Cols - 1);
        CursorY = Math.Min(CursorY, Rows - 1);
        _wrapPending = false;
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (int y = CursorY + 1; y < Rows; y++) ClearRow(y, 0, Cols);
                break;
            case 1:
                EraseLine(1);
                for (int y = 0; y < CursorY; y++) ClearRow(y, 0, Cols);
                break;
            case 2:
                for (int y = 0; y < Rows; y++) ClearRow(y, 0, Cols);
                break;
            case 3:
                if (_alt == null && _main.Count > Rows) _main.RemoveRange(0, _main.Count - Rows);
                break;
        }
    }

    private void EraseLine(int mode)
    {
        switch (mode)
        {
            case 0: ClearRow(CursorY, CursorX, Cols); break;
            case 1: ClearRow(CursorY, 0, CursorX + 1); break;
            case 2: ClearRow(CursorY, 0, Cols); break;
        }
        _wrapPending = false;
    }

    private void ClearRow(int y, int from, int to)
    {
        var row = Row(y);
        var blank = BlankCell();
        for (int x = Math.Max(0, from); x < Math.Min(Cols, to); x++) row[x] = blank;
    }

    private void EraseChars(int n) => ClearRow(CursorY, CursorX, CursorX + n);

    private void InsertChars(int n)
    {
        var row = Row(CursorY);
        n = Math.Min(n, Cols - CursorX);
        Array.Copy(row, CursorX, row, CursorX + n, Cols - CursorX - n);
        var blank = BlankCell();
        for (int x = CursorX; x < CursorX + n; x++) row[x] = blank;
        _wrapPending = false;
    }

    private void DeleteChars(int n)
    {
        var row = Row(CursorY);
        n = Math.Min(n, Cols - CursorX);
        Array.Copy(row, CursorX + n, row, CursorX, Cols - CursorX - n);
        var blank = BlankCell();
        for (int x = Cols - n; x < Cols; x++) row[x] = blank;
        _wrapPending = false;
    }

    private void InsertLines(int n)
    {
        var lines = Lines;
        int baseIdx = lines.Count - Rows;
        n = Math.Min(n, _bottom - CursorY + 1);
        for (int k = 0; k < n; k++)
        {
            lines.RemoveAt(baseIdx + _bottom);
            lines.Insert(baseIdx + CursorY, NewLine());
        }
        CursorX = 0;
        _wrapPending = false;
    }

    private void DeleteLines(int n)
    {
        var lines = Lines;
        int baseIdx = lines.Count - Rows;
        n = Math.Min(n, _bottom - CursorY + 1);
        for (int k = 0; k < n; k++)
        {
            lines.RemoveAt(baseIdx + CursorY);
            lines.Insert(baseIdx + _bottom, NewLine());
        }
        CursorX = 0;
        _wrapPending = false;
    }

    private void FillE()
    {
        for (int y = 0; y < Rows; y++)
        {
            var row = Row(y);
            for (int x = 0; x < Cols; x++) row[x] = new TermCell { Text = "E", Fg = -1, Bg = -1 };
        }
    }

    /* ------------------------------------------------------------------ Farben/Attribute */

    private void Sgr()
    {
        if (_params.Length == 0) { _fg = _bg = -1; _attr = 0; return; }
        // Teilparameter mit „:“ (38:2::r:g:b) wie „;“ behandeln
        var raw = _params.ToString().Replace("::", ":").Replace(':', ';').Split(';');
        var p = raw.Select(s => int.TryParse(s, out var v) ? v : 0).ToArray();
        for (int k = 0; k < p.Length; k++)
        {
            int v = p[k];
            switch (v)
            {
                case 0: _fg = _bg = -1; _attr = 0; break;
                case 1: _attr |= CellAttr.Bold; break;
                case 2: _attr |= CellAttr.Dim; break;
                case 3: _attr |= CellAttr.Italic; break;
                case 4: _attr |= CellAttr.Underline; break;
                case 7: _attr |= CellAttr.Inverse; break;
                case 8: _attr |= CellAttr.Hidden; break;
                case 9: _attr |= CellAttr.Strike; break;
                case 21 or 22: _attr &= ~(CellAttr.Bold | CellAttr.Dim); break;
                case 23: _attr &= ~CellAttr.Italic; break;
                case 24: _attr &= ~CellAttr.Underline; break;
                case 27: _attr &= ~CellAttr.Inverse; break;
                case 28: _attr &= ~CellAttr.Hidden; break;
                case 29: _attr &= ~CellAttr.Strike; break;
                case >= 30 and <= 37: _fg = v - 30; break;
                case 39: _fg = -1; break;
                case >= 40 and <= 47: _bg = v - 40; break;
                case 49: _bg = -1; break;
                case >= 90 and <= 97: _fg = v - 90 + 8; break;
                case >= 100 and <= 107: _bg = v - 100 + 8; break;
                case 38 or 48:
                    int color = -1;
                    if (k + 2 < p.Length && p[k + 1] == 5) { color = Math.Clamp(p[k + 2], 0, 255); k += 2; }
                    else if (k + 4 < p.Length && p[k + 1] == 2)
                    {
                        color = 0x1000000 | (Math.Clamp(p[k + 2], 0, 255) << 16) | (Math.Clamp(p[k + 3], 0, 255) << 8) | Math.Clamp(p[k + 4], 0, 255);
                        k += 4;
                    }
                    if (v == 38) _fg = color; else _bg = color;
                    break;
            }
        }
    }

    /// <summary>Farbe einer Zelle als RGB (für die Oberflächen). Standardfarben liefert der Aufrufer.</summary>
    public static (byte R, byte G, byte B) PaletteColor(int index)
    {
        if ((index & 0x1000000) != 0) return ((byte)(index >> 16), (byte)(index >> 8), (byte)index);
        if (index < 16) return Base16[index];
        if (index < 232)
        {
            int i = index - 16;
            static byte C(int v) => (byte)(v == 0 ? 0 : 55 + v * 40);
            return (C(i / 36), C(i / 6 % 6), C(i % 6));
        }
        byte g = (byte)(8 + (index - 232) * 10);
        return (g, g, g);
    }

    // Angelehnt an das Windows-Terminal-Schema „Campbell“ – gut lesbar auf dunklem Grund
    private static readonly (byte, byte, byte)[] Base16 =
    {
        (12, 12, 12), (197, 15, 31), (19, 161, 14), (193, 156, 0), (0, 55, 218), (136, 23, 152), (58, 150, 221), (204, 204, 204),
        (118, 118, 118), (231, 72, 86), (22, 198, 12), (249, 241, 165), (59, 120, 255), (180, 0, 158), (97, 214, 214), (242, 242, 242),
    };

    /* ------------------------------------------------------------------ OSC */

    private void Osc()
    {
        var s = _osc.ToString();
        int semi = s.IndexOf(';');
        if (semi <= 0) return;
        if (s[..semi] is "0" or "2")
        {
            Title = s[(semi + 1)..];
            TitleChanged?.Invoke(Title);
        }
    }

    /* ------------------------------------------------------------------ Größe, Reset */

    /// <summary>Neue Größe: Zeilen werden gekürzt bzw. aufgefüllt, der Cursor bleibt auf seiner Zeile.</summary>
    public void Resize(int cols, int rows)
    {
        cols = Math.Max(2, cols);
        rows = Math.Max(2, rows);
        lock (Sync)
        {
            if (cols == Cols && rows == Rows) return;
            foreach (var buf in new[] { _main, _alt })
            {
                if (buf == null) continue;
                for (int k = 0; k < buf.Count; k++)
                {
                    var old = buf[k];
                    if (old.Length == cols) continue;
                    var l = new TermCell[cols];
                    Array.Fill(l, TermCell.Blank);
                    Array.Copy(old, l, Math.Min(old.Length, cols));
                    buf[k] = l;
                }
            }
            int oldCols = Cols;
            Cols = cols;
            // Zeilen: unten leere Zeilen entfernen bzw. aus dem Scrollback nachrücken
            if (rows < Rows)
            {
                int remove = Rows - rows;
                // erst leere Zeilen unterhalb des Cursors weglassen
                int below = Math.Min(remove, Rows - 1 - CursorY);
                foreach (var buf in new[] { _main, _alt })
                    if (buf != null) for (int k = 0; k < below; k++) buf.RemoveAt(buf.Count - 1);
                remove -= below;
                CursorY = Math.Max(0, CursorY - remove);
                if (_alt != null) _alt.RemoveRange(0, Math.Min(remove, _alt.Count - rows));
            }
            else if (rows > Rows)
            {
                int add = rows - Rows;
                foreach (var buf in new[] { _main, _alt })
                {
                    if (buf == null) continue;
                    // unten leere Zeilen anfügen (wie xterm) – der sichtbare Inhalt bleibt oben stehen
                    for (int k = 0; k < add; k++) buf.Add(NewLine());
                }
            }
            Rows = rows;
            while (_main.Count < Rows) _main.Insert(0, NewLine());
            if (_alt != null) while (_alt.Count < Rows) _alt.Add(NewLine());
            _top = 0; _bottom = Rows - 1;
            CursorX = Math.Min(CursorX, Cols - 1);
            CursorY = Math.Clamp(CursorY, 0, Rows - 1);
            _wrapPending = false;
            if (oldCols != cols) ResetTabs();
        }
        Changed?.Invoke();
    }

    private void SoftReset()
    {
        _fg = _bg = -1; _attr = 0;
        _top = 0; _bottom = Rows - 1;
        _originMode = _insertMode = false; _autoWrap = true;
        CursorVisible = true; ApplicationCursorKeys = false;
        _g0LineDrawing = _g1LineDrawing = _shiftOut = false;
    }

    private void Reset()
    {
        SoftReset();
        _alt = null;
        _main = new List<TermCell[]>();
        for (int k = 0; k < Rows; k++) _main.Add(NewLine());
        CursorX = CursorY = 0;
        BracketedPaste = false;
        ResetTabs();
    }

    /* ------------------------------------------------------------------ Text */

    /// <summary>Text eines Bereichs (für Kopieren). Zeilen relativ zum Bildschirm, negativ = Scrollback.</summary>
    public string GetText(int startRow, int startCol, int endRow, int endCol)
    {
        lock (Sync)
        {
            if (startRow > endRow || startRow == endRow && startCol > endCol)
                (startRow, startCol, endRow, endCol) = (endRow, endCol, startRow, startCol);
            var sb = new StringBuilder();
            for (int r = startRow; r <= endRow; r++)
            {
                var line = GetLine(r);
                if (line == null) continue;
                int from = r == startRow ? startCol : 0, to = r == endRow ? endCol : line.Length - 1;
                var part = new StringBuilder();
                for (int x = Math.Max(0, from); x <= Math.Min(to, line.Length - 1); x++) part.Append(line[x].Text ?? " ");
                sb.Append(part.ToString().TrimEnd());
                if (r < endRow) sb.Append(Environment.NewLine);
            }
            return sb.ToString();
        }
    }
}

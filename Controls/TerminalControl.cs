using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NetStuff.Infrastructure;
using NetStuff.Services.Terminal;

namespace NetStuff.Controls;

/// <summary>
/// Zeichnet einen <see cref="TerminalEmulator"/> und leitet Tastatur, Einfügen und Größe weiter.
/// Kopieren: markieren + Strg+Umschalt+C (oder Kontextmenü); Einfügen: Strg+Umschalt+V, Umschalt+Einfg oder Rechtsklick-Menü.
/// Strg+C geht wie in jedem Terminal als Abbruch an den Server.
/// </summary>
public class TerminalControl : FrameworkElement
{
    private TerminalEmulator _term;
    private Typeface _regular, _bold;
    private double _cw, _ch, _baseline;
    private double _fontSize = 14;
    private int _scroll;   // Zeilen nach oben ins Scrollback (0 = unten)
    private bool _renderQueued;
    private (int Row, int Col)? _selStart, _selEnd;   // absolute Zeilen (0 = erste Bildschirmzeile, negativ = Scrollback)
    private bool _selecting;
    private readonly DispatcherTimer _blink;
    private bool _blinkOn = true;

    private static readonly Color DefaultFg = Color.FromRgb(204, 204, 204);
    private static readonly Color DefaultBg = Color.FromRgb(12, 12, 12);
    private static readonly SolidColorBrush BgBrush = Freeze(new SolidColorBrush(DefaultBg));
    private static readonly SolidColorBrush SelBrush = Freeze(new SolidColorBrush(Color.FromArgb(110, 80, 140, 220)));
    private static readonly SolidColorBrush CursorBrush = Freeze(new SolidColorBrush(Color.FromRgb(230, 230, 230)));
    private readonly Dictionary<int, SolidColorBrush> _brushes = new();

    /// <summary>Eingaben, die an den Server gehen.</summary>
    public event Action<string> Input;
    /// <summary>Neue Größe in Zeichen (Spalten, Zeilen).</summary>
    public event Action<int, int> TerminalSizeChanged;

    public TerminalControl()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Cursor = Cursors.IBeam;
        SetFont("Cascadia Mono", 14);
        _blink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _blink.Tick += (_, _) => { _blinkOn = !_blinkOn; InvalidateVisual(); };
        GotKeyboardFocus += (_, _) => { _blinkOn = true; _blink.Start(); InvalidateVisual(); };
        LostKeyboardFocus += (_, _) => { _blink.Stop(); _blinkOn = true; InvalidateVisual(); };

        var menu = new ContextMenu();
        menu.Items.Add(MenuItem(L.T("Kopieren"), "Strg+Umschalt+C", Copy));
        menu.Items.Add(MenuItem(L.T("Einfügen"), "Strg+Umschalt+V", Paste));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(L.T("Alles auswählen"), "", SelectAll));
        menu.Items.Add(MenuItem(L.T("Schrift größer"), "Strg++", () => SetFont(null, _fontSize + 1)));
        menu.Items.Add(MenuItem(L.T("Schrift kleiner"), "Strg+-", () => SetFont(null, _fontSize - 1)));
        ContextMenu = menu;
    }

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    private static MenuItem MenuItem(string header, string gesture, Action action)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture };
        mi.Click += (_, _) => action();
        return mi;
    }

    public TerminalEmulator Terminal
    {
        get => _term;
        set
        {
            if (_term != null) _term.Changed -= OnChanged;
            _term = value;
            _scroll = 0;
            _selStart = _selEnd = null;
            if (_term != null)
            {
                _term.Changed += OnChanged;
                UpdateSize();
            }
            InvalidateVisual();
        }
    }

    public double FontSizePoints => _fontSize;

    public void SetFont(string family, double size)
    {
        _fontSize = Math.Clamp(size, 8, 36);
        var fam = family != null ? new FontFamily(family + ", Consolas, Courier New") : _regular?.FontFamily ?? new FontFamily("Consolas");
        _regular = new Typeface(fam, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _bold = new Typeface(fam, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        var ft = Format("M", _regular, Brushes.White);
        _cw = ft.WidthIncludingTrailingWhitespace;
        _ch = Math.Ceiling(ft.Height);
        _baseline = ft.Baseline;
        UpdateSize();
        InvalidateVisual();
    }

    private FormattedText Format(string text, Typeface tf, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, _fontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void OnChanged()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _renderQueued = false;
            _scroll = 0;   // neue Ausgabe → wieder nach unten
            InvalidateVisual();
        });
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        UpdateSize();
    }

    private void UpdateSize()
    {
        if (_term == null || _cw <= 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        int cols = Math.Max(10, (int)((ActualWidth - 8) / _cw));
        int rows = Math.Max(3, (int)((ActualHeight - 4) / _ch));
        if (cols != _term.Cols || rows != _term.Rows) TerminalSizeChanged?.Invoke(cols, rows);
    }

    /* ------------------------------------------------------------------ Zeichnen */

    private SolidColorBrush Brush(int color, bool fg, bool bold)
    {
        if (color == -1) color = fg ? -2 : -3;
        else if (bold && fg && color < 8) color += 8;   // fett = helle Farbe (wie xterm)
        if (_brushes.TryGetValue(color, out var b)) return b;
        var c = color switch
        {
            -2 => DefaultFg,
            -3 => DefaultBg,
            _ => FromTuple(TerminalEmulator.PaletteColor(color)),
        };
        b = Freeze(new SolidColorBrush(c));
        _brushes[color] = b;
        return b;
    }

    private static Color FromTuple((byte R, byte G, byte B) t) => Color.FromRgb(t.R, t.G, t.B);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_term == null) return;
        const double ox = 4, oy = 2;
        lock (_term.Sync)
        {
            _scroll = Math.Clamp(_scroll, 0, _term.ScrollbackCount);
            for (int r = 0; r < _term.Rows; r++)
            {
                int row = r - _scroll;
                var line = _term.GetLine(row);
                if (line == null) continue;
                double y = oy + r * _ch;
                int x = 0;
                while (x < line.Length)
                {
                    // Lauf gleicher Darstellung zusammenfassen
                    var c0 = line[x];
                    int start = x;
                    var sb = new System.Text.StringBuilder();
                    while (x < line.Length && line[x].Fg == c0.Fg && line[x].Bg == c0.Bg && line[x].Attr == c0.Attr)
                    {
                        sb.Append(line[x].Text ?? " ");
                        x++;
                    }
                    bool inverse = (c0.Attr & CellAttr.Inverse) != 0, bold = (c0.Attr & CellAttr.Bold) != 0;
                    var fg = Brush(c0.Fg, true, bold);
                    var bg = c0.Bg == -1 ? null : Brush(c0.Bg, false, false);
                    if (inverse) (fg, bg) = (bg ?? BgBrush, fg);
                    if (bg != null) dc.DrawRectangle(bg, null, new Rect(ox + start * _cw, y, (x - start) * _cw + 0.5, _ch));
                    var text = sb.ToString();
                    if ((c0.Attr & CellAttr.Hidden) != 0 || string.IsNullOrWhiteSpace(text)) continue;
                    var ft = Format(text, bold ? _bold : _regular, fg);
                    if ((c0.Attr & CellAttr.Underline) != 0) ft.SetTextDecorations(TextDecorations.Underline);
                    if ((c0.Attr & CellAttr.Strike) != 0) ft.SetTextDecorations(TextDecorations.Strikethrough);
                    if ((c0.Attr & CellAttr.Italic) != 0) ft.SetFontStyle(FontStyles.Italic);
                    if ((c0.Attr & CellAttr.Dim) != 0) dc.PushOpacity(0.6);
                    dc.DrawText(ft, new Point(ox + start * _cw, y));
                    if ((c0.Attr & CellAttr.Dim) != 0) dc.Pop();
                }
                DrawSelection(dc, row, y, ox);
            }

            // Cursor (nur wenn unten und sichtbar)
            if (_term.CursorVisible && _scroll + _term.CursorY < _term.Rows)
            {
                var rect = new Rect(ox + _term.CursorX * _cw, oy + (_term.CursorY + _scroll) * _ch, _cw, _ch);
                if (IsKeyboardFocused && _blinkOn) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(200, 230, 230, 230)), null, rect);
                else if (!IsKeyboardFocused) dc.DrawRectangle(null, new Pen(CursorBrush, 1), rect);
            }
        }
    }

    private void DrawSelection(DrawingContext dc, int row, double y, double ox)
    {
        if (_selStart is not { } a || _selEnd is not { } b) return;
        if (b.Row < a.Row || b.Row == a.Row && b.Col < a.Col) (a, b) = (b, a);
        if (row < a.Row || row > b.Row) return;
        int from = row == a.Row ? a.Col : 0, to = row == b.Row ? b.Col : _term.Cols - 1;
        if (to < from) return;
        dc.DrawRectangle(SelBrush, null, new Rect(ox + from * _cw, y, (to - from + 1) * _cw, _ch));
    }

    /* ------------------------------------------------------------------ Maus */

    private (int Row, int Col) Hit(Point p) =>
        ((int)Math.Floor((p.Y - 2) / _ch) - _scroll, Math.Clamp((int)Math.Floor((p.X - 4) / _cw), 0, Math.Max(0, (_term?.Cols ?? 1) - 1)));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_term == null) return;
        var h = Hit(e.GetPosition(this));
        if (e.ClickCount == 2) SelectWord(h);
        else { _selStart = _selEnd = h; _selecting = true; CaptureMouse(); }
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_selecting) return;
        _selEnd = Hit(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_selecting) return;
        _selecting = false;
        ReleaseMouseCapture();
        if (_selStart == _selEnd) _selStart = _selEnd = null;
        InvalidateVisual();
    }

    private void SelectWord((int Row, int Col) h)
    {
        var line = _term.GetLine(h.Row);
        if (line == null) return;
        bool Word(int x) => x >= 0 && x < line.Length && !string.IsNullOrWhiteSpace(line[x].Text) && line[x].Text is not ("\"" or "'" or "(" or ")" or "[" or "]" or "<" or ">");
        int a = h.Col, b = h.Col;
        while (Word(a - 1)) a--;
        while (Word(b + 1)) b++;
        _selStart = (h.Row, a);
        _selEnd = (h.Row, b);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_term == null) return;
        if (Keyboard.Modifiers == ModifierKeys.Control) { SetFont(null, _fontSize + Math.Sign(e.Delta)); e.Handled = true; return; }
        if (_term.IsAltScreen)
        {
            // vim/less im Zweitpuffer: Rad als Pfeiltasten
            var key = e.Delta > 0 ? TermKey.Up : TermKey.Down;
            for (int k = 0; k < 3; k++) Input?.Invoke(TerminalKeys.Encode(key, false, false, false, _term.ApplicationCursorKeys));
        }
        else
        {
            _scroll = Math.Clamp(_scroll + Math.Sign(e.Delta) * 3, 0, _term.ScrollbackCount);
            InvalidateVisual();
        }
        e.Handled = true;
    }

    /* ------------------------------------------------------------------ Tastatur */

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_term == null) return;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift), alt = mods.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (ctrl && shift && key == Key.C) { Copy(); e.Handled = true; return; }
        if (ctrl && shift && key == Key.V || shift && key == Key.Insert) { Paste(); e.Handled = true; return; }
        if (ctrl && key is Key.OemPlus or Key.Add) { SetFont(null, _fontSize + 1); e.Handled = true; return; }
        if (ctrl && key is Key.OemMinus or Key.Subtract) { SetFont(null, _fontSize - 1); e.Handled = true; return; }
        if (shift && key is Key.PageUp or Key.PageDown && !_term.IsAltScreen)
        {
            _scroll = Math.Clamp(_scroll + (key == Key.PageUp ? 1 : -1) * Math.Max(1, _term.Rows - 2), 0, _term.ScrollbackCount);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        var tk = key switch
        {
            Key.Up => TermKey.Up, Key.Down => TermKey.Down, Key.Left => TermKey.Left, Key.Right => TermKey.Right,
            Key.Home => TermKey.Home, Key.End => TermKey.End, Key.PageUp => TermKey.PageUp, Key.PageDown => TermKey.PageDown,
            Key.Insert => TermKey.Insert, Key.Delete => TermKey.Delete,
            Key.F1 => TermKey.F1, Key.F2 => TermKey.F2, Key.F3 => TermKey.F3, Key.F4 => TermKey.F4, Key.F5 => TermKey.F5, Key.F6 => TermKey.F6,
            Key.F7 => TermKey.F7, Key.F8 => TermKey.F8, Key.F9 => TermKey.F9, Key.F10 => TermKey.F10, Key.F11 => TermKey.F11, Key.F12 => TermKey.F12,
            Key.Enter => TermKey.Enter, Key.Tab => TermKey.Tab, Key.Back => TermKey.Backspace, Key.Escape => TermKey.Escape,
            _ => TermKey.None,
        };
        if (tk != TermKey.None)
        {
            Send(TerminalKeys.Encode(tk, shift, alt, ctrl, _term.ApplicationCursorKeys));
            e.Handled = true;
            return;
        }

        // Strg + Taste → Steuerzeichen (AltGr = Strg+Alt unter Windows: als Text durchlassen)
        if (ctrl && !alt)
        {
            char? c = key switch
            {
                >= Key.A and <= Key.Z => (char)('a' + (key - Key.A)),
                Key.Space => ' ',
                Key.OemOpenBrackets => '[',
                Key.Oem5 => '\\',
                Key.Oem6 => ']',
                >= Key.D2 and <= Key.D8 => (char)('2' + (key - Key.D2)),
                _ => null,
            };
            if (c is { } ch && TerminalKeys.Control(ch) is { } s) { Send(s); e.Handled = true; return; }
        }

        // Alt + Buchstabe → ESC + Buchstabe (Emacs/bash: Alt+B, Alt+F …)
        if (alt && !ctrl && key is >= Key.A and <= Key.Z)
        {
            var ch = (char)((shift ? 'A' : 'a') + (key - Key.A));
            Send("\x1b" + ch);
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (_term == null || string.IsNullOrEmpty(e.Text)) return;
        // Steuerzeichen kommen bereits über OnPreviewKeyDown
        if (e.Text.Length == 1 && (e.Text[0] < 0x20 || e.Text[0] == 0x7f)) { e.Handled = true; return; }
        Send(e.Text);
        e.Handled = true;
    }

    private void Send(string s)
    {
        if (string.IsNullOrEmpty(s)) return;
        _selStart = _selEnd = null;
        if (_scroll != 0) { _scroll = 0; InvalidateVisual(); }
        Input?.Invoke(s);
    }

    /* ------------------------------------------------------------------ Zwischenablage */

    public void Copy()
    {
        if (_term == null || _selStart is not { } a || _selEnd is not { } b) return;
        var text = _term.GetText(a.Row, a.Col, b.Row, b.Col);
        if (!string.IsNullOrEmpty(text)) try { Clipboard.SetText(text); } catch { }
    }

    public void Paste()
    {
        if (_term == null) return;
        string text;
        try { text = Clipboard.GetText(); } catch { return; }
        if (!string.IsNullOrEmpty(text)) Send(TerminalKeys.Paste(text, _term.BracketedPaste));
    }

    public void SelectAll()
    {
        if (_term == null) return;
        _selStart = (-_term.ScrollbackCount, 0);
        _selEnd = (_term.Rows - 1, _term.Cols - 1);
        InvalidateVisual();
    }
}

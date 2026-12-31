using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using NetStuff.Services.Terminal;

namespace NetStuff.Ui.Controls;

/// <summary>
/// Zeichnet einen <see cref="TerminalEmulator"/> (Avalonia: macOS, iOS) und leitet Tastatur, Einfügen und Größe weiter.
/// Mac: ⌘C/⌘V kopieren/einfügen, Ctrl+Taste = Steuerzeichen, Option bleibt für Sonderzeichen (@, |, ~ …).
/// Windows/Linux: Strg+Umschalt+C/V.
/// </summary>
public class TerminalView : Control
{
    private TerminalEmulator _term;
    private Typeface _regular, _bold;
    private double _cw, _ch;
    private double _fontSize = OperatingSystem.IsIOS() ? 12 : 13;
    private int _scroll;
    private bool _renderQueued;
    private (int Row, int Col)? _selStart, _selEnd;
    private bool _selecting;
    private readonly DispatcherTimer _blink;
    private bool _blinkOn = true;

    private static readonly Color DefaultFg = Color.FromRgb(204, 204, 204);
    private static readonly Color DefaultBg = Color.FromRgb(12, 12, 12);
    private static readonly IBrush BgBrush = new SolidColorBrush(DefaultBg).ToImmutable();
    private static readonly IBrush SelBrush = new SolidColorBrush(Color.FromArgb(110, 80, 140, 220)).ToImmutable();
    private static readonly IBrush CursorFill = new SolidColorBrush(Color.FromArgb(200, 230, 230, 230)).ToImmutable();
    private static readonly IPen CursorPen = new Pen(new SolidColorBrush(Color.FromRgb(230, 230, 230)).ToImmutable(), 1);
    private readonly Dictionary<int, IBrush> _brushes = new();

    public event Action<string> Input;
    public event Action<int, int> TerminalSizeChanged;

    public TerminalView()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        SetFont(_fontSize);
        _blink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _blink.Tick += (_, _) => { _blinkOn = !_blinkOn; InvalidateVisual(); };
        GotFocus += (_, _) => { _blinkOn = true; _blink.Start(); InvalidateVisual(); };
        LostFocus += (_, _) => { _blink.Stop(); _blinkOn = true; InvalidateVisual(); };
        SizeChanged += (_, _) => UpdateSize();

        bool mac = OperatingSystem.IsMacOS() || OperatingSystem.IsIOS();
        var menu = new ContextMenu();
        menu.Items.Add(Item(L.T("Kopieren"), mac ? "⌘C" : "Strg+Umschalt+C", () => _ = CopyAsync()));
        menu.Items.Add(Item(L.T("Einfügen"), mac ? "⌘V" : "Strg+Umschalt+V", () => _ = PasteAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(L.T("Alles auswählen"), "", SelectAll));
        menu.Items.Add(Item(L.T("Schrift größer"), mac ? "⌘+" : "Strg++", () => SetFont(_fontSize + 1)));
        menu.Items.Add(Item(L.T("Schrift kleiner"), mac ? "⌘-" : "Strg+-", () => SetFont(_fontSize - 1)));
        ContextMenu = menu;
    }

    private static MenuItem Item(string header, string gesture, Action action)
    {
        var mi = new MenuItem { Header = string.IsNullOrEmpty(gesture) ? header : $"{header}    {gesture}" };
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

    public void SetFont(double size)
    {
        _fontSize = Math.Clamp(size, 8, 36);
        var family = new FontFamily("Cascadia Mono, Menlo, SF Mono, Consolas, Courier New, monospace");
        _regular = new Typeface(family, FontStyle.Normal, FontWeight.Normal);
        _bold = new Typeface(family, FontStyle.Normal, FontWeight.Bold);
        var ft = Format("MMMMMMMMMM", _regular, Brushes.White);
        _cw = ft.WidthIncludingTrailingWhitespace / 10;
        _ch = Math.Ceiling(ft.Height);
        UpdateSize();
        InvalidateVisual();
    }

    private FormattedText Format(string text, Typeface tf, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, _fontSize, brush);

    private void OnChanged()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _renderQueued = false;
            _scroll = 0;
            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    private void UpdateSize()
    {
        if (_term == null || _cw <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        int cols = Math.Max(10, (int)((Bounds.Width - 8) / _cw));
        int rows = Math.Max(3, (int)((Bounds.Height - 4) / _ch));
        if (cols != _term.Cols || rows != _term.Rows) TerminalSizeChanged?.Invoke(cols, rows);
    }

    /* ------------------------------------------------------------------ Zeichnen */

    private IBrush Brush(int color, bool fg, bool bold)
    {
        if (color == -1) color = fg ? -2 : -3;
        else if (bold && fg && color < 8) color += 8;
        if (_brushes.TryGetValue(color, out var b)) return b;
        var c = color switch
        {
            -2 => DefaultFg,
            -3 => DefaultBg,
            _ => FromTuple(TerminalEmulator.PaletteColor(color)),
        };
        b = new SolidColorBrush(c).ToImmutable();
        _brushes[color] = b;
        return b;
    }

    private static Color FromTuple((byte R, byte G, byte B) t) => Color.FromRgb(t.R, t.G, t.B);

    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Infrastructure.DescribedPeer(this, () => L.T("Terminal"));

    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(BgBrush, new Rect(Bounds.Size));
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
                    if (bg != null) dc.FillRectangle(bg, new Rect(ox + start * _cw, y, (x - start) * _cw + 0.5, _ch));
                    var text = sb.ToString();
                    if ((c0.Attr & CellAttr.Hidden) != 0 || string.IsNullOrWhiteSpace(text)) continue;
                    var ft = Format(text, bold ? _bold : _regular, fg);
                    if ((c0.Attr & CellAttr.Underline) != 0) ft.SetTextDecorations(TextDecorations.Underline);
                    if ((c0.Attr & CellAttr.Strike) != 0) ft.SetTextDecorations(TextDecorations.Strikethrough);
                    if ((c0.Attr & CellAttr.Italic) != 0) ft.SetFontStyle(FontStyle.Italic);
                    using (dc.PushOpacity((c0.Attr & CellAttr.Dim) != 0 ? 0.6 : 1))
                        dc.DrawText(ft, new Point(ox + start * _cw, y));
                }
                DrawSelection(dc, row, y, ox);
            }

            if (_term.CursorVisible && _scroll + _term.CursorY < _term.Rows)
            {
                var rect = new Rect(ox + _term.CursorX * _cw, oy + (_term.CursorY + _scroll) * _ch, _cw, _ch);
                if (IsFocused && _blinkOn) dc.FillRectangle(CursorFill, rect);
                else if (!IsFocused) dc.DrawRectangle(null, CursorPen, rect);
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
        dc.FillRectangle(SelBrush, new Rect(ox + from * _cw, y, (to - from + 1) * _cw, _ch));
    }

    /* ------------------------------------------------------------------ Zeiger */

    private (int Row, int Col) Hit(Point p) =>
        ((int)Math.Floor((p.Y - 2) / _ch) - _scroll, Math.Clamp((int)Math.Floor((p.X - 4) / _cw), 0, Math.Max(0, (_term?.Cols ?? 1) - 1)));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_term == null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var h = Hit(e.GetPosition(this));
        if (e.ClickCount == 2) SelectWord(h);
        else { _selStart = _selEnd = h; _selecting = true; e.Pointer.Capture(this); }
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_selecting) return;
        _selEnd = Hit(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_selecting) return;
        _selecting = false;
        e.Pointer.Capture(null);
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

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_term == null) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)) { SetFont(_fontSize + Math.Sign(e.Delta.Y)); e.Handled = true; return; }
        int steps = Math.Max(1, (int)Math.Round(Math.Abs(e.Delta.Y) * 3));
        if (_term.IsAltScreen)
        {
            var key = e.Delta.Y > 0 ? TermKey.Up : TermKey.Down;
            for (int k = 0; k < steps; k++) Input?.Invoke(TerminalKeys.Encode(key, false, false, false, _term.ApplicationCursorKeys));
        }
        else
        {
            _scroll = Math.Clamp(_scroll + Math.Sign(e.Delta.Y) * steps, 0, _term.ScrollbackCount);
            InvalidateVisual();
        }
        e.Handled = true;
    }

    /* ------------------------------------------------------------------ Tastatur */

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_term == null) { base.OnKeyDown(e); return; }
        var m = e.KeyModifiers;
        bool ctrl = m.HasFlag(KeyModifiers.Control), shift = m.HasFlag(KeyModifiers.Shift), alt = m.HasFlag(KeyModifiers.Alt), meta = m.HasFlag(KeyModifiers.Meta);
        bool mac = OperatingSystem.IsMacOS() || OperatingSystem.IsIOS();
        var key = e.Key;

        // Kopieren/Einfügen/Schrift: Mac mit ⌘, sonst Strg+Umschalt
        bool cmd = mac ? meta : ctrl && shift;
        if (cmd && key == Key.C) { _ = CopyAsync(); e.Handled = true; return; }
        if (cmd && key == Key.V || !mac && shift && key == Key.Insert) { _ = PasteAsync(); e.Handled = true; return; }
        if ((mac ? meta : ctrl) && key is Key.OemPlus or Key.Add) { SetFont(_fontSize + 1); e.Handled = true; return; }
        if ((mac ? meta : ctrl) && key is Key.OemMinus or Key.Subtract) { SetFont(_fontSize - 1); e.Handled = true; return; }
        if (mac && meta && key == Key.A) { SelectAll(); e.Handled = true; return; }
        if (mac && meta) { base.OnKeyDown(e); return; }   // andere ⌘-Kürzel der App überlassen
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
            // Mac: Option ist eine Zeichentaste, kein Meta – nur bei Sondertasten als Modifikator weitergeben
            Send(TerminalKeys.Encode(tk, shift, alt, ctrl, _term.ApplicationCursorKeys));
            e.Handled = true;
            return;
        }

        if (ctrl && !alt)
        {
            char? c = key switch
            {
                >= Key.A and <= Key.Z => (char)('a' + (key - Key.A)),
                Key.Space => ' ',
                Key.OemOpenBrackets => '[',
                Key.OemPipe or Key.OemBackslash => '\\',
                Key.OemCloseBrackets => ']',
                >= Key.D2 and <= Key.D8 => (char)('2' + (key - Key.D2)),
                _ => null,
            };
            if (c is { } ch && TerminalKeys.Control(ch) is { } s) { Send(s); e.Handled = true; return; }
        }

        // Windows/Linux: Alt+Buchstabe → ESC + Buchstabe (am Mac erzeugt Option Sonderzeichen)
        if (!mac && alt && !ctrl && key is >= Key.A and <= Key.Z)
        {
            Send("\x1b" + (char)((shift ? 'A' : 'a') + (key - Key.A)));
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_term == null || string.IsNullOrEmpty(e.Text)) return;
        if (e.Text.Length == 1 && (e.Text[0] < 0x20 || e.Text[0] == 0x7f)) { e.Handled = true; return; }
        Send(e.Text);
        e.Handled = true;
    }

    /// <summary>Eingabe von außen (iOS-Tastenleiste).</summary>
    public void Send(string s)
    {
        if (string.IsNullOrEmpty(s)) return;
        _selStart = _selEnd = null;
        if (_scroll != 0) { _scroll = 0; InvalidateVisual(); }
        Input?.Invoke(s);
    }

    /* ------------------------------------------------------------------ Zwischenablage */

    public async Task CopyAsync()
    {
        if (_term == null || _selStart is not { } a || _selEnd is not { } b) return;
        var text = _term.GetText(a.Row, a.Col, b.Row, b.Col);
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (!string.IsNullOrEmpty(text) && clip != null) await clip.SetTextAsync(text);
    }

    public async Task PasteAsync()
    {
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (_term == null || clip == null) return;
        var text = await clip.TryGetTextAsync();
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

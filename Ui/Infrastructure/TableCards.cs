using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using NetStuff.Infrastructure;
using NetStuff.Ui.Controls;
using NetStuff.Ui.Views;

namespace NetStuff.Ui.Infrastructure;

/// <summary>
/// Schmale Bildschirme: zu jeder Tabelle (DataGrid) wird automatisch eine Kartenliste daneben gelegt und statt der Tabelle gezeigt –
/// kein waagrechtes Scrollen, kein Scrollbereich in der Seite. Die Karten entstehen aus den Spalten:
/// <list type="bullet">
/// <item>Spalten ohne Überschrift (Statuspunkt, Symbol) stehen links neben dem Titel, die erste Spalte mit Überschrift ist der Titel.</item>
/// <item>Danach bis zu <see cref="MaxRows"/> Spalten als „Name: Wert“ (bei <c>l:Responsive.Priority</c> die wichtigsten), leere Werte fallen weg.</item>
/// <item>Vorlagen-Spalten (Balken, Häkchen, farbige Werte) werden unverändert in der Karte gezeigt.</item>
/// <item>Antippen öffnet die Detailansicht mit allen Spalten; Knöpfe sind <c>l:Responsive.OpenLabel</c> (= Doppelklick)
/// und alle Einträge des Kontextmenüs der Tabelle. Vorher wird die Zeile in der Tabelle ausgewählt, damit die vorhandenen Handler greifen.</item>
/// </list>
/// Ausnahmen: <c>Classes="WideOnly"</c> (Ansicht bringt eigene Karten mit) oder <c>"NoCards"</c>.
/// Die Sichtbarkeit, die die Ansicht selbst für die Tabelle setzt (z. B. erst nach einem Ergebnis), gilt auch für die Karten.
/// </summary>
public static class TableCards
{
    public const int MaxRows = 6;

    private sealed class State
    {
        public CardTable Cards;
        public bool WantVisible;
        public bool Compact;
        public bool Guard;
    }

    private static readonly ConditionalWeakTable<DataGrid, State> States = new();

    public static void Apply(DataGrid dg, bool compact)
    {
        if (dg.Classes.Contains("WideOnly") || dg.Classes.Contains("NoCards")) return;
        if (!States.TryGetValue(dg, out var s))
        {
            if (!compact) return;
            s = Attach(dg);
            if (s == null) return;
        }
        s.Compact = compact;
        Sync(dg, s);
    }

    private static void Sync(DataGrid dg, State s)
    {
        s.Guard = true;
        try
        {
            dg.IsVisible = !s.Compact && s.WantVisible;
            s.Cards.IsVisible = s.Compact && s.WantVisible;
        }
        finally { s.Guard = false; }
    }

    private static State Attach(DataGrid dg)
    {
        var cards = new CardTable(dg);
        if (!Insert(dg, cards)) return null;
        var s = new State { Cards = cards, WantVisible = dg.IsVisible };
        States.Add(dg, s);
        dg.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && !s.Guard)
            {
                s.WantVisible = dg.IsVisible;
                Sync(dg, s);
            }
            else if (e.Property == DataGrid.ItemsSourceProperty)
                cards.SetSource(dg.ItemsSource);
        };
        return s;
    }

    /// <summary>Legt die Karten an dieselbe Stelle wie die Tabelle (gleiche Grid-Zelle, Dock-Seite, Rand).</summary>
    private static bool Insert(DataGrid dg, Control cards)
    {
        cards.Margin = dg.Margin;
        switch (dg.Parent)
        {
            case Panel p:
                Grid.SetRow(cards, Grid.GetRow(dg));
                Grid.SetColumn(cards, Grid.GetColumn(dg));
                Grid.SetRowSpan(cards, Grid.GetRowSpan(dg));
                Grid.SetColumnSpan(cards, Grid.GetColumnSpan(dg));
                DockPanel.SetDock(cards, DockPanel.GetDock(dg));
                p.Children.Insert(p.Children.IndexOf(dg) + 1, cards);
                return true;
            case ContentControl cc when ReferenceEquals(cc.Content, dg):
                cc.Content = null;
                cc.Content = new Grid { Children = { dg, cards } };
                return true;
            case Decorator d when ReferenceEquals(d.Child, dg):
                d.Child = null;
                d.Child = new Grid { Children = { dg, cards } };
                return true;
            default:
                return false;
        }
    }

    /* ------------------------------------------------------------------ Karte */

    internal static string HeaderOf(DataGridColumn c) => c.Header switch
    {
        null => "",
        string s => s,
        TextBlock tb => tb.Text ?? "",
        var o => o.ToString() ?? "",
    };

    /// <summary>Spalten, die die Ansicht zeigt (Spalten mit Priorität blendet Responsive je nach Breite aus – die zählen immer).</summary>
    private static List<DataGridColumn> ShownColumns(DataGrid dg) =>
        dg.Columns.Where(c => c.IsVisible || Responsive.GetPriority(c) > 0).OrderBy(c => c.DisplayIndex).ToList();

    private static string Role(DataGridColumn c) => Responsive.GetCard(c);

    private static DataGridColumn TitleColumn(List<DataGridColumn> cols) =>
        cols.FirstOrDefault(c => Role(c) == "Title") ?? cols.FirstOrDefault(c => HeaderOf(c) != "" && Role(c) is null);

    internal static Control BuildCard(DataGrid dg, object item)
    {
        var cols = ShownColumns(dg);
        var titleCol = TitleColumn(cols);
        var icons = cols.Where(c => c != titleCol && (Role(c) == "Icon" || (HeaderOf(c) == "" && Role(c) == null))).ToList();
        var rest = cols.Where(c => c != titleCol && !icons.Contains(c) && Role(c) != "Hide").ToList();
        // Wichtigste Spalten: Priorität 0 vor 1 vor 2 …, sonst Reihenfolge der Tabelle
        var shown = rest.Select((c, i) => (c, i)).OrderBy(x => Responsive.GetPriority(x.c)).ThenBy(x => x.i).Take(MaxRows)
            .OrderBy(x => x.i).Select(x => x.c).ToList();

        var head = new DockPanel();
        foreach (var c in icons)
            if (Value(c, item, inCard: true) is { } icon)
            {
                icon.VerticalAlignment = VerticalAlignment.Center;
                icon.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(icon, Dock.Left);
                head.Children.Add(icon);
            }
        if (titleCol != null && Value(titleCol, item, inCard: true, title: true) is { } title)
            head.Children.Add(title);

        var stack = new StackPanel { Spacing = 3 };
        stack.Children.Add(head);
        foreach (var c in shown)
        {
            var v = Value(c, item, inCard: true);
            if (v == null) continue;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var label = new TextBlock
            {
                Text = HeaderOf(c), Classes = { "Status" }, Margin = new Thickness(0, 0, 10, 0), MinWidth = 70, MaxWidth = 130,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(v, 1);
            row.Children.Add(label);
            row.Children.Add(v);
            if (v is TextBlock tb) HideWhenEmpty(tb, row);
            stack.Children.Add(row);
        }
        return new Border { Classes = { "Card" }, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14, 10), Cursor = new Cursor(StandardCursorType.Hand), Child = stack, DataContext = item };
    }

    /// <summary>Wert einer Spalte als Steuerelement: Textspalten als TextBlock mit derselben Bindung, Vorlagen-Spalten über ihre Zellvorlage.</summary>
    private static Control Value(DataGridColumn c, object item, bool inCard, bool title = false)
    {
        switch (c)
        {
            case DataGridBoundColumn { Binding: { } b }:
                var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, DataContext = item };
                if (title) { tb.FontSize = 15.5; tb.FontWeight = FontWeight.SemiBold; }
                else if (inCard) tb.MaxLines = 3;
                if (c is DataGridCheckBoxColumn)
                {
                    var cb = new CheckBox { IsEnabled = false, DataContext = item, MinHeight = 0 };
                    cb.Bind(ToggleButton.IsCheckedProperty, b);
                    return cb;
                }
                tb.Bind(TextBlock.TextProperty, b);
                return tb;
            case DataGridTemplateColumn { CellTemplate: { } t }:
                var ctl = t.Build(item);
                if (ctl == null) return null;
                ctl.DataContext = item;
                ctl.HorizontalAlignment = HorizontalAlignment.Left;
                ctl.Margin = default; // Zellabstand der Tabelle passt nicht in Karte/Details
                return ctl;
            default:
                return null;
        }
    }

    private static void HideWhenEmpty(TextBlock tb, Control row)
    {
        void Update() => row.IsVisible = !string.IsNullOrWhiteSpace(tb.Text);
        tb.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) Update(); };
        Update();
    }

    /* ------------------------------------------------------------------ Detailansicht */

    internal static void ShowDetails(DataGrid dg, object item)
    {
        var main = dg.FindAncestorOfType<MainView>();
        if (main == null) return;
        // Zeile auswählen, damit Kontextmenü- und Doppelklick-Handler der Ansicht mit SelectedItem arbeiten
        dg.SelectedItem = item;

        var cols = ShownColumns(dg);
        var titleCol = TitleColumn(cols);
        var rows = new List<(string, object)>();
        foreach (var c in cols)
        {
            if (c == titleCol && c is DataGridBoundColumn) continue; // steht schon als Überschrift da
            var name = HeaderOf(c);
            var v = Value(c, item, inCard: false);
            if (v == null) continue;
            if (name == "" && rows.Count == 0) name = " ";
            rows.Add((name, v is TextBlock tb ? (object)tb.Text : v));
        }
        var title = titleCol != null && Value(titleCol, item, false) is TextBlock t ? t.Text : "";

        var actions = new List<(string, Action)>();
        var open = Responsive.GetOpenLabel(dg);
        if (!string.IsNullOrEmpty(open))
            actions.Add((open, () =>
            {
                dg.SelectedItem = item;
                dg.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
            }));
        if (dg.ContextMenu is { } menu)
            foreach (var mi in menu.Items.OfType<MenuItem>().Where(m => m.IsVisible && m.IsEnabled && m.Items.Count == 0))
            {
                var label = mi.Header?.ToString()?.TrimEnd('…', ' ', '.') ?? "";
                if (label == "" || label == L.T("Details")) continue;
                actions.Add((label, () =>
                {
                    dg.SelectedItem = item;
                    mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mi));
                }));
            }
        main.ShowSheet(string.IsNullOrWhiteSpace(title) ? " " : title, rows, actions);
    }

    /* ------------------------------------------------------------------ Kartenliste mit „Weitere anzeigen“ */

    /// <summary>Kartenliste zu einer Tabelle. Zeigt zuerst <see cref="PageSize"/> Einträge (Speicher-Checker, Verlauf können sehr lang sein).</summary>
    private sealed class CardTable : StackPanel
    {
        public const int PageSize = 100;

        private readonly DataGrid _dg;
        private readonly CardList _list = new();
        private readonly Button _more = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 8, 8) };
        private readonly ObservableCollection<object> _items = new();
        private IEnumerable _source;
        private int _limit = PageSize;

        public CardTable(DataGrid dg)
        {
            _dg = dg;
            IsVisible = false;
            _list.ItemsSource = _items;
            _list.ItemTemplate = new FuncDataTemplate<object>((item, _) => item == null ? null : BuildCard(_dg, item), supportsRecycling: false);
            _list.ItemTapped += item => ShowDetails(_dg, item);
            _more.Click += (_, _) => { _limit += PageSize; Refill(); };
            Children.Add(_list);
            Children.Add(_more);
            SetSource(dg.ItemsSource);
            // Ausgewählte Zeile auch in den Karten zeigen (Knöpfe außerhalb der Tabelle arbeiten mit der Auswahl)
            dg.SelectionChanged += (_, _) => MarkSelected();
            _list.ContainerPrepared += (_, _) => MarkSelected();
        }

        private void MarkSelected()
        {
            if (_list.ItemsPanelRoot == null) return;
            var sel = _dg.SelectedItems?.Cast<object>().ToHashSet() ?? new HashSet<object>();
            foreach (var c in _list.ItemsPanelRoot.Children)
                if (c is ContentPresenter { Child: Border b } cp)
                    b.Classes.Set("Selected", cp.Content != null && sel.Contains(cp.Content));
        }

        public void SetSource(IEnumerable source)
        {
            if (_source is INotifyCollectionChanged old) old.CollectionChanged -= Source_Changed;
            _source = source;
            if (_source is INotifyCollectionChanged now) now.CollectionChanged += Source_Changed;
            _limit = PageSize;
            _items.Clear();
            Refill();
        }

        private void Source_Changed(object sender, NotifyCollectionChangedEventArgs e)
        {
            // Häufigster Fall (Scan, Ping, Protokoll): hinten anhängen – ohne alle Karten neu zu bauen
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null && e.NewStartingIndex >= 0 && e.NewStartingIndex <= _items.Count)
            {
                int i = e.NewStartingIndex;
                foreach (var it in e.NewItems)
                    if (i < _limit) _items.Insert(i++, it);
            }
            else if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems != null && e.OldStartingIndex >= 0)
            {
                for (int k = 0; k < e.OldItems.Count && e.OldStartingIndex < _items.Count; k++) _items.RemoveAt(e.OldStartingIndex);
            }
            else _items.Clear();
            Refill();
        }

        /// <summary>Gleicht die gezeigten Karten mit den ersten <c>_limit</c> Einträgen der Quelle ab.</summary>
        private void Refill()
        {
            var all = _source?.Cast<object>().ToList() ?? new List<object>();
            int n = Math.Min(all.Count, _limit);
            // Abweichungen (Ersetzen, Verschieben) → ab der ersten Abweichung neu
            int same = 0;
            while (same < n && same < _items.Count && ReferenceEquals(_items[same], all[same])) same++;
            while (_items.Count > same) _items.RemoveAt(_items.Count - 1);
            for (int i = same; i < n; i++) _items.Add(all[i]);
            int left = all.Count - n;
            _more.IsVisible = left > 0;
            _more.Content = L.F("Weitere {0} anzeigen", Math.Min(left, PageSize).ToString()) + (left > PageSize ? L.F(" (von {0})", left.ToString()) : "");
        }
    }
}

using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace NetStuff.Ui.Infrastructure;

/// <summary>
/// Anpassung an schmale Bildschirme (iPhone, iPad im geteilten Bildschirm) – umkehrbar beim Drehen/Vergrößern:
/// <list type="bullet">
/// <item>Grids mit <c>Classes="responsive"</c> (eine Zeile, mehrere Spalten) werden untereinander angeordnet.</item>
/// <item>Ebenso einzeilige Grids mit Karten nebeneinander, Text links und Knöpfen rechts, oder Fortschrittsbalken + Statuszeile.</item>
/// <item>Breite Eingabefelder (ab 200) füllen die Zeile, andere werden höchstens auf die Bildschirmbreite gekürzt.</item>
/// <item>Tabellen: „Rest“-Spalten (Width="*") bekommen eine feste Breite, damit die Tabelle waagrecht scrollt statt zu stauchen.</item>
/// <item>Elemente mit <c>Classes="WideOnly"</c> bzw. <c>"NarrowOnly"</c> erscheinen nur breit bzw. schmal (z. B. Tabelle ↔ Kartenliste).</item>
/// <item>Tabellenspalten mit <c>l:Responsive.Priority</c> &gt; 0 werden ausgeblendet, wenn die Tabelle nicht mehr in die Breite passt
/// (höhere Zahl = verschwindet zuerst); so muss man nicht waagrecht scrollen.</item>
/// <item>Alle übrigen Tabellen werden schmal automatisch als Kartenliste gezeigt, siehe <see cref="TableCards"/>.</item>
/// </list>
/// </summary>
public static class Responsive
{
    /// <summary>Wichtigkeit einer Tabellenspalte: 0 = immer sichtbar, sonst wird sie bei Platzmangel ab der höchsten Zahl ausgeblendet.</summary>
    public static readonly AttachedProperty<int> PriorityProperty =
        AvaloniaProperty.RegisterAttached<DataGridColumn, int>("Priority", typeof(Responsive));

    public static int GetPriority(DataGridColumn c) => c.GetValue(PriorityProperty);
    public static void SetPriority(DataGridColumn c, int value) => c.SetValue(PriorityProperty, value);

    /// <summary>Rolle einer Spalte in der Kartenansicht (<see cref="TableCards"/>): <c>Title</c>, <c>Icon</c> (links neben dem Titel) oder <c>Hide</c> (nur in den Details).</summary>
    public static readonly AttachedProperty<string> CardProperty =
        AvaloniaProperty.RegisterAttached<DataGridColumn, string>("Card", typeof(Responsive));

    public static string GetCard(DataGridColumn c) => c.GetValue(CardProperty);
    public static void SetCard(DataGridColumn c, string value) => c.SetValue(CardProperty, value);

    /// <summary>Beschriftung der Doppelklick-Aktion einer Tabelle (z. B. „Erneut ausführen“) – erster Knopf in der Detailansicht der Karten.</summary>
    public static readonly AttachedProperty<string> OpenLabelProperty =
        AvaloniaProperty.RegisterAttached<DataGrid, string>("OpenLabel", typeof(Responsive));

    public static string GetOpenLabel(DataGrid g) => g.GetValue(OpenLabelProperty);
    public static void SetOpenLabel(DataGrid g, string value) => g.SetValue(OpenLabelProperty, value);

    private static readonly ConditionalWeakTable<DataGrid, object> FitHooked = new();

    private sealed class SavedGrid
    {
        public List<GridLength> Columns;
        public List<GridLength> Rows;
        public List<(Control Child, int Column, int Row, int ColumnSpan, Thickness Margin)> Children;
    }

    private static readonly ConditionalWeakTable<Grid, SavedGrid> Grids = new();
    private static readonly ConditionalWeakTable<DataGridColumn, object> Columns = new();

    private static readonly ConditionalWeakTable<Control, object> Widths = new();
    private static readonly ConditionalWeakTable<WrapPanel, object> Spaced = new();

    public static void Apply(Control root, bool compact, double width = 0)
    {
        if (root == null) return;
        // Zuerst die Karten zu den Tabellen anlegen, damit sie beim Untereinander-Anordnen mitwandern
        foreach (var dg in root.GetLogicalDescendants().OfType<DataGrid>().ToList())
            TableCards.Apply(dg, compact);
        foreach (var c in root.GetLogicalDescendants().OfType<Control>().ToList())
        {
            if (c.Classes.Contains("WideOnly")) c.IsVisible = !compact;
            else if (c.Classes.Contains("NarrowOnly")) c.IsVisible = compact;
        }
        foreach (var g in root.GetLogicalDescendants().OfType<Grid>().Where(ShouldStack).ToList())
            if (compact) Stack(g); else Restore(g);
        foreach (var dg in root.GetLogicalDescendants().OfType<DataGrid>().ToList())
            ApplyDataGrid(dg, compact);
        // Beschriftungen nicht an das Feld darüber kleben, wenn eine Zeile umbricht
        foreach (var w in root.GetLogicalDescendants().OfType<WrapPanel>().ToList())
        {
            if (compact && w.LineSpacing == 0 && (w.Children.OfType<StackPanel>().Any() || w.Children.OfType<Button>().Count() > 1)   // auch CheckBox
                 && w.Children.All(c => c.Margin.Bottom < 4)) { w.LineSpacing = 8; Spaced.AddOrUpdate(w, true); }
            else if (!compact && Spaced.TryGetValue(w, out _)) { w.LineSpacing = 0; Spaced.Remove(w); }
        }
        // Feldbreite höchstens Bildschirm minus Ränder (Seite 2×12, Karte 2×16, etwas Luft)
        double max = Math.Max(160, width - 80);
        foreach (var c in root.GetLogicalDescendants().OfType<Control>().Where(c => c is TextBox or ComboBox or NumericUpDown).ToList())
        {
            if (compact)
            {
                if (!Widths.TryGetValue(c, out var orig))
                {
                    if (double.IsNaN(c.Width) || (c.Width <= max && (c is NumericUpDown || c.Width < 200))) continue;
                    Widths.Add(c, orig = c.Width);
                }
                // Feld mit Knopf daneben („…“): Platz für den Knopf lassen
                double room = c.Parent is StackPanel { Orientation: Avalonia.Layout.Orientation.Horizontal } ? max - 70 : max;
                c.Width = c is NumericUpDown || (double)orig < 200 ? Math.Min((double)orig, room) : room;
            }
            else if (Widths.TryGetValue(c, out var w))
            {
                Widths.Remove(c);
                c.Width = (double)w;
            }
        }
    }

    /// <summary>Schmale Ansicht: Braucht die Ansicht eine feste Höhe (Tabelle, Protokollfeld, Diagramm) oder darf sie so hoch wie ihr Inhalt werden?</summary>
    public static bool NeedsFixedHeight(Control root)
    {
        // Unsichtbare Teile (z. B. die Tabelle, während die Kartenliste gezeigt wird) zählen nicht
        var all = root.GetLogicalDescendants().OfType<Control>().Where(c => c.IsVisible && c.GetLogicalAncestors().OfType<Control>().All(a => a.IsVisible)).ToList();
        if (all.Any(c => c is Controls.CardList)) return false; // Kartenliste wächst mit der Seite
        bool hasTable = all.Any(c => c is DataGrid or ListBox || c is TextBox { AcceptsReturn: true });
        bool hasScroll = all.OfType<ScrollViewer>().Any();
        return hasTable || !hasScroll;
    }

    /// <summary>
    /// Einzeilige Grids mit mehreren Spalten, die schmal untereinander gehören: ausdrücklich markierte,
    /// Karten nebeneinander, oder Text links + Knopfleiste rechts (sonst wird der Text Buchstabe für Buchstabe umbrochen).
    /// </summary>
    private static bool ShouldStack(Grid g)
    {
        if (g.Classes.Contains("responsive")) return true;
        if (Grids.TryGetValue(g, out _)) return true;
        if (g.RowDefinitions.Count > 1 || g.ColumnDefinitions.Count < 2) return false;
        if (g.GetLogicalAncestors().Any(a => a is DataGrid or ItemsControl)) return false;
        var kids = g.Children.OfType<Control>().ToList();
        if (kids.Count(k => k is Border b && b.Classes.Contains("Card")) >= 1 && kids.Count >= 2) return true;
        if (kids.Any(k => k is ProgressBar) && kids.Any(k => k is TextBlock)) return true;   // Fortschritt + Statuszeile
        bool wrapText = kids.Any(k => k is TextBlock { TextWrapping: not Avalonia.Media.TextWrapping.NoWrap });
        bool buttonBar = kids.Any(k => k is WrapPanel or StackPanel { Orientation: Avalonia.Layout.Orientation.Horizontal } && ((Panel)k).Children.OfType<Button>().Count() >= 2);
        return wrapText && buttonBar;
    }

    private static void Stack(Grid g)
    {
        if (Grids.TryGetValue(g, out _) || g.ColumnDefinitions.Count < 2 || g.RowDefinitions.Count > 1) return;
        var saved = new SavedGrid
        {
            Columns = g.ColumnDefinitions.Select(c => c.Width).ToList(),
            Rows = g.RowDefinitions.Select(r => r.Height).ToList(),
            Children = g.Children.Select(c => (c, Grid.GetColumn(c), Grid.GetRow(c), Grid.GetColumnSpan(c), c.Margin)).ToList(),
        };
        Grids.Add(g, saved);

        // Spalte → Zeile: leere schmale Spalten bleiben Abstände, Auto bleibt Auto, sonst anteilig
        var rows = new RowDefinitions();
        for (int i = 0; i < saved.Columns.Count; i++)
        {
            var w = saved.Columns[i];
            bool empty = !saved.Children.Any(c => c.Column == i);
            rows.Add(new RowDefinition(empty && w.IsAbsolute && w.Value <= 24 ? new GridLength(w.Value)
                : w.IsAuto ? GridLength.Auto
                : w.IsStar ? new GridLength(w.Value, GridUnitType.Star)
                : new GridLength(2, GridUnitType.Star)));
        }
        // Mindesthöhe der Inhalte (z. B. SSH-Hostliste) auch für die Zeile, sonst überdecken sie sich
        foreach (var (child, col, _, _, _) in saved.Children)
            if (rows[Math.Min(col, rows.Count - 1)] is var r) r.MinHeight = Math.Max(r.MinHeight, child.MinHeight);
        g.ColumnDefinitions = new ColumnDefinitions("*");
        g.RowDefinitions = rows;
        foreach (var (child, col, _, _, margin) in saved.Children)
        {
            Grid.SetColumn(child, 0);
            Grid.SetColumnSpan(child, 1);
            Grid.SetRow(child, Math.Min(col, rows.Count - 1));
            if (child is TextBlock tb) tb.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            // Abstand nach links (Spaltenabstand) wird zum Abstand nach oben
            if (margin.Left > 0 && margin.Left <= 24 && margin.Top == 0)
                child.Margin = new Thickness(0, margin.Left, margin.Right, margin.Bottom);
        }
    }

    private static void Restore(Grid g)
    {
        if (!Grids.TryGetValue(g, out var saved)) return;
        Grids.Remove(g);
        var cols = new ColumnDefinitions();
        foreach (var w in saved.Columns) cols.Add(new ColumnDefinition(w));
        var rows = new RowDefinitions();
        foreach (var h in saved.Rows) rows.Add(new RowDefinition(h));
        g.ColumnDefinitions = cols;
        g.RowDefinitions = rows;
        foreach (var (child, col, row, span, margin) in saved.Children)
        {
            Grid.SetColumn(child, col);
            Grid.SetRow(child, row);
            Grid.SetColumnSpan(child, span);
            child.Margin = margin;
        }
    }

    private static void ApplyDataGrid(DataGrid dg, bool compact)
    {
        // Spalten nach Wichtigkeit ein-/ausblenden, sobald sich die Breite der Tabelle ändert
        if (dg.Columns.Any(c => GetPriority(c) > 0) && !FitHooked.TryGetValue(dg, out _))
        {
            FitHooked.Add(dg, true);
            dg.SizeChanged += (_, _) => FitColumns(dg);
            FitColumns(dg);
        }
        foreach (var c in dg.Columns)
        {
            if (compact)
            {
                if (!c.Width.IsStar || Columns.TryGetValue(c, out _)) continue;
                Columns.Add(c, c.Width);
                c.Width = new DataGridLength(Math.Max(c.MinWidth, 240));
            }
            else if (Columns.TryGetValue(c, out var w))
            {
                Columns.Remove(c);
                c.Width = (DataGridLength)w;
            }
        }
    }

    /// <summary>Blendet Spalten mit hoher Priorität-Zahl aus, bis die übrigen in die Tabellenbreite passen.</summary>
    private static void FitColumns(DataGrid dg)
    {
        double available = dg.Bounds.Width - 24; // Rand + senkrechte Bildlaufleiste
        if (available <= 0) return;
        static double W(DataGridColumn c) => c.Width.IsAbsolute ? c.Width.Value : Math.Max(c.MinWidth, c.Width.IsStar ? 200 : c.ActualWidth);
        var cols = dg.Columns.ToList();
        foreach (var c in cols) c.IsVisible = true;
        double sum = cols.Sum(W);
        foreach (var c in cols.Where(c => GetPriority(c) > 0).OrderByDescending(GetPriority).ThenByDescending(c => cols.IndexOf(c)))
        {
            if (sum <= available) break;
            c.IsVisible = false;
            sum -= W(c);
        }
    }
}

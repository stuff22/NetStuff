using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;

namespace NetStuff.Ui.Controls;

/// <summary>
/// Liste aus Karten für schmale Bildschirme (statt einer breiten Tabelle): so viele Spalten, wie Karten mit
/// <see cref="CardWidth"/> nebeneinander passen (iPhone hochkant 1, quer/iPad 2–3). Wächst mit dem Inhalt,
/// die Seite scrollt als Ganzes. Antippen einer Karte löst <see cref="ItemTapped"/> aus.
/// </summary>
public class CardList : ItemsControl
{
    public static readonly StyledProperty<double> CardWidthProperty = AvaloniaProperty.Register<CardList, double>(nameof(CardWidth), 330);

    /// <summary>Gewünschte Mindestbreite einer Karte.</summary>
    public double CardWidth
    {
        get => GetValue(CardWidthProperty);
        set => SetValue(CardWidthProperty, value);
    }

    public event Action<object> ItemTapped;

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    public CardList()
    {
        // WrapPanel statt UniformGrid: jede Karte ist nur so hoch wie ihr Inhalt
        ItemsPanel = new FuncTemplate<Panel>(() => new WrapPanel());
        SizeChanged += (_, _) => UpdateColumns();
        AddHandler(TappedEvent, (_, e) =>
        {
            // Karte zum angetippten Element suchen; Antippen eines Knopfs/Häkchens/Felds in der Karte bleibt bei diesem
            for (var v = e.Source as Visual; v != null && v != this; v = v.GetVisualParent())
                if (v is Button or ToggleButton or TextBox or ComboBox or Slider) return;
                else if (v is ContentPresenter { Content: { } item } && ReferenceEquals(v.GetVisualParent(), ItemsPanelRoot))
                {
                    ItemTapped?.Invoke(item);
                    return;
                }
        }, handledEventsToo: false);
    }

    /// <summary>Wie Antippen der Karte Nr. <paramref name="index"/> (Tests mit --card).</summary>
    public bool Tap(int index)
    {
        var item = Items.Cast<object>().ElementAtOrDefault(index);
        if (item == null) return false;
        ItemTapped?.Invoke(item);
        return true;
    }

    private double _itemWidth = double.NaN;

    private void UpdateColumns()
    {
        if (Bounds.Width <= 0) return;
        int cols = Math.Max(1, (int)(Bounds.Width / Math.Max(200, CardWidth)));
        var w = Math.Floor(Bounds.Width / cols);
        if (Math.Abs(w - _itemWidth) < 0.5) return;
        _itemWidth = w;
        if (ItemsPanelRoot != null)
            foreach (var c in ItemsPanelRoot.Children) c.Width = w;
    }

    protected override Control CreateContainerForItemOverride(object item, int index, object recycleKey) => new CardContainer(this);

    internal void Invoke(object item) => ItemTapped?.Invoke(item);

    protected override void PrepareContainerForItemOverride(Control container, object item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        container.Width = _itemWidth;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        UpdateColumns();
    }
}

/// <summary>Hülle einer Karte – für Screenreader als Knopf bedienbar.</summary>
public sealed class CardContainer(CardList list) : ContentPresenter
{
    internal void Invoke() => list.Invoke(Content);
    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Infrastructure.CardPeer(this);
}

using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NetStuff.Ui.Views;

namespace NetStuff.Ui.Infrastructure;

/// <summary>
/// Beschriftungen für VoiceOver und andere Screenreader – zentral statt in jeder Ansicht: Eingabefelder heißen wie der Text direkt davor
/// (Aufbau aller Ansichten: TextBlock „Label“, dann Feld), Symbolknöpfe wie ihr Tooltip. Ausnahmen setzen AutomationProperties.Name selbst.
/// </summary>
public static class Accessibility
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        Control.LoadedEvent.AddClassHandler<Control>((c, _) => Describe(c));
    }

    private static bool IsInput(Control c) => c is TextBox or ComboBox or NumericUpDown or AutoCompleteBox or Slider or CalendarDatePicker or DatePicker or TimePicker;

    private static void Describe(Control c)
    {
        if (!string.IsNullOrEmpty(AutomationProperties.GetName(c)) || AutomationProperties.GetLabeledBy(c) != null) return;
        // Innenleben von Zahlenfeldern: dort liegt der Fokus, nicht auf dem Feld selbst
        if (c is RepeatButton && c.FindAncestorOfType<NumericUpDown>() != null)
        {
            if (c.Name == "PART_IncreaseButton") AutomationProperties.SetName(c, L.T("Erhöhen"));
            else if (c.Name == "PART_DecreaseButton") AutomationProperties.SetName(c, L.T("Verringern"));
            return;
        }
        if (IsInput(c))
        {
            var owner = c is TextBox ? (Control)c.FindAncestorOfType<NumericUpDown>() ?? c.FindAncestorOfType<AutoCompleteBox>() ?? c : c;
            if (AutomationProperties.GetName(owner) is { Length: > 0 } own) AutomationProperties.SetName(c, own);
            else if (LabelOf(owner) is { } label) AutomationProperties.SetLabeledBy(c, label);
            else if ((ToolTip.GetTip(owner) as string ?? Placeholder(owner)) is { Length: > 0 } text) AutomationProperties.SetName(c, text);
        }
        else if (c is Button { Content: string s } && !s.Any(char.IsLetter) && ToolTip.GetTip(c) is string tip) AutomationProperties.SetName(c, tip);
    }

    /// <summary>Text direkt vor dem Feld – oder vor der Zeile, in der es als erstes steht (Feld mit Knopf daneben).</summary>
    private static TextBlock LabelOf(Control c, bool row = true)
    {
        if (c.Parent is not Panel p) return null;
        int i = p.Children.IndexOf(c);
        if (i == 0) return row ? LabelOf(p, false) : null;
        return i > 0 && p.Children[i - 1] is TextBlock { Text: { Length: > 0 } t } label && t.Any(char.IsLetter) ? label : null;
    }

    private static string Placeholder(Control c) => c switch
    {
        TextBox t => t.PlaceholderText,
        ComboBox b => b.PlaceholderText,
        AutoCompleteBox a => a.PlaceholderText,
        _ => null,
    };

    /// <summary>Alle sichtbaren Texte eines Bereichs, z. B. für Karten und mehrzeilige Listeneinträge.</summary>
    public static string TextOf(Visual v) => string.Join(", ", v.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)).Select(t => t.Text.Trim()));

    /// <summary>Test („--a11y datei“): alle Werkzeuge und Reiter öffnen und Bedienelemente ohne brauchbaren Namen auflisten. Mit --part n/m nur jedes m-te Werkzeug (mehrere Läufe gleichzeitig).</summary>
    public static async Task AuditAsync(MainView main, string file)
    {
        var sb = new StringBuilder();
        int count = 0, bad = 0;
        var seen = new HashSet<Control>();
        void Check(string where, Visual root)
        {
            foreach (var c in root.GetVisualDescendants().OfType<Control>())
            {
                if (!c.IsEffectivelyVisible || !(IsInput(c) || c is Button or ListBoxItem or TabItem or Controls.CardContainer) || c is NumericUpDown or AutoCompleteBox) continue;
                if (c.TemplatedParent is ScrollBar or Avalonia.Controls.Primitives.Track or Slider or ComboBox || !seen.Add(c)) continue;
                count++;
                var name = ControlAutomationPeer.CreatePeerForElement(c).GetName() ?? "";
                if (name.Any(char.IsLetterOrDigit) && !name.StartsWith("Avalonia.") && !name.StartsWith("NetStuff.")) continue;
                bad++;
                sb.AppendLine($"FAIL {where}: {c.GetType().Name} {c.Name} \"{name}\" in {(c.TemplatedParent ?? c.Parent)?.GetType().Name}");
            }
        }
        foreach (var t in Tools.Visible.Where(t => t.Key != "diskusage" || !UiOptions.NoDrives).Where((_, i) => i % UiOptions.Part.Of == UiOptions.Part.N - 1))
        {
            File.AppendAllText(file, sb + $"{t.Key}\n");
            sb.Clear();
            main.Open(t.Key);
            await Task.Delay(400);   // Loaded aller Felder abwarten
            Check(t.Key, main);
            foreach (var tabs in main.GetVisualDescendants().OfType<TabControl>().ToList())
                for (int i = 0; i < tabs.ItemCount; i++)
                {
                    tabs.SelectedIndex = i;
                    await Task.Delay(120);
                    Check($"{t.Key}/{i}", main);
                }
        }
        sb.AppendLine($"{count} Bedienelemente, {bad} ohne Namen");
        File.AppendAllText(file, sb.ToString());
    }
}

/// <summary>Selbst gezeichnete Elemente (Diagramme, Karten) als Bild mit aktuellem Text statt unsichtbar.</summary>
public sealed class DescribedPeer(Control owner, Func<string> describe) : ControlAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    protected override string GetNameCore() => describe();
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
}

/// <summary>Antippbare Karte: liest ihren Inhalt vor und lässt sich wie ein Knopf auslösen.</summary>
public sealed class CardPeer(Controls.CardContainer owner) : ControlAutomationPeer(owner), IInvokeProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
    protected override string GetNameCore() => Accessibility.TextOf(Owner);
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    public void Invoke() => ((Controls.CardContainer)Owner).Invoke();
}

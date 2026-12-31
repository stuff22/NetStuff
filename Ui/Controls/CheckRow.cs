using Avalonia;
using Avalonia.Controls;

namespace NetStuff.Ui.Controls;

/// <summary>
/// Ergebniszeile aus Symbol, Name und Wert. Breit: nebeneinander. Schmal (iPhone): Wert unter dem Namen über die volle Breite –
/// sonst bliebe für IP-Adressen und Erklärungen nur ein Drittel des Bildschirms. Ohne Namen (zwei Kinder) steht der Wert direkt neben dem Symbol.
/// </summary>
public sealed class CheckRow : Panel
{
    private const double Glyph = 24, NameWidth = 190, NarrowBelow = 380;

    private static bool Narrow(double width) => width < NarrowBelow;

    protected override Size MeasureOverride(Size available)
    {
        double w = available.Width, h = 0, used = 0;
        bool narrow = Narrow(w);
        for (int i = 0; i < Children.Count; i++)
        {
            var c = Children[i];
            double left = Left(i, narrow), width = i == 0 ? Glyph : narrow || Children.Count == 2 || i == 2 ? Math.Max(0, w - left) : NameWidth;
            c.Measure(new Size(width, double.PositiveInfinity));
            h = narrow && i == 2 ? h + c.DesiredSize.Height : Math.Max(h, c.DesiredSize.Height);
            used = Math.Max(used, left + c.DesiredSize.Width);
        }
        return new Size(double.IsInfinity(w) ? used : Math.Min(used, w), h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        bool narrow = Narrow(final.Width);
        for (int i = 0; i < Children.Count; i++)
        {
            var c = Children[i];
            double left = Left(i, narrow), top = narrow && i == 2 ? Math.Max(Children[0].DesiredSize.Height, Children[1].DesiredSize.Height) : 0;
            double width = i == 0 ? Glyph : i == 1 && !narrow && Children.Count > 2 ? NameWidth : Math.Max(0, final.Width - left);
            c.Arrange(new Rect(left, top, width, c.DesiredSize.Height));
        }
        return final;
    }

    private static double Left(int i, bool narrow) => i == 0 ? 0 : i == 1 || narrow ? Glyph : Glyph + NameWidth;
}

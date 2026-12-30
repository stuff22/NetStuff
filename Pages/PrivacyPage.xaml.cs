using System.Threading;
using System.Windows;
using System.Windows.Media;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Pages;

public partial class PrivacyPage : ToolPage
{
    private CancellationTokenSource _cts;
    private bool _loaded;

    public PrivacyPage()
    {
        InitializeComponent();
    }

    public override void OnNavigatedTo(object parameter)
    {
        if (_loaded) return;
        _loaded = true;
        ShowLocal();   // sofort, ohne Netzabfrage
    }

    public override void OnClosing()
    {
        _cts?.Cancel();
        base.OnClosing();
    }

    /// <summary>Nur lokale Tunnel-Erkennung – keine externen Dienste.</summary>
    private void ShowLocal()
    {
        var tunnels = PrivacyStatus.ActiveTunnels();
        if (tunnels.Count > 0)
        {
            SetBanner(Level.Ok, "\uEA18",
                L.F("VPN aktiv: {0}", string.Join(", ", tunnels.Select(t => t.Kind).Distinct())),
                L.T("Für IP, Standort und Lecktests auf „Prüfen“ klicken."));
        }
        else
        {
            SetBanner(Level.Warn, "\uE785",
                L.T("Kein VPN-Tunnel aktiv"),
                L.T("Ihr Verkehr läuft unverschleiert über Ihren Anbieter. „Prüfen“ zeigt, was sichtbar ist."));
        }
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        CheckButton.IsEnabled = false;
        SetBanner(Level.Info, "\uE72C", L.T("Wird geprüft …"), L.T("Frage IP, Standort und DNS-Weg ab."));
        SectionList.ItemsSource = null;
        try
        {
            var r = await PrivacyStatus.CheckAsync(_cts.Token);
            SectionList.ItemsSource = r.Sections;
            SetBanner(r.Level, r.TunnelActive ? "\uEA18" : "\uE785", r.Summary,
                L.T("Abgefragt über ipify.org, ip-api.com und Googles DNS-Resolver."));
            Main.UpdateVpnIndicator();
        }
        catch (OperationCanceledException) { }
        catch (System.Exception ex)
        {
            SetBanner(Level.Bad, "\uE7BA", L.T("Prüfung fehlgeschlagen"), NetUtil.ErrorText(ex));
        }
        finally { CheckButton.IsEnabled = true; }
    }

    private void SetBanner(Level level, string glyph, string text, string sub)
    {
        var color = level switch
        {
            Level.Ok => Palette.Ok,
            Level.Warn => Palette.Warn,
            Level.Bad => Palette.Bad,
            _ => Color.FromRgb(0x4C, 0xA3, 0xFF),
        };
        Banner.Background = new SolidColorBrush(color);
        BannerGlyph.Text = glyph;
        BannerText.Text = text;
        BannerSub.Text = sub;
    }
}

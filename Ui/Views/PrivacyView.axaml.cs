using System.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using NetStuff.Infrastructure;
using NetStuff.Services;
using NetStuff.Ui.Infrastructure;

namespace NetStuff.Ui.Views;

public partial class PrivacyView : ToolView
{
    private CancellationTokenSource _cts;
    private bool _loaded;

    public PrivacyView()
    {
        InitializeComponent();
    }

    public override string PrimaryTarget => "";

    public override void OnShown()
    {
        if (_loaded) return;
        _loaded = true;
        ShowLocal();   // sofort, ohne Netzabfrage
    }

    public override void RunNow()
    {
        _loaded = true;
        ShowLocal();
        _ = CheckAsync();
    }

    /// <summary>Nur lokale Tunnel-Erkennung – keine externen Dienste.</summary>
    private void ShowLocal()
    {
        var tunnels = PrivacyStatus.ActiveTunnels();
        if (tunnels.Count > 0)
            SetBanner(Level.Ok,
                L.F("VPN aktiv: {0}", string.Join(", ", tunnels.Select(t => t.Kind).Distinct())),
                L.T("Für IP, Standort und Lecktests auf „Prüfen“ klicken."));
        else
            SetBanner(Level.Warn,
                L.T("Kein VPN-Tunnel aktiv"),
                L.T("Ihr Verkehr läuft unverschleiert über Ihren Anbieter. „Prüfen“ zeigt, was sichtbar ist."));
    }

    private void Check_Click(object sender, RoutedEventArgs e) => _ = CheckAsync();

    private async Task CheckAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        CheckButton.IsEnabled = false;
        SetBanner(Level.Info, L.T("Wird geprüft …"), L.T("Frage IP, Standort und DNS-Weg ab."));
        SectionPanel.Children.Clear();
        try
        {
            var r = await PrivacyStatus.CheckAsync(_cts.Token);
            SectionPanel.Children.Clear();
            foreach (var s in r.Sections)
                SectionPanel.Children.Add(UiFactory.Section(new CheckSection(s.Title, s.Items)));
            SetBanner(r.Level, r.Summary, L.T("Abgefragt über ipify.org, ip-api.com und Googles DNS-Resolver."));
            this.FindAncestorOfType<MainView>()?.UpdateVpnIndicator();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SetBanner(Level.Bad, L.T("Prüfung fehlgeschlagen"), NetUtil.ErrorText(ex));
        }
        finally { CheckButton.IsEnabled = true; }
    }

    private void SetBanner(Level level, string text, string sub)
    {
        var color = level switch
        {
            Level.Ok => Palette.Ok,
            Level.Warn => Palette.Warn,
            Level.Bad => Palette.Bad,
            _ => Color.FromRgb(0x4C, 0xA3, 0xFF),
        };
        Banner.Background = new SolidColorBrush(color);
        BannerText.Text = text;
        BannerSub.Text = sub;
    }
}

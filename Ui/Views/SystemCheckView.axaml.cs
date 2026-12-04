using Avalonia.Interactivity;
using NetStuff.Services;
using NetStuff.Ui.Infrastructure;

namespace NetStuff.Ui.Views;

/// <summary>System-Check (macOS und iOS; Windows über die WPF-App) – Logik in <see cref="SystemChecker"/>.</summary>
public partial class SystemCheckView : ToolView
{
    private PanelCheckSink _sink;

    public SystemCheckView()
    {
        InitializeComponent();
        Subtitle.Text = OperatingSystem.IsMacOS()
            ? L.T("Zustand dieses Mac auf einen Blick: macOS-Version, Gerät, Arbeitsspeicher, Speicherplatz, Systemintegritätsschutz, Gatekeeper, Firewall, letzte Updates, Schutz vor Schadsoftware, Akku, Netzwerk und Uhrzeit. Liest nur – es wird nichts verändert.")
            : OperatingSystem.IsIOS()
            ? L.T("Zustand dieses Geräts auf einen Blick: iOS-Version, Speicherplatz, Gerätecode und Face ID/Touch ID, Ladestand, Stromsparmodus, Temperatur, Netzwerk und Uhrzeit. Liest nur – es wird nichts verändert.")
            : L.T("Zustand dieses Geräts auf einen Blick: System, Speicherplatz, Netzwerk und Uhrzeit. Liest nur – es wird nichts verändert.");
    }

    public override string PrimaryTarget => SystemChecker.DeviceName;
    public override void RunNow() => Check_Click(null, null);

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (!StartButton.IsEnabled) return;
        StartButton.IsEnabled = false;
        _sink = new PanelCheckSink(ResultsPanel);
        try
        {
            var summary = await SystemChecker.CheckAsync(_sink);
            _sink.Finish();
            _sink.Insert(summary);
        }
        catch (Exception ex) { _sink.Error(NetUtil.ErrorText(ex)); }
        finally
        {
            _sink.Finish();
            StartButton.IsEnabled = true;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyText(_sink?.Text.ToString());
}

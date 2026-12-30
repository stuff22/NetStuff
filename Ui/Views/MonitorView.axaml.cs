using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NetStuff.Services;
using NetStuff.Ui.Controls;
using NetStuff.Ui.Infrastructure;

namespace NetStuff.Ui.Views;

/// <summary>Dauerüberwachung. Läuft global weiter, auch wenn ein anderes Werkzeug angezeigt wird.</summary>
public partial class MonitorView : ToolView
{
    public MonitorView()
    {
        InitializeComponent();
        TargetGrid.ItemsSource = MonitorService.Targets;
        EventGrid.ItemsSource = MonitorService.Events;
        RangeBox.ItemsSource = MonitorHistory.Ranges.Select(r => L.T(r.Name)).ToList();
        // Test: „--range 2“ wählt den Zeitraum im Diagramm
        var args = Environment.GetCommandLineArgs();
        RangeBox.SelectedIndex = Array.IndexOf(args, "--range") is var i and >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var n) ? n : 0;
        TrayBox.IsVisible = OperatingSystem.IsMacOS() || OperatingSystem.IsWindows();
        PasswordHint.IsVisible = !MonitorAlerts.CanKeepPassword;
        BackgroundHint.IsVisible = OperatingSystem.IsIOS();
        var s = MonitorAlerts.Settings;
        WebhookBox.IsChecked = s.WebhookOn;
        WebhookUrlBox.Text = s.WebhookUrl;
        MailBox.IsChecked = s.MailOn;
        SmtpHostBox.Text = s.SmtpHost;
        SmtpPortBox.Value = s.SmtpPort;
        SmtpUserBox.Text = s.SmtpUser;
        SmtpPasswordBox.Text = s.SmtpPassword;
        MailFromBox.Text = s.MailFrom;
        MailToBox.Text = s.MailTo;
        WarningsBox.IsChecked = s.Warnings;
        AutoStartBox.IsChecked = AppSettings.Current.MonitorAutoStart;
        TrayBox.IsChecked = AppSettings.Current.MonitorTray;
        _loading = false;
        MonitorService.Updated += (_, _) => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    public override void OnNavigatedTo(string parameter) => TargetBox.Text = parameter;
    public override void RunNow() => Start_Click(null, null);
    public override void OnShown() => Refresh();

    private void Refresh()
    {
        StartButton.IsEnabled = !MonitorService.IsRunning;
        StopButton.IsEnabled = MonitorService.IsRunning;
        StatusText.Text = MonitorService.Summary;
        UpdateChart();
        UpdateOutages();
    }

    private void UpdateChart()
    {
        Chart.SeriesList.Clear();
        var sel = TargetGrid.SelectedItems.Cast<MonitorTarget>().ToList();
        var show = sel.Count > 0 ? sel : MonitorService.Targets.Take(6).ToList();
        var (_, range, points) = MonitorHistory.Ranges[Math.Max(0, RangeBox.SelectedIndex)];
        Chart.MaxPoints = points;
        Chart.FromLabel = range is { } r ? (DateTime.Now - r).ToString(r.TotalDays > 1 ? "dd.MM." : "dd.MM. HH:mm") : "";
        Chart.ToLabel = range == null ? "" : L.T("jetzt");
        int i = 0;
        foreach (var t in show)
        {
            var s = new LineChart.Series { Name = t.Name, Color = Palette.Series[i++ % Palette.Series.Length] };
            s.Values.AddRange(range is { } x ? MonitorHistory.For(t).Series(x, points, DateTime.UtcNow) : t.History);
            Chart.SeriesList.Add(s);
        }
        Chart.Refresh();
    }

    private string _shownOutages;

    /// <summary>Liste nur neu aufbauen, wenn sich etwas geändert hat – sonst verlöre sie bei jeder Prüfung Auswahl und Bildlauf.</summary>
    private void UpdateOutages()
    {
        var list = MonitorHistory.Outages(MonitorService.Targets);
        var key = string.Join("|", list.Select(o => o.Name + o.StartText + o.EndText + o.DurationText));
        if (key == _shownOutages) return;
        _shownOutages = key;
        OutageGrid.ItemsSource = list;
        OutageText.Text = list.Count == 0
            ? L.T("Noch keine Ausfälle aufgezeichnet. Der Verlauf der letzten 90 Tage bleibt auf diesem Gerät gespeichert.")
            : L.F("{0} Ausfälle in den letzten 90 Tagen. Zeiten, in denen Net-Stuff nicht überwacht hat, zählen nicht mit.", list.Count);
    }

    private void RangeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateChart();

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        try { await SaveTextAsync($"ueberwachung-{DateTime.Now:yyyy-MM-dd-HHmm}.csv", L.T("CSV-Datei"), "csv", MonitorHistory.ToCsv(MonitorService.Targets)); }
        catch (Exception ex) { OutageText.Text = NetUtil.ErrorText(ex); }
    }

    private bool _loading = true;

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;   // das Laden der Häkchen ist keine Änderung
        AppSettings.Current.MonitorAutoStart = AutoStartBox.IsChecked == true;
        AppSettings.Current.MonitorTray = TrayBox.IsChecked == true;
        AppSettings.Current.SaveLocal();
    }

    private AlertSettings ReadAlerts() => new()
    {
        WebhookOn = WebhookBox.IsChecked == true,
        WebhookUrl = (WebhookUrlBox.Text ?? "").Trim(),
        MailOn = MailBox.IsChecked == true,
        SmtpHost = (SmtpHostBox.Text ?? "").Trim(),
        SmtpPort = (int)(SmtpPortBox.Value ?? 587),
        SmtpUser = (SmtpUserBox.Text ?? "").Trim(),
        SmtpPassword = SmtpPasswordBox.Text ?? "",
        MailFrom = (MailFromBox.Text ?? "").Trim(),
        MailTo = (MailToBox.Text ?? "").Trim(),
        Warnings = WarningsBox.IsChecked == true,
    };

    private void ShowAlertText(string text, Level level)
    {
        AlertText.Text = text;
        AlertText.Foreground = Palette.For(level);
    }

    private void SaveAlerts_Click(object sender, RoutedEventArgs e)
    {
        var s = ReadAlerts();
        if (MonitorAlerts.Problem(s) is { } problem) { ShowAlertText(L.T(problem), Level.Bad); return; }
        try
        {
            MonitorAlerts.Save(s);
            ShowAlertText(L.T("Gespeichert.") + (s.MailOn && s.SmtpPassword != "" && !MonitorAlerts.CanKeepPassword
                ? " " + L.T("Das Kennwort gilt nur, bis Net-Stuff beendet wird – auf diesem Gerät gibt es keinen geschützten Speicher dafür.") : ""), Level.Ok);
        }
        catch (Exception ex) { ShowAlertText(NetUtil.ErrorText(ex), Level.Bad); }
    }

    private async void TestAlerts_Click(object sender, RoutedEventArgs e)
    {
        var s = ReadAlerts();
        if (MonitorAlerts.Problem(s) is { } problem) { ShowAlertText(L.T(problem), Level.Bad); return; }
        if (!s.MailOn && !s.WebhookOn) { ShowAlertText(L.T("Bitte zuerst Webhook oder E-Mail einschalten."), Level.Bad); return; }
        TestButton.IsEnabled = false;
        ShowAlertText(L.T("Sende …"), Level.Info);
        try
        {
            var results = await MonitorAlerts.TestAsync(s);
            ShowAlertText(string.Join("\n", results.Select(r => r.Text)), results.All(r => r.Ok) ? Level.Ok : Level.Bad);
        }
        finally { TestButton.IsEnabled = true; }
    }

    private string SelectedType => (TypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Ping";

    private void TypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PortPanel == null) return;
        PortPanel.IsVisible = SelectedType is "TCP" or "TLS";
        if (SelectedType == "TLS") PortBox.Value = 443;
    }

    private void TargetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Add_Click(sender, e);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var target = (TargetBox.Text ?? "").Trim();
        if (target == "") return;
        var type = SelectedType;
        var name = (NameInput.Text ?? "").Trim();
        MonitorService.Targets.Add(new MonitorTarget
        {
            Name = name == "" ? target : name,
            Type = type,
            Target = type is "HTTP" ? target : NetUtil.CleanHost(target),
            Port = (int)(PortBox.Value ?? 0),
            IntervalSec = (int)(IntervalBox.Value ?? 30),
            Threshold = (int)(ThresholdBox.Value ?? 3),
        });
        MonitorService.Save();
        NameInput.Text = TargetBox.Text = "";
        Refresh();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in TargetGrid.SelectedItems.Cast<MonitorTarget>().ToList()) MonitorService.Targets.Remove(t);
        MonitorService.Save();
        Refresh();
    }

    private void CheckNow_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in MonitorService.Targets) t.NextRun = DateTime.Now;
        if (!MonitorService.IsRunning) Start_Click(sender, e);
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (MonitorService.Targets.Count == 0) { StatusText.Text = L.T("Bitte zuerst Ziele hinzufügen."); return; }
        MonitorService.Start();
        Refresh();
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        MonitorService.Stop();
        Refresh();
    }

    private void TargetGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateChart();
}

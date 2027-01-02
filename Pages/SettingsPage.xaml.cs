using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NetStuff.Infrastructure;
using NetStuff.Platforms.Windows;
using NetStuff.Services;

namespace NetStuff.Pages;

public partial class SettingsPage : ToolPage
{
    private bool _loading = true;
    private readonly string _startLanguage;

    public SettingsPage()
    {
        InitializeComponent();
        var s = AppSettings.Current;
        _startLanguage = s.Language;
        Select(LangBox, s.Language);
        Select(ThemeBox, s.Theme);
        NotifyBox.IsChecked = s.Notifications;
        CompanyBox.Text = s.CompanyName;
        TechBox.Text = s.Technician;
        ContactBox.Text = s.CompanyContact;
        LogoBox.Text = s.LogoPath;
        ShowLogo();
        DataDirText.Text = L.F("Lokal (Zwischenspeicher, Protokolle, Geräteeinstellungen): {0}", App.DataDir);
        ShowMicrophones();
        ShowCloud();
        CloudStorage.Changed += CloudChanged;
        Unloaded += (_, _) => { CloudStorage.Changed -= CloudChanged; _micTest?.Cancel(); };
        AboutText.Text = L.F("Version {0}", typeof(App).Assembly.GetName().Version?.ToString(3)) + "\n"
                         + L.T("Das Schweizer Taschenmesser für Netzwerktechniker.") + "\n"
                         + ExternalServices.Text + "\n"
                         + L.T("Bibliotheken: WPF-UI, DnsClient.NET, SharpSnmpLib, MetadataExtractor, SSH.NET, MailKit, Microsoft WebView2, Windows Community Toolkit.");
        _loading = false;
    }

    public override string PrimaryTarget => "";

    private static void Select(ComboBox box, string tag)
    {
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? box.Items[0];
    }

    private static string Tag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "system";

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = AppSettings.Current;
        s.Language = Tag(LangBox);
        s.Theme = Tag(ThemeBox);
        s.Notifications = NotifyBox.IsChecked == true;
        s.CompanyName = CompanyBox.Text.Trim();
        s.Technician = TechBox.Text.Trim();
        s.CompanyContact = ContactBox.Text.Trim();
        s.Save();
        RestartHint.Visibility = s.Language != _startLanguage ? Visibility.Visible : Visibility.Collapsed;
    }

    /* ------------------------------------------------------------ Sprachsteuerung */

    private CancellationTokenSource _micTest;

    /// <summary>Angeschlossene Mikrofone; ein gewähltes, das gerade fehlt, bleibt in der Liste stehen.</summary>
    private void ShowMicrophones()
    {
        if (!SpeechInput.IsAvailable) { SpeechCard.Visibility = Visibility.Collapsed; return; }
        var s = AppSettings.Current;
        var standard = WindowsMicrophone.Default();
        var items = new List<Microphone> { new("", standard == null ? L.T("Windows-Standard") : L.F("Windows-Standard: {0}", standard.Name)) };
        items.AddRange(WindowsMicrophone.List());
        if (s.SpeechMicrophone != "" && items.All(m => m.Id != s.SpeechMicrophone))
            items.Add(new(s.SpeechMicrophone, L.F("{0} – nicht angeschlossen", s.SpeechMicrophoneName)));
        bool before = _loading;
        _loading = true;
        MicBox.ItemsSource = items;
        MicBox.SelectedItem = items.First(m => m.Id == s.SpeechMicrophone);
        _loading = before;
    }

    private void MicBox_Opened(object sender, EventArgs e) => ShowMicrophones();

    private void Mic_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MicBox.SelectedItem is not Microphone m) return;
        _micTest?.Cancel();
        var s = AppSettings.Current;
        if (m.Id == s.SpeechMicrophone) return;
        s.SpeechMicrophone = m.Id;
        s.SpeechMicrophoneName = m.Id == "" ? "" : m.Name;
        s.Save();
        MicText.Visibility = Visibility.Collapsed;
    }

    /// <summary>Fünf Sekunden den Pegel zeigen; der Ton wird dabei nur gemessen und sofort verworfen.</summary>
    private async void MicTest_Click(object sender, RoutedEventArgs e)
    {
        if (_micTest != null) { _micTest.Cancel(); return; }
        if (MicBox.SelectedItem is not Microphone m) return;
        using var cts = _micTest = new CancellationTokenSource();
        MicTestButton.Content = L.T("Test beenden");
        MicLevel.Value = 0;
        MicLevel.Visibility = MicText.Visibility = Visibility.Visible;
        MicText.Text = L.T("Bitte sprechen …");
        try
        {
            bool signal = await Task.Run(async () =>
            {
                using var mic = new WindowsMicrophone(m.Id, m.Name, keep: false);
                mic.Stream.Level += p => Dispatcher.BeginInvoke(() => { if (!cts.IsCancellationRequested) MicLevel.Value = p; });
                try { await Task.Delay(5000, cts.Token); } catch (OperationCanceledException) { }
                return mic.Stream.HasSignal;
            });
            MicText.Text = signal ? L.T("Das Mikrofon liefert Ton. Hat sich der Balken beim Sprechen deutlich bewegt, ist alles bereit.")
                : cts.IsCancellationRequested ? "" : L.T("Von diesem Mikrofon kommt kein Ton. Bitte ein anderes wählen oder prüfen, ob es stumm geschaltet ist.");
        }
        catch (SpeechException ex) { MicText.Text = ex.Message; }
        finally
        {
            _micTest = null;
            MicLevel.Visibility = Visibility.Collapsed;
            if (MicText.Text == "") MicText.Visibility = Visibility.Collapsed;
            MicTestButton.Content = L.T("Mikrofon testen");
        }
    }

    private void ShowLogo()
    {
        try
        {
            var f = AppSettings.Current.LogoPath;
            if (!string.IsNullOrEmpty(f) && File.Exists(f) && !f.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(f);
                bmp.EndInit();
                LogoPreview.Source = bmp;
            }
            else LogoPreview.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/netstuff.png"));
        }
        catch { LogoPreview.Source = null; }
    }

    private void Logo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = L.T("Bilder") + "|*.png;*.jpg;*.jpeg;*.svg" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            AppSettings.Current.SetLogo(dlg.FileName);
            LogoBox.Text = AppSettings.Current.LogoPath;
            ShowLogo();
        }
        catch (Exception ex) { StatusText.Text = NetUtil.ErrorText(ex); }
    }

    private void LogoRemove_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.LogoFile = "";
        AppSettings.Current.Save();
        LogoBox.Text = "";
        ShowLogo();
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) => NetUtil.OpenUrl(CloudStorage.Dir);

    /* ------------------------------------------------------------ Cloud-Speicher */

    private sealed record CloudChoice(string Text, string Folder, string Name, bool Pick = false)
    {
        public override string ToString() => Text;
    }

    private void CloudChanged(object sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        ShowCloud();
        var s = AppSettings.Current;
        _loading = true;
        CompanyBox.Text = s.CompanyName;
        TechBox.Text = s.Technician;
        ContactBox.Text = s.CompanyContact;
        LogoBox.Text = s.LogoPath;
        ShowLogo();
        _loading = false;
    });

    private void ShowCloud()
    {
        CloudStatus.Text = CloudStorage.StatusText();
        var items = new List<CloudChoice>();
        foreach (var p in CloudStorage.Detect())
            items.Add(new CloudChoice($"{p.Name} – {p.Folder}" + (p.HasData ? "  ✓ " + L.T("enthält Net-Stuff-Daten") : ""), p.Folder, p.Name));
        items.Add(new CloudChoice(L.T("Nur auf diesem Gerät"), "", ""));
        items.Add(new CloudChoice(L.T("Anderer Ordner …"), null, null, true));
        CloudBox.ItemsSource = items;
        CloudBox.SelectedItem = CloudStorage.IsCloud || CloudStorage.IsUnavailable
            ? items.FirstOrDefault(i => i.Folder != null && CloudStorage.SamePath(i.Folder, AppSettings.Current.CloudFolder)) ?? items[^1]
            : items[^2];
    }

    private void CloudApply_Click(object sender, RoutedEventArgs e)
    {
        if (CloudBox.SelectedItem is not CloudChoice c) return;
        string folder = c.Folder, name = c.Name;
        if (c.Pick)
        {
            var dlg = new OpenFolderDialog { Title = L.T("Ordner im Cloud-Laufwerk wählen") };
            if (dlg.ShowDialog() != true) return;
            folder = CloudStorage.FolderFor(dlg.FolderName);
            name = Path.GetFileName(dlg.FolderName.TrimEnd('\\'));
        }
        if (string.IsNullOrEmpty(folder) ? !CloudStorage.IsCloud && !CloudStorage.IsUnavailable : CloudStorage.SamePath(folder, CloudStorage.Dir)) return;
        var msg = string.IsNullOrEmpty(folder)
            ? L.F("Die Daten werden künftig nur auf diesem Gerät gespeichert ({0}). Der aktuelle Stand wird dorthin kopiert; der Cloud-Ordner bleibt unverändert.", App.DataDir)
            : L.F("Die Daten werden künftig in {0} gespeichert:\n{1}\n\nDer aktuelle Stand wird dorthin übernommen und mit dort vorhandenen Daten zusammengeführt. Der bisherige Ordner bleibt als Sicherung erhalten.", name, folder);
        if (MessageBox.Show(msg, L.T("Speicherort wechseln"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        try
        {
            CloudStorage.Use(folder, name);
            StatusText.Text = L.T("Speicherort gewechselt.");
        }
        catch (Exception ex) { StatusText.Text = L.T("Fehler: ") + NetUtil.ErrorText(ex); }
        ShowCloud();
    }

    private async void Oui_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = L.T("Lade Herstellerliste …");
        try
        {
            await OuiDatabase.EnsureLoadedAsync(true);
            StatusText.Text = L.F("{0:N0} Einträge geladen", OuiDatabase.Count);
        }
        catch (Exception ex) { StatusText.Text = NetUtil.ErrorText(ex); }
    }
}

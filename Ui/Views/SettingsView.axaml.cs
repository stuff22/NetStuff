using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using NetStuff.Services;
using NetStuff.Ui.Infrastructure;

namespace NetStuff.Ui.Views;

public partial class SettingsView : ToolView
{
    private bool _loading = true;
    private readonly string _startLanguage;

    public SettingsView()
    {
        InitializeComponent();
        var s = AppSettings.Current;
        _startLanguage = s.Language;
        Select(LangBox, s.Language);
        Select(ThemeBox, s.Theme);
        NotifyBox.IsChecked = s.Notifications;
        NotifyBox.IsEnabled = Platform.Notifier != null;
        CompanyBox.Text = s.CompanyName;
        TechBox.Text = s.Technician;
        ContactBox.Text = s.CompanyContact;
        LogoBox.Text = s.LogoPath;
        ShowLogo();
        DataDirText.Text = L.F("Lokal (Zwischenspeicher, Protokolle, Geräteeinstellungen): {0}", Platform.DataDir);
        ShowCloud();
        CloudStorage.Changed += CloudChanged;
        DetachedFromVisualTree += (_, _) => CloudStorage.Changed -= CloudChanged;
        var version = (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(SettingsView).Assembly).GetName().Version?.ToString(3);
        AboutText.Text = L.F("Version {0}", version) + "  ·  " + System.Runtime.InteropServices.RuntimeInformation.OSDescription + "\n"
                         + L.T("Das Schweizer Taschenmesser für Netzwerktechniker.") + "\n"
                         + L.T("Verwendete Dienste: ip-api.com (Geo-IP), ipify.org, speed.cloudflare.com, rdap.org, OpenStreetMap.") + "\n"
                         + L.T("Bibliotheken: Avalonia, DnsClient.NET, SharpSnmpLib.");

        LangBox.SelectionChanged += (_, _) => Changed();
        ThemeBox.SelectionChanged += (_, _) => { Changed(); ApplyTheme(); };
        NotifyBox.IsCheckedChanged += (_, _) => Changed();
        foreach (var box in new[] { CompanyBox, TechBox, ContactBox }) box.LostFocus += (_, _) => Changed();
        _loading = false;
    }

    public override bool IsTool => false;
    public override string PrimaryTarget => "";

    private static void Select(ComboBox box, string tag) =>
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? box.Items[0];

    private static string Tag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "system";

    private void Changed()
    {
        if (_loading) return;
        var s = AppSettings.Current;
        s.Language = Tag(LangBox);
        s.Theme = Tag(ThemeBox);
        s.Notifications = NotifyBox.IsChecked == true;
        s.CompanyName = (CompanyBox.Text ?? "").Trim();
        s.Technician = (TechBox.Text ?? "").Trim();
        s.CompanyContact = (ContactBox.Text ?? "").Trim();
        s.Save();
        RestartHint.IsVisible = s.Language != _startLanguage;
    }

    private void ApplyTheme()
    {
        if (_loading || Application.Current == null) return;
        Application.Current.RequestedThemeVariant = Tag(ThemeBox) switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    private void ShowLogo()
    {
        try
        {
            var f = AppSettings.Current.LogoPath;
            LogoPreview.Source = !string.IsNullOrEmpty(f) && File.Exists(f) && !f.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                ? new Bitmap(f)
                : new Bitmap(AssetLoader.Open(new Uri("avares://NetStuff.Ui/Assets/netstuff.png")));
        }
        catch { LogoPreview.Source = null; }
    }

    private async void Logo_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickOpenFileAsync(L.T("Bilder"), "*.png", "*.jpg", "*.jpeg", "*.svg");
        if (file == null) return;
        try
        {
            AppSettings.Current.SetLogo(file);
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

    private void CloudChanged(object sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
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
        items.Add(new CloudChoice(L.T("Ordner wählen …"), null, null, true));
        CloudBox.ItemsSource = items;
        CloudBox.SelectedItem = CloudStorage.IsCloud || CloudStorage.IsUnavailable
            ? items.FirstOrDefault(i => i.Folder != null && CloudStorage.SamePath(i.Folder, AppSettings.Current.CloudFolder)) ?? items[^1]
            : items[^2];
    }

    private async void CloudApply_Click(object sender, RoutedEventArgs e)
    {
        if (CloudBox.SelectedItem is not CloudChoice c) return;
        try
        {
            if (c.Pick)
            {
                // Mac/iOS: Ordner im Cloud-Laufwerk wählen – die Freigabe wird gemerkt
                if (await CloudAccess.PickAndUseAsync(TopLevel.GetTopLevel(this)) != null) StatusText.Text = L.T("Speicherort gewechselt.");
            }
            else
            {
                if (string.IsNullOrEmpty(c.Folder) ? !CloudStorage.IsCloud && !CloudStorage.IsUnavailable : CloudStorage.SamePath(c.Folder, CloudStorage.Dir)) return;
                var msg = string.IsNullOrEmpty(c.Folder)
                    ? L.F("Die Daten werden künftig nur auf diesem Gerät gespeichert ({0}). Der aktuelle Stand wird dorthin kopiert; der Cloud-Ordner bleibt unverändert.", Platform.DataDir)
                    : L.F("Die Daten werden künftig in {0} gespeichert:\n{1}\n\nDer aktuelle Stand wird dorthin übernommen und mit dort vorhandenen Daten zusammengeführt. Der bisherige Ordner bleibt als Sicherung erhalten.", c.Name, c.Folder);
                if (!await ConfirmAsync(L.T("Speicherort wechseln"), msg, L.T("Wechseln"))) return;
                CloudStorage.Use(c.Folder, c.Name);
                StatusText.Text = L.T("Speicherort gewechselt.");
            }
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

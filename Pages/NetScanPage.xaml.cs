using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Pages;

public partial class NetScanPage : ToolPage
{
    private readonly ObservableCollection<ScanHost> _hosts = new();
    private CancellationTokenSource _cts;
    private UniFiLogin _unifi;

    public NetScanPage()
    {
        InitializeComponent();
        HostGrid.ItemsSource = _hosts;
        RangeBox.Text = NetUtil.DefaultScanRange();
        _unifi = UniFiLogin.Load();
        ShowUniFi();
        Loaded += async (_, _) =>
        {
            if (!OuiDatabase.IsLoaded)
            {
                OuiText.Text = "Herstellerliste wird geladen …";
                await OuiDatabase.EnsureLoadedAsync();
            }
            OuiText.Text = NetworkScanner.OuiStatus();
        };
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        List<IPAddress> ips;
        try { ips = NetUtil.ParseRange(RangeBox.Text, 4096); }
        catch (Exception ex) { StatusText.Text = NetUtil.ErrorText(ex); return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        _hosts.Clear();
        ChangeText.Visibility = Visibility.Collapsed;
        Progress.Maximum = ips.Count;
        Progress.Value = 0;
        var sw = Stopwatch.StartNew();
        var settings = new NetScanSettings { TimeoutMs = (int)(TimeoutBox.Value ?? 700), CheckPorts = PortsBox.IsChecked == true };

        try
        {
            if (_unifi != null && !await _unifi.ApplyAsync(settings, ct))
                ShowUniFiMessage(L.F("UniFi-Konsole „{0}“ nicht gefunden.", _unifi.Address), true);
            var hosts = await NetworkScanner.ScanAsync(ips, settings, Insert,
                (done, count) => Dispatcher.Invoke(() =>
                {
                    Progress.Value = done;
                    StatusText.Text = $"{done}/{ips.Count} Adressen · {count} Geräte";
                }),
                text => Dispatcher.Invoke(() => { StatusText.Text = text; OuiText.Text = NetworkScanner.OuiStatus(); }), ct);
            StatusText.Text = $"Fertig: {hosts.Count} Geräte in {sw.Elapsed.TotalSeconds:0.0} s";
            if (settings.RouterKind == RouterKind.UniFi)
            {
                if (settings.RouterLoggedIn) { StatusText.Text += " · " + settings.RouterSummary; ShowUniFi(); }
                else ShowUniFiMessage(settings.RouterSummary, true);
            }
            if (ScanComparison.CompareAndSave(ips, hosts, settings.CheckPorts) is { } diff)
            {
                ChangeText.Text = diff.Summary;
                ChangeText.Visibility = Visibility.Visible;
                foreach (var h in diff.Missing) Insert(h);   // fehlende Geräte bleiben sichtbar, markiert in der Spalte „Änderung“
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = $"Abgebrochen – {_hosts.Count} Geräte gefunden.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Fehler: " + NetUtil.ErrorText(ex);
        }
        finally
        {
            StartButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            Progress.Value = Progress.Maximum;
            _cts = null;
        }
    }

    /* ------------------------------------------------------------------ UniFi-Anmeldung */

    private bool UniFiWithAccount => UniFiModeBox.SelectedIndex == 1;

    /// <summary>Felder und Status aus der gespeicherten Anmeldung (das Geheimnis selbst wird nie angezeigt).</summary>
    private void ShowUniFi()
    {
        if (_unifi != null)
        {
            UniFiModeBox.SelectedIndex = _unifi.User == "" ? 0 : 1;
            UniFiAddressBox.Text = _unifi.Address;
            UniFiUserBox.Text = _unifi.User;
        }
        UniFiLogoutButton.IsEnabled = _unifi != null;
        UniFiExpander.Header = _unifi == null ? L.T("UniFi-Anmeldung") : L.F("UniFi-Anmeldung · angemeldet an {0}", _unifi.Address);
        UniFiText.Visibility = Visibility.Collapsed;
        UniFiMode_Changed(null, null);
    }

    private void ShowUniFiMessage(string text, bool error)
    {
        UniFiText.Text = text;
        UniFiText.Visibility = Visibility.Visible;
        if (error) UniFiExpander.IsExpanded = true;
    }

    private void UniFiMode_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (UniFiHelp == null) return;   // während InitializeComponent
        UniFiUserPanel.Visibility = UniFiWithAccount ? Visibility.Visible : Visibility.Collapsed;
        UniFiSecretLabel.Text = UniFiWithAccount ? L.T("Kennwort") : L.T("API-Schlüssel");
        UniFiHelp.Text = (UniFiWithAccount
                ? L.T("Ein lokales Konto der Konsole ohne Zwei-Faktor-Anmeldung, am besten nur mit Leserechten.")
                : L.T("Schlüssel erstellen: auf unifi.ui.com unter Settings → API Keys."))
            + " " + L.T("Der Netzwerkscanner übernimmt damit Namen, MAC-Adressen und Modelle aus UniFi. Net-Stuff liest nur und ändert nichts. Die Anmeldung liegt verschlüsselt in Ihrem Windows-Konto und wird nur an diese Konsole gesendet.");
    }

    private void UniFiSecret_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && UniFiLoginButton.IsEnabled) UniFiLogin_Click(sender, e);
    }

    private async void UniFiLogin_Click(object sender, RoutedEventArgs e)
    {
        if (UniFiWithAccount && UniFiUserBox.Text.Trim() == "") { ShowUniFiMessage(L.T("Bitte den Benutzernamen eintragen."), false); return; }
        UniFiLoginButton.IsEnabled = false;
        ShowUniFiMessage(L.T("Anmeldung wird geprüft …"), false);
        try
        {
            var (login, message) = await UniFiLogin.TestAsync(UniFiAddressBox.Text, UniFiWithAccount ? UniFiUserBox.Text : "", UniFiSecretBox.Password, CancellationToken.None);
            if (login == null) { ShowUniFiMessage(message, true); return; }
            login.Save();
            _unifi = login;
            UniFiSecretBox.Clear();
            ShowUniFi();
            ShowUniFiMessage(L.F("Angemeldet und gespeichert – {0}", message), false);
        }
        catch (Exception ex) { ShowUniFiMessage(L.T("Fehler: ") + NetUtil.ErrorText(ex), true); }
        finally { UniFiLoginButton.IsEnabled = true; }
    }

    private void UniFiLogout_Click(object sender, RoutedEventArgs e)
    {
        UniFiLogin.Delete();
        _unifi = null;
        UniFiSecretBox.Clear();
        ShowUniFi();
        ShowUniFiMessage(L.T("Abgemeldet – die gespeicherte Anmeldung ist gelöscht."), false);
    }

    private void Insert(ScanHost h) => Dispatcher.Invoke(() =>
    {
        int i = 0;
        while (i < _hosts.Count && _hosts[i].SortKey < h.SortKey) i++;
        _hosts.Insert(i, h);
    });

    private ScanHost Selected => HostGrid.SelectedItem as ScanHost;

    private void HostGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Selected != null) Main.Navigate("portscan", Selected.Ip);
    }

    private void PortScan_Click(object sender, RoutedEventArgs e) { if (Selected != null) Main.Navigate("portscan", Selected.Ip); }
    private void Ping_Click(object sender, RoutedEventArgs e) { if (Selected != null) Main.Navigate("ping", Selected.Ip); }
    private void OpenHttp_Click(object sender, RoutedEventArgs e) { if (Selected != null) NetUtil.OpenUrl("http://" + Selected.Ip); }
    private void OpenHttps_Click(object sender, RoutedEventArgs e) { if (Selected != null) NetUtil.OpenUrl("https://" + Selected.Ip); }
    private void CopyIp_Click(object sender, RoutedEventArgs e) => CopyText(Selected?.Ip);
    private void CopyMac_Click(object sender, RoutedEventArgs e) => CopyText(Selected?.Mac);

    private void Wol_Click(object sender, RoutedEventArgs e)
    {
        if (Selected == null || Selected.Mac == "") return;
        Main.Navigate("wol", Selected);
    }

    private async void UpdateOui_Click(object sender, RoutedEventArgs e)
    {
        OuiText.Text = "Herstellerliste wird heruntergeladen …";
        try
        {
            await OuiDatabase.EnsureLoadedAsync(forceDownload: true);
            foreach (var h in _hosts) h.Vendor = OuiDatabase.Lookup(h.Mac);
        }
        catch (Exception ex) { OuiText.Text = "Fehler: " + NetUtil.ErrorText(ex); return; }
        OuiText.Text = NetworkScanner.OuiStatus();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_hosts.Count == 0) return;
        var dlg = new SaveFileDialog { Filter = "CSV-Datei|*.csv", FileName = $"netzwerkscan-{DateTime.Now:yyyy-MM-dd-HHmm}.csv" };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, NetworkScanner.ToCsv(_hosts), new UTF8Encoding(true));
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();
}

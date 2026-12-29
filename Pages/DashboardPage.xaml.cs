using System.Windows;
using System.Windows.Media;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Pages;

public partial class DashboardPage : ToolPage
{
    /// <summary>Adapter aus dem Kern + Statusfarbe für die Anzeige.</summary>
    public class AdapterView
    {
        public AdapterView(AdapterInfo a)
        {
            Name = a.Name;
            Description = a.Description;
            Status = a.Status;
            StatusBrush = new SolidColorBrush(a.Up ? Palette.Ok : Color.FromRgb(0x6E, 0x76, 0x81));
            Items = a.Items;
        }

        public string Name { get; }
        public string Description { get; }
        public string Status { get; }
        public Brush StatusBrush { get; }
        public List<CheckItem> Items { get; }
    }

    private bool _loaded;
    private bool _publicShown;   // in dieser Sitzung schon abgefragt – dann aktualisiert „Aktualisieren“ sie mit

    public DashboardPage()
    {
        InitializeComponent();
        AutoBox.IsChecked = AppSettings.Current.AutoPublicInfo;
    }

    public override void OnNavigatedTo(object parameter)
    {
        if (!_loaded) { _loaded = true; Load(AppSettings.Current.AutoPublicInfo); }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Load(_publicShown);
    private void Public_Click(object sender, RoutedEventArgs e) => _ = LoadPublicAsync();

    private void Auto_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.AutoPublicInfo = AutoBox.IsChecked == true;
        AppSettings.Current.SaveLocal();
        if (AutoBox.IsChecked == true && !_publicShown) _ = LoadPublicAsync();
    }

    /// <summary>Adapter liest die App vom Gerät; die öffentliche IP kommt von externen Diensten und wird nur auf Wunsch abgefragt.</summary>
    private void Load(bool withPublic)
    {
        AdapterList.ItemsSource = NetworkOverview.Adapters().Select(a => new AdapterView(a)).ToList();
        if (withPublic) _ = LoadPublicAsync();
        else PublicList.ItemsSource = new[] { new CheckItem("Öffentliche IP", NetworkOverview.PublicInfoHint) };
    }

    private async Task LoadPublicAsync()
    {
        _publicShown = true;
        PublicButton.IsEnabled = false;
        PublicList.ItemsSource = new[] { new CheckItem("Öffentliche IP", "wird ermittelt …") };
        try
        {
            PublicList.ItemsSource = await NetworkOverview.PublicInfoAsync();
        }
        catch (Exception ex)
        {
            PublicList.ItemsSource = new[] { new CheckItem("Fehler", NetUtil.ErrorText(ex), Level.Bad) };
        }
        finally { PublicButton.IsEnabled = true; }
    }
}

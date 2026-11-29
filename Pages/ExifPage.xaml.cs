using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Pages;

/// <summary>Exif-Checker (Windows): Foto öffnen, hineinziehen oder per Adresse laden – Metadaten auswerten, bereinigte Kopie speichern.</summary>
public partial class ExifPage : ToolPage
{
    private const string Patterns = "*.jpg;*.jpeg;*.heic;*.heif;*.png;*.webp;*.tif;*.tiff;*.dng;*.cr2;*.cr3;*.nef;*.arw;*.orf;*.rw2;*.raf;*.avif;*.gif";

    private byte[] _data;
    private ExifResult _result;
    private PanelCheckSink _sink;

    public ExifPage()
    {
        InitializeComponent();
    }

    public override void OnNavigatedTo(object parameter)
    {
        if (parameter is not string s || string.IsNullOrWhiteSpace(s)) return;
        if (File.Exists(s)) LoadFile(s);
        else UrlBox.Text = s;
    }

    // Verlauf/Favoriten: nur Web-Adressen lassen sich wieder öffnen
    public override string PrimaryTarget => UrlBox.Text?.Trim() ?? "";

    public override void SetPrimaryTarget(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && File.Exists(value.Trim('"'))) LoadFile(value.Trim('"'));
        else UrlBox.Text = value;
    }

    /* ------------------------------------------------------------------ Laden */

    private void File_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = $"{L.T("Bilder")}|{Patterns}|{L.T("Alle Dateien")}|*.*" };
        if (dlg.ShowDialog() == true) LoadFile(dlg.FileName);
    }

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Page_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && File.Exists(files[0])) LoadFile(files[0]);
    }

    private void LoadFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > ExifChecker.MaxBytes) { StatusText.Text = L.T("Die Datei ist zu groß (über 80 MB)."); return; }
            Show(File.ReadAllBytes(path), Path.GetFileName(path));
        }
        catch (Exception ex) { StatusText.Text = L.T("Fehler: ") + NetUtil.ErrorText(ex); }
    }

    private void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Url_Click(sender, e);
    }

    private async void Url_Click(object sender, RoutedEventArgs e)
    {
        var url = UrlBox.Text?.Trim();
        if (string.IsNullOrEmpty(url) || !CheckButton.IsEnabled) return;
        if (File.Exists(url.Trim('"'))) { LoadFile(url.Trim('"')); return; }   // lokaler Pfad eingefügt
        CheckButton.IsEnabled = false;
        StatusText.Text = L.T("Bild wird geladen …");
        try
        {
            using var cts = new CancellationTokenSource(60000);
            var (data, name) = await ExifChecker.DownloadAsync(url, cts.Token);
            Show(data, name);
        }
        catch (Exception ex) { StatusText.Text = ex is InvalidOperationException ? ex.Message : L.T("Fehler: ") + NetUtil.ErrorText(ex); }
        finally { CheckButton.IsEnabled = true; }
    }

    /* ------------------------------------------------------------------ Anzeigen */

    private void Show(byte[] data, string name)
    {
        _sink = new PanelCheckSink(ResultsPanel);
        try
        {
            _result = ExifChecker.Analyze(data, name);
            _data = data;
        }
        catch (Exception ex)
        {
            _result = null;
            _data = null;
            PreviewRow.Visibility = Visibility.Collapsed;
            StatusText.Text = ex is InvalidOperationException ? ex.Message : L.T("Fehler: ") + NetUtil.ErrorText(ex);
            return;
        }

        StatusText.Text = "";
        foreach (var section in _result.Sections) _sink.Add(section);
        _sink.Finish();

        PreviewRow.Visibility = Visibility.Visible;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(data, false);
            bmp.DecodePixelWidth = 600;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            Preview.Source = bmp;
            PreviewCard.Visibility = Visibility.Visible;
        }
        catch { Preview.Source = null; PreviewCard.Visibility = Visibility.Collapsed; }   // HEIC ohne Codec, RAW

        var verdict = _result.Sections[0].Items[0];
        SummaryText.Text = $"{name} · {verdict.Value}";
        SummaryText.Foreground = verdict.Level switch
        {
            Level.Bad => new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)),
            Level.Warn => new SolidColorBrush(Color.FromRgb(0xD2, 0x99, 0x22)),
            Level.Ok => new SolidColorBrush(Color.FromRgb(0x10, 0x7C, 0x10)),
            _ => (Brush)FindResource("TextFillColorPrimaryBrush"),
        };
        StripButton.IsEnabled = _result.CanStrip;
        StripButton.ToolTip = _result.CanStrip ? null : L.T("Für dieses Format nicht möglich (nur JPEG, PNG, WebP). iPhone: beim Teilen unter „Optionen“ den Standort abwählen.");
        MapButton.Visibility = _result.HasLocation ? Visibility.Visible : Visibility.Collapsed;
    }

    /* ------------------------------------------------------------------ Aktionen */

    private void Strip_Click(object sender, RoutedEventArgs e)
    {
        if (_data == null || _result == null) return;
        try
        {
            var clean = ExifChecker.StripMetadata(_data);
            if (clean == null) { StatusText.Text = L.T("Für dieses Format nicht möglich (nur JPEG, PNG, WebP)."); return; }
            var ext = Path.GetExtension(_result.FileName).TrimStart('.');
            if (ext == "") ext = _result.Format.ToLowerInvariant() == "jpeg" ? "jpg" : _result.Format.ToLowerInvariant();
            var dlg = new SaveFileDialog
            {
                FileName = Path.GetFileNameWithoutExtension(_result.FileName) + "-ohne-metadaten." + ext,
                Filter = $"{L.T("Bild")} (*.{ext})|*.{ext}",
            };
            if (dlg.ShowDialog() != true) return;
            File.WriteAllBytes(dlg.FileName, clean);
            StatusText.Text = L.F("Gespeichert: {0} ({1} statt {2})", Path.GetFileName(dlg.FileName), SiteCopier.FormatSize(clean.Length), SiteCopier.FormatSize(_data.Length));
        }
        catch (Exception ex) { StatusText.Text = ex is InvalidOperationException ? ex.Message : L.T("Fehler: ") + NetUtil.ErrorText(ex); }
    }

    private void Map_Click(object sender, RoutedEventArgs e)
    {
        if (_result?.MapUrl is { } url) NetUtil.OpenUrl(url);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_result != null) CopyText(string.Concat(_result.Sections.Select(s => s.ToText())));
    }
}

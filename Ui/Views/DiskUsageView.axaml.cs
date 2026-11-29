using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetStuff.Infrastructure;
using NetStuff.Services;
using NetStuff.Ui.Infrastructure;

namespace NetStuff.Ui.Views;

/// <summary>Speicher-Checker: Ordnergrößen wie TreeSize, Aufräum-Kandidaten, alte Dateien, Duplikate – auch auf Netzwerkfreigaben.</summary>
public partial class DiskUsageView : ToolView
{
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource _cts;
    private DiskAnalyzer _scanner;
    private DiskNode _root, _current;
    private DiskReport _report;
    private List<DuplicateGroup> _dups;
    private string _text = "";
    private bool _locationsLoaded;

    /// <summary>Mac-App-Store-Build: macOS gibt nur Ordner frei, die im Auswahldialog gewählt wurden.</summary>
    private static bool Sandboxed => Environment.GetEnvironmentVariable("APP_SANDBOX_CONTAINER_ID") != null;

    private static string RevealText => OperatingSystem.IsWindows() ? "Im Explorer zeigen" : "Im Finder zeigen";

    public DiskUsageView()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _timer.Tick += (_, _) => ShowProgress();

        RevealCurrentButton.Content = L.T(RevealText);
        foreach (var g in Grids)
        {
            if (g.ContextMenu?.Items.Count > 0 && g.ContextMenu.Items[0] is MenuItem m) m.Header = L.T(RevealText);
            g.AddHandler(PointerPressedEvent, Grid_RightPressed, RoutingStrategies.Tunnel);
        }
        if (OperatingSystem.IsWindows()) TargetBox.PlaceholderText = @"C:\  ·  D:\Daten  ·  \\server\freigabe";
        NetworkHint.Text = L.T(OperatingSystem.IsWindows()
            ? "Netzwerkfreigaben: UNC-Pfad wie \\\\server\\freigabe eingeben oder ein verbundenes Netzlaufwerk wählen. Über das Netzwerk dauert der Scan länger – Unterordner werden parallel gelesen."
            : Sandboxed
                ? "Netzwerkfreigaben zuerst im Finder verbinden (⌘K, z. B. smb://nas/freigabe). macOS gibt der App nur Ordner frei, die über „…“ ausgewählt werden – die Schnellauswahl öffnet daher den Auswahldialog."
                : "Netzwerkfreigaben zuerst im Finder verbinden (⌘K, z. B. smb://nas/freigabe) – sie erscheinen dann unter /Volumes in der Schnellauswahl. Über das Netzwerk dauert der Scan länger – Unterordner werden parallel gelesen.");
        if (UiOptions.DataDir != null) TargetBox.Text = Platform.DataDir;   // Testmodus
        Loaded += (_, _) => LoadLocations();
    }

    /// <summary>Rechtsklick markiert die Zeile unter dem Mauszeiger (sonst würde das Menü auf die alte Auswahl wirken).</summary>
    private static void Grid_RightPressed(object sender, PointerPressedEventArgs e)
    {
        if (sender is not DataGrid g || !e.GetCurrentPoint(g).Properties.IsRightButtonPressed) return;
        var row = (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(true);
        if (row?.DataContext is { } item && g.SelectedItems?.Contains(item) != true) g.SelectedItem = item;
    }

    private DataGrid[] Grids => new[] { ContentGrid, LargestGrid, OldGrid, DupGrid };

    public override void OnNavigatedTo(string parameter)
    {
        if (!string.IsNullOrEmpty(parameter) && _cts == null) TargetBox.Text = parameter;
    }

    public override void RunNow() => Start_Click(null, null);

    private async void LoadLocations()
    {
        if (_locationsLoaded) return;
        _locationsLoaded = true;
        // Getrennte Netzlaufwerke können beim Abfragen hängen – darum im Hintergrund
        var list = await Task.Run(DiskAnalyzer.Locations);
        foreach (var loc in list)
        {
            var content = new StackPanel { MinWidth = 170 };
            content.Children.Add(new TextBlock { Text = (loc.Kind == "Netzlaufwerk" ? "🌐 " : loc.Kind == "Ordner" ? "📁 " : "💽 ") + loc.Title, FontWeight = FontWeight.SemiBold });
            content.Children.Add(new TextBlock { Text = loc.Detail, FontSize = 11, Opacity = 0.75 });
            if (loc.Total > 0)
                content.Children.Add(new ProgressBar { Value = loc.UsedPercent, Maximum = 100, Height = 4, MinHeight = 0, MinWidth = 0, Margin = new Thickness(0, 4, 0, 0) });
            var b = new Button { Content = content, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 6), HorizontalContentAlignment = HorizontalAlignment.Left };
            b.Click += async (_, _) =>
            {
                if (_cts != null) return;
                if (Sandboxed)
                {
                    var picked = await PickFolderAsync(L.T("Ordner wählen"));
                    if (picked == null) return;
                    TargetBox.Text = picked;
                }
                else TargetBox.Text = loc.Path;
                Start_Click(null, null);
            };
            LocationsPanel.Children.Add(b);
        }
    }

    private void TargetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && StartButton.IsEnabled) Start_Click(sender, e);
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync(L.T("Ordner wählen"));
        if (folder != null) TargetBox.Text = folder;
    }

    /* ------------------------------------------------------------ Scan */

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) return;
        var path = (TargetBox.Text ?? "").Trim();
        if (path == "") { StatusText.Text = L.T("Bitte einen Ordner, ein Laufwerk oder eine Freigabe angeben."); return; }

        _cts = new CancellationTokenSource();
        _scanner = new DiskAnalyzer();
        SetBusy(true);
        StatusText.Text = DiskAnalyzer.IsNetworkPath(path) ? L.T("Lese Netzwerkfreigabe …") : L.T("Lese Ordner …");
        _timer.Start();
        try
        {
            _root = await _scanner.ScanAsync(path, _cts.Token);
            StatusText.Text = L.T("Werte aus …");
            int years = SelectedYears();
            var root = _root;
            var (report, old) = await Task.Run(() => (DiskAnalyzer.Analyze(root), DiskAnalyzer.OldFiles(root, years)));
            _report = report;
            ShowResults(old);
            StatusText.Text = (_scanner.Cancelled ? L.T("Abgebrochen – Teilergebnis") : L.T("Fertig")) + " · "
                + L.F("{0} in {1:N0} Dateien, {2:N0} Ordner, {3:0.0} s", _root.SizeText, _root.Files, _root.Dirs, _scanner.Elapsed.TotalSeconds);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex is InvalidOperationException ? ex.Message : L.T("Fehler: ") + NetUtil.ErrorText(ex);
        }
        finally
        {
            _timer.Stop();
            _cts = null;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        StartButton.IsEnabled = !busy;
        StopButton.IsEnabled = busy;
        DupButton.IsEnabled = !busy && _root != null;
        DupDeleteButton.IsEnabled = !busy && _dups is { Count: > 0 };
        CopyButton.IsEnabled = CsvButton.IsEnabled = !busy && _root != null;
        Tabs.IsEnabled = !busy && _root != null;
        Progress.IsIndeterminate = busy;
        if (!busy) Progress.Value = 0;
    }

    private void ShowProgress()
    {
        var s = _scanner;
        if (s == null || _cts == null) return;
        StatusText.Text = L.F("{0:N0} Dateien · {1:N0} Ordner · {2}", s.FilesFound, s.DirsFound, DiskAnalyzer.FormatSize(s.BytesFound))
            + (s.CurrentPath != null ? " · " + s.CurrentPath : "");
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        StatusText.Text = L.T("Wird abgebrochen …");
    }

    private void ShowResults(OldFilesResult old)
    {
        var sections = DiskAnalyzer.Sections(_scanner, _report, old);
        SummaryPanel.Children.Clear();
        foreach (var s in sections) SummaryPanel.Children.Add(UiFactory.Section(s));
        _text = string.Concat(sections.Select(s => s.ToText()));

        FolderTree.ItemsSource = new[] { _root };
        ShowFolder(_root);
        Dispatcher.UIThread.Post(() =>
        {
            if (FolderTree.ContainerFromIndex(0) is TreeViewItem item) item.IsExpanded = true;
        }, DispatcherPriority.Loaded);
        LargestGrid.ItemsSource = _report.LargestFiles;
        TypesGrid.ItemsSource = _report.Types;
        ShowOld(old);
        _dups = null;
        DupGrid.ItemsSource = null;
        DupStatus.Text = "";
        DupDeleteButton.IsEnabled = false;
        Tabs.SelectedIndex = 0;
    }

    /* ------------------------------------------------------------ Ordner */

    private void ShowFolder(DiskNode node)
    {
        if (node == null || !node.IsDir) return;
        _current = node;
        CurrentPathText.Text = node.FullPath + "  ·  " + node.SizeText + (node.Error != null ? "  ·  ⚠ " + node.Error : "");
        ContentGrid.ItemsSource = node.Items;
    }

    private void FolderTree_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FolderTree.SelectedItem is DiskNode n) ShowFolder(n);
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.Parent != null) ShowFolder(_current.Parent);
    }

    private void RevealCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_current != null) DiskAnalyzer.Reveal(_current.FullPath);
    }

    private void ContentGrid_DoubleTapped(object sender, TappedEventArgs e)
    {
        if (ContentGrid.SelectedItem is not DiskNode n) return;
        if (n.IsDir) ShowFolder(n);
        else DiskAnalyzer.Reveal(n.FullPath);
    }

    private void Grid_DoubleTapped(object sender, TappedEventArgs e)
    {
        var path = PathOf((sender as DataGrid)?.SelectedItem);
        if (path != null) DiskAnalyzer.Reveal(path);
    }

    private static string PathOf(object item) => item switch
    {
        DiskNode n => n.FullPath,
        DuplicateGroup g => g.FirstPath,
        _ => null,
    };

    /// <summary>Ausgewählte Zeile der Tabelle im sichtbaren Reiter.</summary>
    private object SelectedRow() => Tabs.SelectedIndex switch
    {
        1 => ContentGrid.SelectedItem,
        2 => LargestGrid.SelectedItem,
        4 => OldGrid.SelectedItem,
        5 => DupGrid.SelectedItem,
        _ => null,
    };

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var path = PathOf(SelectedRow());
        if (path != null) DiskAnalyzer.Reveal(path);
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        var item = SelectedRow();
        CopyText(item is DuplicateGroup g ? g.PathsText : PathOf(item));
    }

    /* ------------------------------------------------------------ Alte Dateien */

    private int SelectedYears() => (YearsBox.SelectedItem as ComboBoxItem)?.Tag is string s && int.TryParse(s, out var y) ? y : 2;

    private async void Years_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_root == null || OldGrid == null) return;
        int years = SelectedYears();
        var root = _root;
        ShowOld(await Task.Run(() => DiskAnalyzer.OldFiles(root, years)));
    }

    private void ShowOld(OldFilesResult old)
    {
        OldGrid.ItemsSource = old.Largest;
        OldSummary.Text = L.F("{0} in {1:N0} Dateien ({2:0.0} % des Ordners)", DiskAnalyzer.FormatSize(old.Size), old.Count, old.Percent)
            + (old.Count > old.Largest.Count ? " · " + L.F("die {0:N0} größten werden angezeigt", old.Largest.Count) : "");
    }

    /* ------------------------------------------------------------ Duplikate */

    private async void Dup_Click(object sender, RoutedEventArgs e)
    {
        if (_root == null || _cts != null) return;
        long min = (MinSizeBox.SelectedItem as ComboBoxItem)?.Tag is string s && long.TryParse(s, out var m) ? m : 1 << 20;
        _cts = new CancellationTokenSource();
        StartButton.IsEnabled = DupButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        Progress.IsIndeterminate = false;
        Progress.Maximum = 1;
        Progress.Value = 0;
        DupGrid.ItemsSource = null;
        DupStatus.Text = L.T("Vergleiche Dateien …");
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            if (p.Total <= 0) return;
            Progress.Maximum = p.Total;
            Progress.Value = p.Done;
            DupStatus.Text = L.F("{0} von {1} gelesen", DiskAnalyzer.FormatSize(p.Done), DiskAnalyzer.FormatSize(p.Total));
        });
        try
        {
            var groups = await DiskAnalyzer.FindDuplicatesAsync(_root, min, progress, _cts.Token);
            _dups = groups;
            ShowDups();
            _text += DupText();
        }
        catch (OperationCanceledException) { DupStatus.Text = L.T("Abgebrochen"); }
        catch (Exception ex) { DupStatus.Text = L.T("Fehler: ") + NetUtil.ErrorText(ex); }
        finally
        {
            _cts = null;
            StartButton.IsEnabled = DupButton.IsEnabled = true;
            DupDeleteButton.IsEnabled = _dups is { Count: > 0 };
            StopButton.IsEnabled = false;
            Progress.Value = 0;
        }
    }

    private void ShowDups()
    {
        DupGrid.ItemsSource = null;
        DupGrid.ItemsSource = _dups;
        DupDeleteButton.IsEnabled = _dups is { Count: > 0 };
        DupStatus.Text = _dups == null ? "" : _dups.Count == 0
            ? L.T("Keine Duplikate gefunden.")
            : L.F("{0:N0} Gruppen · {1} verschwendet", _dups.Count, DiskAnalyzer.FormatSize(_dups.Sum(g => g.Wasted)));
    }

    private string DupText() => _dups is { Count: > 0 }
        ? new CheckSection("Duplikate", _dups.Take(30).Select(g => new CheckItem(g.Name, $"{g.CountText} × {g.SizeText} → {g.WastedText}\n{g.PathsText}"))).ToText()
        : "";

    /* ------------------------------------------------------------ Löschen */

    /// <summary>Markierte Zeilen der Tabelle im sichtbaren Reiter.</summary>
    private List<object> SelectedRows()
    {
        var grid = Tabs.SelectedIndex switch
        {
            1 => ContentGrid,
            2 => LargestGrid,
            4 => OldGrid,
            5 => DupGrid,
            _ => null,
        };
        return grid?.SelectedItems?.Cast<object>().ToList() ?? new List<object>();
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => _ = DeleteAsync(SelectedRows().OfType<DiskNode>().ToList(), null);

    private void DeleteDup_Click(object sender, RoutedEventArgs e) => _ = DeleteAsync(null, SelectedRows().OfType<DuplicateGroup>().ToList());

    private void DeleteSelected_Click(object sender, RoutedEventArgs e) => _ = DeleteAsync(ContentGrid.SelectedItems.OfType<DiskNode>().ToList(), null);

    private void DeleteDupSelected_Click(object sender, RoutedEventArgs e)
    {
        var groups = DupGrid.SelectedItems.OfType<DuplicateGroup>().ToList();
        if (groups.Count == 0) { DupStatus.Text = L.T(OperatingSystem.IsMacOS() ? "Bitte zuerst Gruppen markieren (⌘A für alle)." : "Bitte zuerst Gruppen markieren (Strg+A für alle)."); return; }
        _ = DeleteAsync(null, groups);
    }

    /// <summary>Entf – am Mac auch ⌘⌫ wie im Finder.</summary>
    private static bool IsDeleteKey(KeyEventArgs e) =>
        e.Key == Key.Delete || (e.Key == Key.Back && e.KeyModifiers.HasFlag(KeyModifiers.Meta));

    private void Grid_KeyDown(object sender, KeyEventArgs e)
    {
        if (!IsDeleteKey(e) || sender is not DataGrid g) return;
        e.Handled = true;
        if (g == DupGrid) _ = DeleteAsync(null, g.SelectedItems.OfType<DuplicateGroup>().ToList());
        else _ = DeleteAsync(g.SelectedItems.OfType<DiskNode>().ToList(), null);
    }

    private void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        if (!IsDeleteKey(e) || FolderTree.SelectedItem is not DiskNode n) return;
        e.Handled = true;
        _ = DeleteAsync(new List<DiskNode> { n }, null);
    }

    /// <summary>Löschen mit Sicherheitsabfrage: lokal in den Papierkorb, ohne Papierkorb (NAS) nur nach zweiter Bestätigung endgültig.</summary>
    private async Task DeleteAsync(List<DiskNode> nodes, List<DuplicateGroup> groups)
    {
        if (_root == null || _cts != null) return;
        var plan = groups != null ? DiskCleaner.PlanDuplicates(groups) : DiskCleaner.Plan(nodes ?? new List<DiskNode>());
        if (plan.IsEmpty)
        {
            StatusText.Text = groups is { Count: > 0 } || nodes is { Count: > 0 }
                ? L.T("Nichts zu löschen – der analysierte Ordner selbst wird hier nicht gelöscht.")
                : L.T("Bitte zuerst Einträge markieren.");
            return;
        }
        var title = plan.Permanent ? L.T("Endgültig löschen") : L.T("In den Papierkorb verschieben");
        if (!await ConfirmAsync(title, DiskCleaner.Prompt(plan, groups), plan.Permanent ? L.T("Endgültig löschen") : L.T("In den Papierkorb"), plan.Permanent)) return;
        if (plan.Permanent && !await ConfirmAsync(title, L.F("Wirklich {0} endgültig löschen? Das lässt sich nicht rückgängig machen.", DiskAnalyzer.FormatSize(plan.Bytes)),
                L.T("Endgültig löschen"), true)) return;

        _cts = new CancellationTokenSource();
        SetBusy(true);
        var progress = new Progress<string>(p => StatusText.Text = L.T("Lösche …") + " " + p);
        try
        {
            var ct = _cts.Token;
            var result = await Task.Run(() => DiskCleaner.Execute(plan, progress, ct));
            DiskCleaner.ApplyToTree(result, _dups);
            await RefreshAfterDeleteAsync();
            StatusText.Text = DiskCleaner.ResultText(result);
            if (result.Errors.Count > 0)
                await ConfirmAsync("Net-Stuff", DiskCleaner.ErrorText(result), "OK", false, null);
        }
        catch (Exception ex) { StatusText.Text = L.T("Fehler: ") + NetUtil.ErrorText(ex); }
        finally
        {
            _cts = null;
            SetBusy(false);
        }
    }

    /// <summary>Nach dem Löschen: Auswertung, Listen und Übersicht mit dem bereinigten Baum neu berechnen.</summary>
    private async Task RefreshAfterDeleteAsync()
    {
        var root = _root;
        int years = SelectedYears();
        var (report, old) = await Task.Run(() => (DiskAnalyzer.Analyze(root), DiskAnalyzer.OldFiles(root, years)));
        _report = report;
        var sections = DiskAnalyzer.Sections(_scanner, _report, old);
        SummaryPanel.Children.Clear();
        foreach (var s in sections) SummaryPanel.Children.Add(UiFactory.Section(s));
        _text = string.Concat(sections.Select(s => s.ToText())) + DupText();
        LargestGrid.ItemsSource = _report.LargestFiles;
        TypesGrid.ItemsSource = _report.Types;
        ShowOld(old);
        if (_dups != null) ShowDups();
        var cur = _current;
        while (cur != null && cur.IsRemoved) cur = cur.Parent;
        ShowFolder(cur ?? _root);
    }

    /* ------------------------------------------------------------ Export */

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyText(_text);

    private async void Csv_Click(object sender, RoutedEventArgs e)
    {
        if (_root == null) return;
        var name = string.Concat((_root.Name == "" ? _root.FullPath : _root.Name).Split(Path.GetInvalidFileNameChars())).Trim();
        try
        {
            var saved = await SaveTextAsync($"Speicher {(name == "" ? "Laufwerk" : name)} {DateTime.Now:yyyy-MM-dd}.csv", "CSV", "csv", DiskAnalyzer.FoldersCsv(_root));
            if (saved != null) StatusText.Text = L.F("Gespeichert: {0}", saved);
        }
        catch (Exception ex) { StatusText.Text = L.T("Fehler: ") + NetUtil.ErrorText(ex); }
    }
}

using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Pages;

/// <summary>Speicher-Checker: Ordnergrößen wie TreeSize, Aufräum-Kandidaten, alte Dateien, Duplikate – auch auf Netzwerkfreigaben.</summary>
public partial class DiskUsagePage : ToolPage
{
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource _cts;
    private DiskAnalyzer _scanner;
    private DiskNode _root, _current;
    private DiskReport _report;
    private List<CleanupSuggestion> _suggestions = new();
    private List<VersionGroup> _versions;
    private List<DuplicateGroup> _dups;
    private string _text = "";

    public DiskUsagePage()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _timer.Tick += (_, _) => ShowProgress();
        Loaded += async (_, _) => await LoadLocationsAsync();
    }

    public override void OnNavigatedTo(object parameter)
    {
        if (parameter is string s && s != "" && _cts == null) TargetBox.Text = s;
    }

    private async Task LoadLocationsAsync()
    {
        if (LocationsPanel.Children.Count > 0) return;
        // Getrennte Netzlaufwerke können beim Abfragen hängen – darum im Hintergrund
        var list = await Task.Run(DiskAnalyzer.Locations);
        foreach (var loc in list)
        {
            var bar = new ProgressBar { Value = loc.UsedPercent, Maximum = 100, Height = 4, Margin = new Thickness(0, 4, 0, 0), Visibility = loc.Total > 0 ? Visibility.Visible : Visibility.Collapsed };
            var content = new StackPanel { MinWidth = 170 };
            content.Children.Add(new TextBlock { Text = (loc.Kind == "Netzlaufwerk" ? "🌐 " : loc.Kind == "Ordner" ? "📁 " : "💽 ") + loc.Title, FontWeight = FontWeights.SemiBold });
            content.Children.Add(new TextBlock { Text = loc.Detail, FontSize = 11, Opacity = 0.75 });
            content.Children.Add(bar);
            var b = new Wpf.Ui.Controls.Button { Content = content, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 6, 10, 6), Tag = loc.Path, HorizontalContentAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) =>
            {
                if (_cts != null) return;
                TargetBox.Text = loc.Path;
                Start_Click(null, null);
            };
            LocationsPanel.Children.Add(b);
        }
    }

    private void TargetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && StartButton.IsEnabled) Start_Click(sender, e);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = L.T("Ordner wählen") };
        if (Directory.Exists(TargetBox.Text)) dlg.InitialDirectory = TargetBox.Text;
        if (dlg.ShowDialog() == true) TargetBox.Text = dlg.FolderName;
    }

    /* ------------------------------------------------------------ Scan */

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) return;
        var path = TargetBox.Text.Trim();
        if (path == "") { StatusText.Text = L.T("Bitte einen Ordner, ein Laufwerk oder eine Freigabe angeben."); return; }

        _cts = new CancellationTokenSource();
        _scanner = new DiskAnalyzer();
        SetBusy(true);
        Progress.IsIndeterminate = true;
        StatusText.Text = DiskAnalyzer.IsNetworkPath(path) ? L.T("Lese Netzwerkfreigabe …") : L.T("Lese Ordner …");
        _timer.Start();
        try
        {
            _root = await _scanner.ScanAsync(path, _cts.Token);
            StatusText.Text = L.T("Werte aus …");
            int years = SelectedYears();
            var (report, old) = await Task.Run(() => (DiskAnalyzer.Analyze(_root), DiskAnalyzer.OldFiles(_root, years)));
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
        DupButton.IsEnabled = VersionButton.IsEnabled = !busy && _root != null;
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
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (FolderTree.ItemContainerGenerator.ContainerFromIndex(0) is TreeViewItem item) item.IsExpanded = true;
        });
        LargestGrid.ItemsSource = _report.LargestFiles;
        TypesGrid.ItemsSource = _report.Types;
        ShowOld(old);
        _dups = null;
        DupGrid.ItemsSource = null;
        DupStatus.Text = "";
        VersionGrid.ItemsSource = null;
        VersionStatus.Text = "";
        _versions = null;
        _suggestions = DiskCleanup.Suggestions(_report);
        ShowSuggestions();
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

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is DiskNode n) ShowFolder(n);
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.Parent != null) ShowFolder(_current.Parent);
    }

    private void RevealCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_current != null) DiskAnalyzer.Reveal(_current.FullPath);
    }

    private void ContentGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ContentGrid.SelectedItem is not DiskNode n) return;
        if (n.IsDir) ShowFolder(n);
        else DiskAnalyzer.Reveal(n.FullPath);
    }

    private void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var path = PathOf((sender as DataGrid)?.SelectedItem);
        if (path != null) DiskAnalyzer.Reveal(path);
    }

    private static string PathOf(object item) => item switch
    {
        DiskNode n => n.FullPath,
        DuplicateGroup g => g.FirstPath,
        CleanupSuggestion s => s.FullPath,
        VersionFile v => v.FullPath,
        _ => null,
    };

    private static object MenuTarget(object sender)
    {
        var target = ((sender as MenuItem)?.Parent as ContextMenu)?.PlacementTarget;
        return target switch
        {
            DataGrid g => g.SelectedItem,
            TreeViewItem t => t.DataContext,
            _ => null,
        };
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var path = PathOf(MenuTarget(sender));
        if (path != null) DiskAnalyzer.Reveal(path);
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        var item = MenuTarget(sender);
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

    /* ------------------------------------------------------------ Aufräumen */

    private void SafetyBox_Changed(object sender, SelectionChangedEventArgs e) => ShowSuggestions();

    private void ShowSuggestions()
    {
        if (CleanupGrid == null || CleanupSummary == null) return;
        var tag = (SafetyBox.SelectedItem as ComboBoxItem)?.Tag as string;
        CleanupGrid.ItemsSource = string.IsNullOrEmpty(tag) ? _suggestions : _suggestions.Where(s => s.Safety.ToString() == tag).ToList();
        long Sum(CleanupSafety s) => _suggestions.Where(x => x.Safety == s).Sum(x => x.Size);
        CleanupSummary.Text = _suggestions.Count == 0
            ? L.T("Keine Löschvorschläge.")
            : L.F("Gefahrlos {0} · Prüfen {1} · Nicht löschen {2}", DiskAnalyzer.FormatSize(Sum(CleanupSafety.Safe)),
                DiskAnalyzer.FormatSize(Sum(CleanupSafety.Review)), DiskAnalyzer.FormatSize(Sum(CleanupSafety.Keep)));
    }

    /* ------------------------------------------------------------ Versionen */

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Beim ersten Öffnen automatisch suchen (liest nur gleich große Dateien, geht schnell)
        if (e.OriginalSource == Tabs && Tabs.SelectedItem == VersionTab && VersionGrid.ItemsSource == null && _root != null && _cts == null
            && string.IsNullOrEmpty(VersionStatus.Text))
            Versions_Click(null, null);
    }

    private void ShowVersions()
    {
        var groups = _versions ?? new List<VersionGroup>();
        var view = new ListCollectionView(groups.SelectMany(g => g.Files).ToList());
        //EXP view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(VersionFile.GroupLabel)));
        VersionGrid.ItemsSource = view;
        var files = groups.SelectMany(g => g.Files).Where(f => !f.Keep).ToList();
        VersionStatus.Text = groups.Count == 0
            ? L.T("Keine Dateien mit mehreren Versionen gefunden.")
            : L.F("{0:N0} Gruppen · identische Kopien {1} · ältere Versionen {2}", groups.Count,
                DiskAnalyzer.FormatSize(files.Where(f => f.Safety == CleanupSafety.Safe).Sum(f => f.Size)),
                DiskAnalyzer.FormatSize(files.Where(f => f.Safety == CleanupSafety.Review).Sum(f => f.Size)));
    }

    private async void Versions_Click(object sender, RoutedEventArgs e)
    {
        if (_root == null || _cts != null) return;
        _cts = new CancellationTokenSource();
        StartButton.IsEnabled = DupButton.IsEnabled = VersionButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        Progress.IsIndeterminate = true;
        VersionGrid.ItemsSource = null;
        VersionStatus.Text = L.T("Suche Versionen …");
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            if (p.Total <= 0) return;
            Progress.IsIndeterminate = false;
            Progress.Maximum = p.Total;
            Progress.Value = p.Done;
            VersionStatus.Text = L.F("Vergleiche Inhalte: {0} von {1}", DiskAnalyzer.FormatSize(p.Done), DiskAnalyzer.FormatSize(p.Total));
        });
        try
        {
            var groups = await DiskCleanup.FindVersionsAsync(_root, progress, _cts.Token);
            _versions = groups;
            ShowVersions();
            _text += DiskCleanup.VersionSummary(groups).ToText();
        }
        catch (OperationCanceledException) { VersionStatus.Text = L.T("Abgebrochen"); }
        catch (Exception ex) { VersionStatus.Text = L.T("Fehler: ") + NetUtil.ErrorText(ex); }
        finally
        {
            _cts = null;
            StartButton.IsEnabled = DupButton.IsEnabled = VersionButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            Progress.IsIndeterminate = false;
            Progress.Value = 0;
        }
    }

    /* ------------------------------------------------------------ Duplikate */

    private async void Dup_Click(object sender, RoutedEventArgs e)
    {
        if (_root == null || _cts != null) return;
        long min = (MinSizeBox.SelectedItem as ComboBoxItem)?.Tag is string s && long.TryParse(s, out var m) ? m : 1 << 20;
        _cts = new CancellationTokenSource();
        StartButton.IsEnabled = DupButton.IsEnabled = VersionButton.IsEnabled = false;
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
            StartButton.IsEnabled = DupButton.IsEnabled = VersionButton.IsEnabled = true;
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

    private static List<object> MenuTargets(object sender)
    {
        var target = ((sender as MenuItem)?.Parent as ContextMenu)?.PlacementTarget;
        return target switch
        {
            DataGrid g => g.SelectedItems.Cast<object>().ToList(),
            TreeViewItem t => new List<object> { t.DataContext },
            _ => new List<object>(),
        };
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteRows(MenuTargets(sender));

    /// <summary>Ordner, Vorschläge oder Versionen löschen – „Nicht löschen“ und die zu behaltende Version bleiben unangetastet.</summary>
    private void DeleteRows(IEnumerable<object> rows)
    {
        var nodes = DiskCleanup.DeletableNodes(rows, out int skipped);
        if (nodes.Count == 0 && skipped > 0)
        {
            StatusText.Text = L.T("Als „Nicht löschen“ bzw. „Behalten“ eingestuft – wird hier nicht gelöscht. Wenn es wirklich weg soll: im Reiter Ordner löschen.");
            return;
        }
        _ = DeleteAsync(nodes, null);
    }

    private void DeleteDup_Click(object sender, RoutedEventArgs e) => _ = DeleteAsync(null, MenuTargets(sender).OfType<DuplicateGroup>().ToList());

    private void DeleteSelected_Click(object sender, RoutedEventArgs e) => _ = DeleteAsync(ContentGrid.SelectedItems.OfType<DiskNode>().ToList(), null);

    private void DeleteDupSelected_Click(object sender, RoutedEventArgs e)
    {
        var groups = DupGrid.SelectedItems.OfType<DuplicateGroup>().ToList();
        if (groups.Count == 0) { DupStatus.Text = L.T("Bitte zuerst Gruppen markieren (Strg+A für alle)."); return; }
        _ = DeleteAsync(null, groups);
    }

    private void Grid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || sender is not DataGrid g) return;
        e.Handled = true;
        if (g == DupGrid) _ = DeleteAsync(null, g.SelectedItems.OfType<DuplicateGroup>().ToList());
        else DeleteRows(g.SelectedItems.Cast<object>().ToList());
    }

    private void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || FolderTree.SelectedItem is not DiskNode n) return;
        e.Handled = true;
        _ = DeleteAsync(new List<DiskNode> { n }, null);
    }

    /// <summary>Löschen mit Sicherheitsabfrage: lokal in den Papierkorb, ohne Papierkorb (NAS, USB) nur nach zweiter Bestätigung endgültig.</summary>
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
        var owner = Window.GetWindow(this);
        var title = plan.Permanent ? L.T("Endgültig löschen") : L.T("In den Papierkorb verschieben");
        if (MessageBox.Show(owner, DiskCleaner.Prompt(plan, groups), title, MessageBoxButton.YesNo,
                plan.Permanent || plan.CloudFiles > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (plan.Permanent && MessageBox.Show(owner, L.F("Wirklich {0} endgültig löschen? Das lässt sich nicht rückgängig machen.", DiskAnalyzer.FormatSize(plan.Bytes)),
                title, MessageBoxButton.YesNo, MessageBoxImage.Stop, MessageBoxResult.No) != MessageBoxResult.Yes) return;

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
                MessageBox.Show(owner, DiskCleaner.ErrorText(result), "Net-Stuff", MessageBoxButton.OK, MessageBoxImage.Warning);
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
        _suggestions = DiskCleanup.Suggestions(_report);
        ShowSuggestions();
        if (_versions != null) { _versions = DiskCleanup.WithoutRemoved(_versions); ShowVersions(); }
        var cur = _current;
        while (cur != null && cur.IsRemoved) cur = cur.Parent;
        ShowFolder(cur ?? _root);
    }

    /* ------------------------------------------------------------ Export */

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyText(_text);

    private void Csv_Click(object sender, RoutedEventArgs e)
    {
        if (_root == null) return;
        var name = string.Concat((_root.Name == "" ? _root.FullPath : _root.Name).Split(Path.GetInvalidFileNameChars())).Trim();
        var dlg = new SaveFileDialog { FileName = $"Speicher {(name == "" ? "Laufwerk" : name)} {DateTime.Now:yyyy-MM-dd}.csv", Filter = "CSV (*.csv)|*.csv" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, DiskAnalyzer.FoldersCsv(_root), new UTF8Encoding(true));
            StatusText.Text = L.F("Gespeichert: {0}", dlg.FileName);
        }
        catch (Exception ex) { StatusText.Text = L.T("Fehler: ") + NetUtil.ErrorText(ex); }
    }

    public override void OnClosing()
    {
        _cts?.Cancel();
        _timer.Stop();
    }
}

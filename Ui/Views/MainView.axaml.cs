using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetStuff.Ui.Infrastructure;

namespace NetStuff.Ui.Views;

/// <summary>Hauptansicht: Navigation links, Werkzeugleiste und Werkzeug rechts (Fenster-Inhalt am Desktop, ganze App auf iPad).</summary>
public partial class MainView : UserControl
{
    private readonly Dictionary<string, ToolView> _views = new();
    private bool _building;
    private string _current;
    private IDisposable _infoTimer;
    private bool _noticeShown;

    public MainView()
    {
        Accessibility.Register();
        InitializeComponent();
        InitCommands();
        BuildNav("");
        SearchBox.TextChanged += (_, _) => BuildNav(SearchBox.Text ?? "");
        Nav.SelectionChanged += (_, _) =>
        {
            if (_building || Nav.SelectedItem is not ListBoxItem { Tag: ToolInfo t }) return;
            Open(t.Key);
            if (_compact) Split.IsPaneOpen = false;   // iPhone: nach der Auswahl Navigation schließen
        };
        SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width, e.NewSize.Height);
        PageScroll.SizeChanged += (_, _) => UpdatePageHeight();
        ErrorGuard.Reported += ex => Dispatcher.UIThread.Post(() =>
            ShowInfo(L.T("Fehler: ") + Services.NetUtil.ErrorText(ex)));

        LoadProjects();
        ProjectStore.ActiveChanged += (_, _) => Dispatcher.UIThread.Post(LoadProjects);
        ProjectStore.Projects.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(LoadProjects);
        ProjectBox.SelectionChanged += (_, _) =>
        {
            if (!_building && ProjectBox.SelectedItem is Project p && p != ProjectStore.Active) ProjectStore.Active = p;
        };

        // Cloud-Speicher: Freigabe (Mac/iOS) öffnen, Änderungen anderer Geräte übernehmen, beim ersten Start fragen
        AttachedToVisualTree += async (_, _) =>
        {
            try { await CloudAccess.StartAsync(this); }
            catch (Exception ex) { ShowInfo(L.T("Fehler: ") + Services.NetUtil.ErrorText(ex)); }
        };

        // Jeder Klick auf einen Start-Button landet im Verlauf (wie in der WPF-App)
        AddHandler(Button.ClickEvent, OnAnyButtonClick, RoutingStrategies.Bubble, handledEventsToo: true);

        Open(Tools.Find(UiOptions.Page ?? "")?.Key ?? "dashboard", UiOptions.Param, UiOptions.Run && UiOptions.Command == null);
        // nach einem Update einmal „Neues“ zeigen (nicht in Testläufen)
        if (UiOptions.Page == null && UiOptions.Snapshot == null && UiOptions.DataDir == null && Services.Changelog.ShouldShowAfterUpdate()) Open("news");
        if (UiOptions.Command is { } command) AttachedToVisualTree += (_, _) =>
        {
            OpenCommands(command);
            if (UiOptions.Listen) ToggleListening();
            if (UiOptions.Run && UiOptions.Page == null) DispatcherTimer.RunOnce(RunSelectedCommand, TimeSpan.FromSeconds(1));
        };
        if (UiOptions.Tab is int tab)
            Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (CurrentView?.GetVisualDescendants().OfType<TabControl>().FirstOrDefault() is { } tc) tc.SelectedIndex = tab;
            }, TimeSpan.FromSeconds(Math.Max(1, UiOptions.SnapDelay - 3)));
        if (UiOptions.Card is int card)
            Avalonia.Threading.DispatcherTimer.RunOnce(() =>
                CurrentView?.GetVisualDescendants().OfType<Controls.CardList>().FirstOrDefault(c => c.IsEffectivelyVisible)?.Tap(card),
                TimeSpan.FromSeconds(Math.Max(1, UiOptions.SnapDelay - 2)));
    }

    private ToolView CurrentView => Host.Content as ToolView;
    private ToolInfo CurrentInfo => Tools.Find(_current ?? "");

    private void BuildNav(string filter)
    {
        _building = true;
        Nav.Items.Clear();
        filter = filter.Trim();
        foreach (var g in Tools.Visible.GroupBy(t => t.Group))
        {
            var items = g.Where(t => filter == "" || L.T(t.Title).Contains(filter, StringComparison.OrdinalIgnoreCase) || t.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            if (items.Count == 0) continue;
            Nav.Items.Add(new ListBoxItem { Content = new TextBlock { Text = L.T(g.Key).ToUpperInvariant(), Classes = { "NavGroup" } }, IsEnabled = false, Padding = new(0), MinHeight = 0 });
            foreach (var t in items)
            {
                var text = new TextBlock { Text = L.T(t.Title), VerticalAlignment = VerticalAlignment.Center };
                if (t.Create == null) text.Opacity = 0.5;
                Nav.Items.Add(new ListBoxItem { Content = text, Tag = t, Padding = new(14, 7), MinHeight = _compact ? 44 : 0 });
            }
        }
        Nav.SelectedItem = Nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is ToolInfo t && t.Key == _current);
        _building = false;
    }

    public void Open(string key, string parameter = null, bool run = false)
    {
        var info = Tools.Find(key);
        if (info == null) return;
        _current = key;
        if (!_views.TryGetValue(key, out var view))
        {
            view = info.Create?.Invoke() ?? new PlaceholderView(info);
            _views[key] = view;
        }
        Host.Content = view;
        Responsive.Apply(view, _compact, Bounds.Width);
        UpdatePageHeight();
        if (parameter != null) view.OnNavigatedTo(parameter);
        if (run)
        {
            view.RunNow();
            if (view.IsTool && info.Create != null) HistoryStore.Add(info.Key, info.Title, view.PrimaryTarget);
        }
        else view.OnShown();
        ReportButton.IsEnabled = FavButton.IsEnabled = view.IsTool && info.Create != null;
        if (!_noticeShown && JsonStore.Notice != "")
        {
            _noticeShown = true;
            ShowInfo("⚠ Eine Datei war beschädigt oder nicht lesbar – Details unter Einstellungen.");
        }
        _building = true;
        Nav.SelectedItem = Nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is ToolInfo t && t.Key == key);
        _building = false;
        UpdateVpnIndicator();
    }

    /* ------------------------------------------------------------------ Layout (breit / kompakt) */

    private bool _compact;
    private bool? _layoutApplied;

    /// <summary>
    /// Unter 760 px Breite (iPhone, iPad im geteilten Bildschirm) oder unter 500 px Höhe (iPhone quer):
    /// Navigation einklappbar, kürzere Werkzeugleiste.
    /// </summary>
    private void ApplyLayout(double width, double height = 0)
    {
        bool compact = width > 0 && (width < 760 || (height > 0 && height < 500));
        if (_layoutApplied == compact)
        {
            // Drehen innerhalb der schmalen Ansicht: Feldbreiten an die neue Breite anpassen
            if (compact) Responsive.Apply(CurrentView, true, width);
            return;
        }
        _layoutApplied = compact;
        _compact = compact;

        BuildNav(SearchBox.Text ?? "");
        Split.DisplayMode = compact ? SplitViewDisplayMode.Overlay : SplitViewDisplayMode.Inline;
        Split.IsPaneOpen = !compact;
        Split.OpenPaneLength = compact ? Math.Min(280, width * 0.8) : 230;
        MenuButton.IsVisible = compact;
        ProjectLabel.IsVisible = !compact;
        ProjectBox.Width = compact ? Math.Clamp(width - 290, 80, 200) : 230;   // 290 = alle übrigen Knöpfe der Leiste
        ReportButton.Content = compact ? L.T("+ Bericht") : L.T("+ Zum Bericht");
        FavButton.Content = compact ? "★" : L.T("★ Favorit");
        VpnLabel.IsVisible = !compact;   // iPhone: nur der Statuspunkt
        VpnButton.MinWidth = compact ? 36 : 0;
        // Für beide ist am iPhone kein Platz; Hell/Dunkel gibt es auch in den Einstellungen
        ThemeButton.IsVisible = !compact;
        ReportButton.MinWidth = FavButton.MinWidth = compact ? 0 : 90;
        Toolbar.Padding = compact ? new Thickness(10, 6, 10, 6) : new Thickness(28, 8, 20, 8);
        Host.Margin = compact ? new Thickness(12, 12, 12, 12) : new Thickness(28, 18, 28, 18);
        if (compact) Classes.Add("compact"); else Classes.Remove("compact");
        PageScroll.VerticalScrollBarVisibility = PageScrolls ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Responsive.Apply(CurrentView, compact, width);
        UpdatePageHeight();
    }

    /// <summary>
    /// Schmal und auf iOS: Die Seite scrollt als Ganzes. Ansichten mit Tabelle oder Protokollfeld bekommen eine feste Höhe
    /// (mindestens 900 px), damit die Tabelle eigenen Platz und eigenes Scrollen behält; alle anderen sind so hoch
    /// wie ihr Inhalt. Breit: wie bisher genau Fensterhöhe.
    /// </summary>
    /// <summary>Seite als Ganzes scrollen: auf iPhone/iPad immer (auch quer), sonst nur in der schmalen Ansicht.</summary>
    private bool PageScrolls => _compact || OperatingSystem.IsIOS();

    private void UpdatePageHeight()
    {
        if (CurrentView is not { } v) return;
        if (!PageScrolls) { v.Height = double.NaN; return; }
        var viewport = PageScroll.Bounds.Height - Host.Margin.Top - Host.Margin.Bottom;
        v.Height = Responsive.NeedsFixedHeight(v) && viewport > 0 ? Math.Max(viewport, 900) : double.NaN;
    }

    private void Menu_Click(object sender, RoutedEventArgs e) => Split.IsPaneOpen = !Split.IsPaneOpen;

    /* ------------------------------------------------------------------ Detailansicht */

    /// <summary>
    /// Zeigt Details zu einem Eintrag (Name/Wert, markierbar) mit Aktionsknöpfen. Schmal: Blatt am unteren Rand über die volle Breite,
    /// breit: Dialog in der Mitte. Schließen über ✕, Antippen außerhalb oder Esc.
    /// </summary>
    public void ShowSheet(string title, IEnumerable<(string Name, string Value)> rows, IEnumerable<(string Label, Action Run)> actions) =>
        ShowSheet(title, rows.Select(r => (r.Name, (object)r.Value)), actions);

    /// <summary>Wie oben; ein Wert darf auch ein Steuerelement sein (z. B. Statuspunkt oder Balken aus einer Tabellenzelle).</summary>
    public void ShowSheet(string title, IEnumerable<(string Name, object Value)> rows, IEnumerable<(string Label, Action Run)> actions)
    {
        CloseSheet();   // eine noch offene Rückfrage gilt als abgebrochen
        SheetTitle.Text = title;
        SheetRows.Children.Clear();
        foreach (var (name, value) in rows.Where(r => r.Value is Control || !string.IsNullOrWhiteSpace(r.Value as string)))
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(_compact ? "*" : "150,*"), Margin = new Thickness(0, 4) };
            g.Children.Add(new TextBlock { Text = name, Classes = { "Status" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            var v = value as Control ?? new SelectableTextBlock { Text = (string)value, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            if (_compact) { g.RowDefinitions = new RowDefinitions("Auto,Auto"); Grid.SetRow(v, 1); }
            else Grid.SetColumn(v, 1);
            g.Children.Add(v);
            SheetRows.Children.Add(g);
        }
        SheetActions.Children.Clear();
        foreach (var (label, run) in actions)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 0, 8, 8) };
            b.Click += (_, _) => { CloseSheet(); run(); };
            SheetActions.Children.Add(b);
        }
        OpenSheet();
    }

    private void OpenSheet()
    {
        SheetCard.VerticalAlignment = _compact ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        SheetCard.MaxWidth = _compact ? double.PositiveInfinity : 560;
        SheetCard.MaxHeight = Math.Max(300, Bounds.Height * (_compact ? 0.85 : 0.8));
        SheetCard.CornerRadius = _compact ? new CornerRadius(14, 14, 0, 0) : new CornerRadius(12);
        SheetCard.Margin = _compact ? new Thickness(0) : new Thickness(24);
        SheetLayer.IsVisible = true;
    }

    private TaskCompletionSource<bool> _confirm;

    /// <summary>
    /// Rückfrage als Blatt (iPhone/iPad, siehe <see cref="ToolView.ConfirmAsync(Visual, string, string, string, bool, string)"/>).
    /// Schließt nur über die Knöpfe, damit ein versehentliches Antippen daneben keine Entscheidung ist.
    /// </summary>
    public Task<bool> ConfirmAsync(string title, string message, string yesText, bool danger, string cancelText)
    {
        CloseSheet();
        var tcs = _confirm = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        SheetTitle.Text = title;
        SheetRows.Children.Clear();
        SheetRows.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        SheetActions.Children.Clear();
        AddButton(yesText, true);
        if (cancelText != null) AddButton(L.T(cancelText), false);
        SheetCloseButton.IsVisible = false;
        OpenSheet();
        return tcs.Task;

        void AddButton(string text, bool result)
        {
            var b = new Button { Content = text, MinHeight = 44, MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 8) };
            if (result && danger) { b.Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(0xC4, 0x2B, 0x1C)); b.Foreground = Avalonia.Media.Brushes.White; }
            else if (result) b.Classes.Add("accent");
            b.Click += (_, _) => { tcs.TrySetResult(result); CloseSheet(); };
            SheetActions.Children.Add(b);
        }
    }

    public void CloseSheet()
    {
        SheetLayer.IsVisible = false;
        SheetCloseButton.IsVisible = true;
        _confirm?.TrySetResult(false);
        _confirm = null;
    }

    private void SheetClose_Click(object sender, RoutedEventArgs e) => CloseSheet();
    private void SheetBackdrop_Pressed(object sender, Avalonia.Input.PointerPressedEventArgs e) { if (_confirm == null) CloseSheet(); }
    private void SheetCard_Pressed(object sender, Avalonia.Input.PointerPressedEventArgs e) => e.Handled = true; // Klick in die Karte schließt nicht

    protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Escape && SheetLayer.IsVisible) { CloseSheet(); e.Handled = true; return; }
        base.OnKeyDown(e);
    }

    /* ------------------------------------------------------------------ Werkzeugleiste */

    /// <summary>Projektauswahl neu laden (z. B. nach dem Umbenennen eines Kunden).</summary>
    public void RefreshProjects() => LoadProjects();

    private void LoadProjects()
    {
        _building = true;
        ProjectBox.ItemsSource = ProjectStore.Projects.ToList();
        ProjectBox.SelectedItem = ProjectStore.Active;
        _building = false;
    }

    private void OnAnyButtonClick(object sender, RoutedEventArgs e)
    {
        if (e.Source is not Button b || !ToolView.RunButtonNames.Contains(b.Name)) return;
        var view = b.FindAncestorOfType<ToolView>();
        var info = CurrentInfo;
        if (view == null || view != CurrentView || info == null || !view.IsTool) return;
        HistoryStore.Add(info.Key, info.Title, view.PrimaryTarget);
    }

    public void ShowInfo(string text)
    {
        ToolbarInfo.Text = L.T(text);
        _infoTimer?.Dispose();
        _infoTimer = DispatcherTimer.RunOnce(() => ToolbarInfo.Text = "", TimeSpan.FromSeconds(5));
    }

    private void AddToReport_Click(object sender, RoutedEventArgs e) => AddToReport();

    /// <summary>Ergebnis des aktuellen Werkzeugs ins aktive Projekt übernehmen (legt bei Bedarf ein Projekt an).</summary>
    public void AddToReport()
    {
        var view = CurrentView;
        var info = CurrentInfo;
        if (view == null || info == null || !view.IsTool) { ShowInfo("Diese Seite kann nicht in einen Bericht übernommen werden."); return; }

        var entry = ReportCapture.Capture(view, info.Key, L.T(info.Title));
        if (entry.Blocks.Count == 0) { ShowInfo("Keine Ergebnisse zum Übernehmen – bitte zuerst das Werkzeug ausführen."); return; }

        var project = ProjectStore.Active;
        if (project == null)
        {
            project = ProjectStore.Create(L.T("Neues Projekt") + " " + DateTime.Now.ToString("dd.MM.yyyy"));
            ProjectStore.Active = project;
        }
        project.Entries.Add(entry);
        ProjectStore.Save(project);
        ShowInfo(L.F("✓ In „{0}“ übernommen ({1} Einträge)", project.Display, project.Entries.Count));
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        var view = CurrentView;
        var info = CurrentInfo;
        if (view == null || info == null || !view.IsTool) return;
        var target = view.PrimaryTarget;
        HistoryStore.AddFavorite(new Favorite
        {
            Tool = info.Key,
            ToolTitle = info.Title,
            Target = target,
            Name = string.IsNullOrEmpty(target) ? L.T(info.Title) : $"{L.T(info.Title)}: {target}",
        });
        ShowInfo("★ Als Favorit gespeichert");
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        var app = Application.Current;
        if (app == null) return;
        bool dark = app.ActualThemeVariant == ThemeVariant.Dark;
        app.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    private void Vpn_Click(object sender, RoutedEventArgs e) => Open("privacy");

    /// <summary>Symbol oben rechts: grün bei aktivem VPN-Tunnel, grau sonst – nur lokal, ohne Netzabfrage.</summary>
    public void UpdateVpnIndicator()
    {
        var tunnels = Services.PrivacyStatus.ActiveTunnels();
        bool active = tunnels.Count > 0;
        VpnDot.Fill = new Avalonia.Media.SolidColorBrush(active ? Palette.Ok : Avalonia.Media.Color.FromRgb(0x8A, 0x90, 0x99));
        VpnLabel.Text = L.T(active ? "VPN aktiv" : "Kein VPN");
        ToolTip.SetTip(VpnButton, active
            ? L.F("VPN aktiv: {0}. Klicken für die Datenschutz-Prüfung.", string.Join(", ", tunnels.Select(t => t.Kind).Distinct()))
            : L.T("Kein VPN-Tunnel aktiv. Klicken für die Datenschutz-Prüfung."));
    }
}

/// <summary>Werkzeug, das in der Avalonia-Version noch nicht umgesetzt ist.</summary>
public class PlaceholderView : ToolView
{
    public PlaceholderView(ToolInfo info)
    {
        Content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = L.T(info.Title), Classes = { "PageTitle" } },
                new TextBlock { Text = L.T("Dieses Werkzeug folgt in einer der nächsten Ausbaustufen der Mac-Version."), Classes = { "PageSubtitle" } },
            },
        };
    }

    public override bool IsTool => false;
}

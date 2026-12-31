using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NetStuff.Controls;
using NetStuff.Infrastructure;
using NetStuff.Services;
using NetStuff.Services.Ssh;

namespace NetStuff.Pages;

/// <summary>SSH-Client: Hosts in Gruppen (Cloud), Tresor für Geheimnisse, Sitzungen in Reitern.</summary>
public partial class SshPage : ToolPage
{
    private sealed class SessionTab
    {
        public SshHost Host;
        public SshSession Session;
        public TerminalControl View;
        public TabItem Tab;
        public TextBlock Header;
        public bool Ended = true;
    }

    private readonly List<SessionTab> _sessions = new();
    private SshHost _editing;
    private string _lastTarget = "";

    public SshPage()
    {
        InitializeComponent();
        AuthEdit.SelectedIndex = 0;
        SshVault.TryUnlockFromDevice();
        BuildTree();
        ShowVault();
        SshStore.Changed += StoreChanged;
        SshVault.StateChanged += VaultChanged;
        Unloaded += (_, _) => { SshStore.Changed -= StoreChanged; SshVault.StateChanged -= VaultChanged; };
    }

    private void StoreChanged(object sender, EventArgs e) => Dispatcher.BeginInvoke(BuildTree);
    private void VaultChanged(object sender, EventArgs e) => Dispatcher.BeginInvoke(ShowVault);

    public override string PrimaryTarget => _lastTarget;
    public override void SetPrimaryTarget(string value) => QuickBox.Text = value ?? "";
    public override void Run() => QuickConnect();

    public override void OnClosing()
    {
        foreach (var s in _sessions) s.Session?.Dispose();
        base.OnClosing();
    }

    /* ------------------------------------------------------------------ Hostliste */

    private void BuildTree()
    {
        var selectedId = (HostTree.SelectedItem as TreeViewItem)?.Tag is SshHost sel ? sel.Id : null;
        var filter = (FilterBox.Text ?? "").Trim();
        HostTree.Items.Clear();
        var groups = new Dictionary<string, TreeViewItem>(StringComparer.CurrentCultureIgnoreCase);

        ItemsControl GroupNode(string path)
        {
            path = (path ?? "").Trim('/', ' ');
            if (path == "") return HostTree;
            if (groups.TryGetValue(path, out var node)) return node;
            int i = path.LastIndexOf('/');
            var parent = GroupNode(i > 0 ? path[..i] : "");
            node = new TreeViewItem { Header = Header("", i > 0 ? path[(i + 1)..] : path, null, true), IsExpanded = true, Tag = path };
            // Gruppen vor Hosts einsortieren
            int pos = 0;
            while (pos < parent.Items.Count && parent.Items[pos] is TreeViewItem { Tag: string }) pos++;
            parent.Items.Insert(pos, node);
            groups[path] = node;
            return node;
        }

        foreach (var h in SshStore.Hosts)
        {
            if (filter != "" && !$"{h.Display} {h.Address} {h.Group} {h.Notes}".Contains(filter, StringComparison.CurrentCultureIgnoreCase)) continue;
            var item = new TreeViewItem { Header = Header("", h.Display, h.Display != h.Address ? h.Address : null, false), Tag = h, ToolTip = Tip(h) };
            GroupNode(h.Group).Items.Add(item);
            if (h.Id == selectedId) item.IsSelected = true;
        }
        if (SshStore.Hosts.Count == 0)
            HostTree.Items.Add(new TreeViewItem { Header = new TextBlock { Text = L.T("Noch keine Hosts – „Neuer Host“ legt einen an."), TextWrapping = TextWrapping.Wrap, Width = 230 }, IsEnabled = false });
    }

    private static string Tip(SshHost h) =>
        $"{h.Address}\n{h.AuthText}" + (h.LastUsed is { } d ? "\n" + L.F("Zuletzt verbunden: {0:g}", d.ToLocalTime()) : "") + (string.IsNullOrWhiteSpace(h.Notes) ? "" : "\n\n" + h.Notes);

    private UIElement Header(string glyph, string text, string sub, bool group)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), Margin = new Thickness(0, 2, 8, 0) };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        sp.Children.Add(icon);
        sp.Children.Add(new TextBlock { Text = text, FontWeight = group ? FontWeights.SemiBold : FontWeights.Normal });
        if (sub != null)
        {
            var s = new TextBlock { Text = "  " + sub, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            s.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            sp.Children.Add(s);
        }
        return sp;
    }

    private SshHost SelectedHost => (HostTree.SelectedItem as TreeViewItem)?.Tag as SshHost;

    private void Filter_Changed(object sender, TextChangedEventArgs e) => BuildTree();

    private void HostTree_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedHost is { } h) { _ = ConnectAsync(h); e.Handled = true; }
    }

    private void HostTree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SelectedHost is { } h) { _ = ConnectAsync(h); e.Handled = true; }
        else if (e.Key == Key.Delete && SelectedHost != null) { Delete_Click(sender, null); e.Handled = true; }
        else if (e.Key == Key.F2 && SelectedHost != null) { Edit_Click(sender, null); e.Handled = true; }
    }

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedHost is { } h) _ = ConnectAsync(h);
        else if (!string.IsNullOrWhiteSpace(QuickBox.Text)) QuickConnect();
    }

    private void Quick_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        QuickConnect();
    }

    /// <summary>„benutzer@host:port“ ohne Speichern verbinden.</summary>
    private void QuickConnect()
    {
        var text = (QuickBox.Text ?? "").Trim();
        if (text.StartsWith("ssh ", StringComparison.OrdinalIgnoreCase)) text = text[4..].Trim();
        if (text == "") return;
        if (SshStore.Find(text) is { } saved) { _ = ConnectAsync(saved); return; }   // mit gespeicherter Anmeldung
        var h = new SshHost();
        int at = text.LastIndexOf('@');
        if (at > 0) { h.User = text[..at]; text = text[(at + 1)..]; }
        // host:port (IPv6 in [ ])
        if (text.StartsWith('[') && text.IndexOf(']') is int rb and > 0)
        {
            h.Host = text[1..rb];
            if (rb + 2 < text.Length && text[rb + 1] == ':' && int.TryParse(text[(rb + 2)..], out var p6)) h.Port = p6;
        }
        else if (text.Count(c => c == ':') == 1 && int.TryParse(text[(text.IndexOf(':') + 1)..], out var p)) { h.Host = text[..text.IndexOf(':')]; h.Port = p; }
        else h.Host = text;
        h.Name = h.Address;
        _ = ConnectAsync(h, temporary: true);
    }

    /* ------------------------------------------------------------------ Editor */

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var group = (HostTree.SelectedItem as TreeViewItem)?.Tag switch
        {
            string g => g,
            SshHost h => h.Group,
            _ => "",
        };
        ShowEditor(new SshHost { Group = group }, true);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedHost is { } h) ShowEditor(h.Clone(), false);
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedHost is not { } h) return;
        var copy = h.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = h.Display + " " + L.T("(Kopie)");
        copy.LastUsed = null;
        ShowEditor(copy, true);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedHost is not { } h) return;
        if (MessageBox.Show(L.F("Host „{0}“ löschen? Gespeichertes Passwort bzw. Schlüssel werden mitgelöscht – auf allen Geräten.", h.Display),
                L.T("Host löschen"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        SshStore.Remove(h);
    }

    private void ShowEditor(SshHost h, bool isNew)
    {
        _editing = h;
        EditorTitle.Text = isNew ? L.T("Neuer Host") : L.F("Host bearbeiten: {0}", h.Display);
        NameEdit.Text = h.Name;
        GroupEdit.ItemsSource = SshStore.Groups();
        GroupEdit.Text = h.Group;
        HostEdit.Text = h.Host;
        PortEdit.Value = h.Port is > 0 ? h.Port : 22;
        UserEdit.Text = h.User;
        AuthEdit.SelectedIndex = h.Auth == SshAuth.Key ? 1 : 0;
        PasswordEdit.Password = "";
        PassphraseEdit.Password = "";
        KeyEdit.Text = "";
        PasswordHint.Text = !string.IsNullOrEmpty(h.Password)
            ? L.T("Ein Passwort ist gespeichert (verschlüsselt). Leer lassen = unverändert.")
            : L.T("Leer lassen = beim Verbinden fragen. Gespeichert wird verschlüsselt im Tresor.");
        KeyHint.Text = !string.IsNullOrEmpty(h.PrivateKey)
            ? L.T("Ein Schlüssel ist gespeichert (verschlüsselt). Leer lassen = unverändert.")
            : L.T("Der Schlüssel wird verschlüsselt im Tresor gespeichert.");
        StartEdit.Text = h.StartCommand;
        NotesEdit.Text = h.Notes;
        EditorStatus.Text = "";
        EditorPanel.Visibility = Visibility.Visible;
        SessionTabs.Visibility = EmptyPanel.Visibility = Visibility.Collapsed;
        HostEdit.Focus();
    }

    private void HideEditor()
    {
        _editing = null;
        EditorPanel.Visibility = Visibility.Collapsed;
        UpdatePanels();
    }

    private void Auth_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (PasswordPanel == null) return;
        bool key = AuthEdit.SelectedIndex == 1;
        PasswordPanel.Visibility = key ? Visibility.Collapsed : Visibility.Visible;
        KeyPanel.Visibility = key ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadKey_Click(object sender, RoutedEventArgs e)
    {
        var ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var dlg = new OpenFileDialog { Title = L.T("Privaten Schlüssel wählen"), InitialDirectory = Directory.Exists(ssh) ? ssh : null, Filter = L.T("Alle Dateien") + "|*.*" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var text = File.ReadAllText(dlg.FileName);
            if (!text.Contains("PRIVATE KEY") && !text.Contains("PuTTY-User-Key-File"))
            {
                EditorStatus.Text = L.T("Das sieht nicht nach einem privaten Schlüssel aus (öffentliche Schlüssel enden auf .pub).");
                return;
            }
            KeyEdit.Text = text;
        }
        catch (Exception ex) { EditorStatus.Text = NetUtil.ErrorText(ex); }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => HideEditor();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (SaveEditor() is { } h) { HideEditor(); SelectHost(h); }
    }

    private void SaveConnect_Click(object sender, RoutedEventArgs e)
    {
        if (SaveEditor() is not { } h) return;
        HideEditor();
        SelectHost(h);
        _ = ConnectAsync(h);
    }

    private SshHost SaveEditor()
    {
        var h = _editing;
        if (h == null) return null;
        if (string.IsNullOrWhiteSpace(HostEdit.Text)) { EditorStatus.Text = L.T("Bitte Host oder IP-Adresse angeben."); return null; }
        bool key = AuthEdit.SelectedIndex == 1;
        // Neue Geheimnisse brauchen den entsperrten Tresor
        bool newSecret = !key && PasswordEdit.Password != "" || key && (KeyEdit.Text.Trim() != "" || PassphraseEdit.Password != "");
        if (newSecret && !EnsureVault(forSaving: true)) { EditorStatus.Text = L.T("Ohne Tresor werden keine Passwörter gespeichert."); return null; }
        try
        {
            h.Name = NameEdit.Text.Trim();
            h.Group = (GroupEdit.Text ?? "").Trim().Trim('/');
            h.Host = HostEdit.Text.Trim();
            h.Port = (int)(PortEdit.Value ?? 22);
            h.User = UserEdit.Text.Trim();
            h.Auth = key ? SshAuth.Key : SshAuth.Password;
            if (!key && PasswordEdit.Password != "") h.Password = SshVault.Protect(PasswordEdit.Password);
            if (key && KeyEdit.Text.Trim() != "") h.PrivateKey = SshVault.Protect(KeyEdit.Text.Trim());
            if (key && PassphraseEdit.Password != "") h.KeyPassphrase = SshVault.Protect(PassphraseEdit.Password);
            if (key && string.IsNullOrEmpty(h.PrivateKey)) { EditorStatus.Text = L.T("Bitte den privaten Schlüssel einfügen oder laden."); return null; }
            h.StartCommand = StartEdit.Text.Trim();
            h.Notes = NotesEdit.Text.Trim();
            SshStore.AddOrUpdate(h);
            return h;
        }
        catch (Exception ex) { EditorStatus.Text = L.T("Fehler: ") + NetUtil.ErrorText(ex); return null; }
        finally
        {
            PasswordEdit.Password = "";
            PassphraseEdit.Password = "";
        }
    }

    private void SelectHost(SshHost h)
    {
        foreach (var item in AllItems(HostTree.Items))
            if (item.Tag is SshHost x && x.Id == h.Id) { item.IsSelected = true; item.BringIntoView(); return; }
    }

    private static IEnumerable<TreeViewItem> AllItems(ItemCollection items)
    {
        foreach (var o in items)
            if (o is TreeViewItem t)
            {
                yield return t;
                foreach (var c in AllItems(t.Items)) yield return c;
            }
    }

    /* ------------------------------------------------------------------ Tresor */

    private void ShowVault()
    {
        if (!SshVault.Exists)
        {
            VaultText.Text = L.T("Tresor: wird beim ersten gespeicherten Passwort angelegt.");
            VaultButton.Visibility = Visibility.Collapsed;
        }
        else if (SshVault.IsUnlocked)
        {
            VaultText.Text = "🔓 " + L.T("Tresor entsperrt");
            VaultButton.Content = L.T("Sperren");
            VaultButton.Visibility = Visibility.Visible;
        }
        else
        {
            VaultText.Text = "🔒 " + L.T("Tresor gesperrt");
            VaultButton.Content = L.T("Entsperren");
            VaultButton.Visibility = Visibility.Visible;
        }
    }

    private void Vault_Click(object sender, RoutedEventArgs e)
    {
        if (SshVault.IsUnlocked)
        {
            bool forget = SshVault.CanRemember && MessageBox.Show(L.T("Auch den auf diesem Gerät gemerkten Schlüssel löschen? Dann muss das Master-Passwort beim nächsten Mal wieder eingegeben werden."),
                L.T("Tresor sperren"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
            SshVault.Lock(forget);
        }
        else EnsureVault(forSaving: false);
    }

    /// <summary>Tresor anlegen bzw. entsperren (mit Dialog). false = abgebrochen.</summary>
    private bool EnsureVault(bool forSaving)
    {
        if (SshVault.IsUnlocked) return true;
        if (SshVault.TryUnlockFromDevice()) return true;
        var owner = Window.GetWindow(this);
        string remember = SshVault.CanRemember ? L.T("Auf diesem Gerät merken (geschützt durch Ihr Windows-Konto)") : null;
        if (!SshVault.Exists)
        {
            if (!forSaving) return false;
            var r = SecretDialog.Ask(owner, L.T("Master-Passwort festlegen"),
                L.T("Passwörter und Schlüssel werden mit diesem Master-Passwort verschlüsselt und so – auch in der Cloud – gespeichert. Auf Ihren anderen Geräten entsperren Sie den Tresor mit demselben Passwort.\n\nWichtig: Das Master-Passwort wird nirgends gespeichert und kann nicht wiederhergestellt werden."),
                L.T("Tresor anlegen"), confirm: true, rememberText: remember,
                validate: s => s.Length < 8 ? L.T("Das Master-Passwort muss mindestens 8 Zeichen haben.") : null);
            if (r == null) return false;
            SshVault.Create(r.Secret, r.Remember);
            return true;
        }
        var u = SecretDialog.Ask(owner, L.T("Tresor entsperren"), L.T("Master-Passwort für die gespeicherten SSH-Passwörter und Schlüssel:"),
            L.T("Entsperren"), rememberText: remember,
            validate: s => SshVault.Unlock(s, false) ? null : L.T("Falsches Master-Passwort."));
        if (u == null) return false;
        if (u.Remember) SshVault.Unlock(u.Secret, true);   // nochmals, diesmal mit „merken“
        return SshVault.IsUnlocked;
    }

    /* ------------------------------------------------------------------ Sitzungen */

    private async Task ConnectAsync(SshHost host, bool temporary = false, SessionTab tab = null)
    {
        if (host.HasSecret && !EnsureVault(forSaving: false)) return;
        HideEditor();
        tab ??= NewTab(host);
        tab.Session?.Dispose();
        var session = new SshSession(host, tab.View.Terminal?.Cols ?? 100, tab.View.Terminal?.Rows ?? 30);
        tab.Session = session;
        tab.Ended = false;
        var term = session.Terminal;
        // bisherigen Inhalt (nach einem Abbruch) behalten: neuer Emulator bekommt einen Hinweis
        tab.View.Terminal = term;
        term.Feed($"\x1b[90m{L.F("Verbinde mit {0} …", host.Address)}\x1b[0m\r\n");
        tab.Header.Text = host.Display;
        _lastTarget = host.Address;

        var owner = Window.GetWindow(this);
        session.ConfirmHostKey = p => Dispatcher.Invoke(() => ConfirmHostKey(owner, p));
        session.AskSecret = prompt => Dispatcher.Invoke(() =>
            SecretDialog.Ask(owner, host.Display, prompt, L.T("Anmelden"))?.Secret);
        session.Closed += reason => Dispatcher.BeginInvoke(() =>
        {
            if (tab.Session != session) return;
            tab.Ended = true;
            term.Feed("\r\n\x1b[0m\x1b[90m" + (string.IsNullOrEmpty(reason) ? L.T("Verbindung beendet.") : L.F("Verbindung getrennt: {0}", reason))
                      + " " + L.T("Enter = neu verbinden") + "\x1b[0m\r\n");
            tab.Header.Opacity = 0.6;
        });
        term.TitleChanged += t => Dispatcher.BeginInvoke(() => { if (!string.IsNullOrWhiteSpace(t)) tab.Tab.ToolTip = t; });

        try
        {
            await session.ConnectAsync();
            tab.Header.Opacity = 1;
            if (!temporary) SshStore.MarkUsed(host);
            HistoryStore.Add("ssh", "SSH-Client", host.Address);
            tab.View.Focus();
        }
        catch (OperationCanceledException)
        {
            tab.Ended = true;
            term.Feed($"\x1b[90m{L.T("Abgebrochen.")} {L.T("Enter = neu verbinden")}\x1b[0m\r\n");
        }
        catch (Exception ex)
        {
            tab.Ended = true;
            term.Feed($"\x1b[91m{NetUtil.ErrorText(ex)}\x1b[0m\r\n\x1b[90m{L.T("Enter = neu verbinden")}\x1b[0m\r\n");
            tab.Header.Opacity = 0.6;
        }
    }

    private bool ConfirmHostKey(Window owner, SshHostKeyPrompt p)
    {
        if (p.Status == SshStore.HostKeyStatus.Changed)
        {
            return MessageBox.Show(owner,
                L.F("ACHTUNG: Der Host-Schlüssel von {0} hat sich geändert!\n\nBisher: {1} SHA256:{2}\nJetzt:  {1} SHA256:{3}\n\nDas kann eine Neuinstallation des Servers sein – oder ein Angriff (jemand gibt sich als der Server aus). Nur fortfahren, wenn Sie den neuen Schlüssel geprüft haben.\n\nNeuen Schlüssel annehmen und verbinden?",
                    $"{p.Host}:{p.Port}", p.KeyType, p.PreviousFingerprint, p.Fingerprint),
                L.T("Host-Schlüssel geändert"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        return MessageBox.Show(owner,
            L.F("Erste Verbindung zu {0}.\n\nDer Server weist sich mit diesem Schlüssel aus:\n{1} SHA256:{2}\n\nWenn Sie den Fingerabdruck kennen, vergleichen Sie ihn. Der Schlüssel wird gespeichert (auf allen Geräten) und beim nächsten Mal geprüft.\n\nVerbinden?",
                $"{p.Host}:{p.Port}", p.KeyType, p.Fingerprint),
            L.T("Unbekannter Host"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.Yes;
    }

    private SessionTab NewTab(SshHost host)
    {
        var tab = new SessionTab { Host = host, View = new TerminalControl() };
        tab.Header = new TextBlock { Text = host.Display, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = "✕", Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(8, 0, -4, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
        close.SetResourceReference(ForegroundProperty, "TextFillColorSecondaryBrush");
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(tab.Header);
        header.Children.Add(close);
        tab.Tab = new TabItem
        {
            Header = header,
            Content = new Border { Child = tab.View, Background = new SolidColorBrush(Color.FromRgb(12, 12, 12)), CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Margin = new Thickness(0, 4, 0, 0) },
        };
        tab.View.Input += s =>
        {
            if (tab.Ended)
            {
                if (s == "\r") _ = ConnectAsync(tab.Host, tab.Host.Id == null || !SshStore.Hosts.Any(x => x.Id == tab.Host.Id), tab);
                return;
            }
            tab.Session?.Send(s);
        };
        tab.View.TerminalSizeChanged += (c, r) =>
        {
            if (tab.Session != null) tab.Session.Resize(c, r);
            else tab.View.Terminal?.Resize(c, r);
        };
        close.Click += (_, _) => CloseTab(tab);
        tab.Tab.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseTab(tab); };
        _sessions.Add(tab);
        SessionTabs.Items.Add(tab.Tab);
        SessionTabs.SelectedItem = tab.Tab;
        UpdatePanels();
        return tab;
    }

    private void CloseTab(SessionTab tab)
    {
        if (!tab.Ended && MessageBox.Show(L.F("Sitzung mit {0} beenden?", tab.Host.Display), L.T("Sitzung beenden"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes) return;
        tab.Session?.Dispose();
        _sessions.Remove(tab);
        SessionTabs.Items.Remove(tab.Tab);
        UpdatePanels();
    }

    private void UpdatePanels()
    {
        if (EditorPanel.Visibility == Visibility.Visible) return;
        bool any = _sessions.Count > 0;
        SessionTabs.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        EmptyPanel.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStuff.Services;
using NetStuff.Services.Ssh;
using NetStuff.Ui.Controls;
using NetStuff.Ui.Infrastructure;

namespace NetStuff.Ui.Views;

/// <summary>SSH-Client (macOS, iOS): Hosts in Gruppen (Cloud), Tresor für Geheimnisse, Sitzungen in Reitern.</summary>
public partial class SshView : ToolView
{
    private sealed class SessionTab
    {
        public SshHost Host;
        public SshSession Session;
        public TerminalView View;
        public TabItem Tab;
        public TextBlock Header;
        public bool Ended = true;
        public bool Temporary;
        public bool CtrlArmed;   // iOS-Tastenleiste: nächste Taste als Strg+Taste
    }

    private readonly List<SessionTab> _sessions = new();
    private SshHost _editing;
    private string _lastTarget = "";
    private static readonly bool Mac = OperatingSystem.IsMacOS() || OperatingSystem.IsIOS();

    public SshView()
    {
        InitializeComponent();
        HelpText.Text = Touch.Active ? L.T(Touch.SshHelp) : Mac
            ? L.T("Doppelklick auf einen Host öffnet eine Sitzung in einem eigenen Reiter. Mehrere Sitzungen gleichzeitig sind möglich. Kopieren: markieren + ⌘C, Einfügen: ⌘V. ⌘+/⌘− ändert die Schriftgröße, Umschalt+Bild auf/ab blättert im Verlauf. Nach einem Verbindungsabbruch verbindet Enter neu.")
            : L.T("Doppelklick auf einen Host öffnet eine Sitzung in einem eigenen Reiter. Mehrere Sitzungen gleichzeitig sind möglich. Kopieren: markieren + Strg+Umschalt+C, Einfügen: Strg+Umschalt+V oder Rechtsklick. Strg+Mausrad ändert die Schriftgröße, Umschalt+Bild auf/ab blättert im Verlauf. Nach einem Verbindungsabbruch verbindet Enter neu.");
        AuthEdit.SelectionChanged += (_, _) =>
        {
            bool key = AuthEdit.SelectedIndex == 1;
            PasswordPanel.IsVisible = !key;
            KeyPanel.IsVisible = key;
        };
        FilterBox.TextChanged += (_, _) => BuildTree();
        SshVault.TryUnlockFromDevice();
        BuildTree();
        ShowVault();
        SshStore.Changed += StoreChanged;
        SshVault.StateChanged += VaultChanged;
        DetachedFromVisualTree += (_, _) => { SshStore.Changed -= StoreChanged; SshVault.StateChanged -= VaultChanged; };
    }

    private void StoreChanged(object sender, EventArgs e) => Dispatcher.UIThread.Post(BuildTree);
    private void VaultChanged(object sender, EventArgs e) => Dispatcher.UIThread.Post(ShowVault);

    public override string PrimaryTarget => _lastTarget;
    public override void OnNavigatedTo(string parameter) { if (!string.IsNullOrEmpty(parameter)) QuickBox.Text = parameter; }
    public override void RunNow() => QuickConnect();

    /* ------------------------------------------------------------------ Hostliste */

    private void BuildTree()
    {
        var selectedId = (HostTree.SelectedItem as TreeViewItem)?.Tag is SshHost sel ? sel.Id : null;
        var filter = (FilterBox.Text ?? "").Trim();
        var roots = new List<TreeViewItem>();
        var groups = new Dictionary<string, TreeViewItem>(StringComparer.CurrentCultureIgnoreCase);
        TreeViewItem selected = null;

        TreeViewItem GroupNode(string path)
        {
            path = (path ?? "").Trim('/', ' ');
            if (path == "") return null;
            if (groups.TryGetValue(path, out var node)) return node;
            int i = path.LastIndexOf('/');
            var parent = GroupNode(i > 0 ? path[..i] : "");
            node = new TreeViewItem { Header = Header("📁", i > 0 ? path[(i + 1)..] : path, null, true), IsExpanded = true, Tag = path };
            if (parent == null)
            {
                int pos = roots.TakeWhile(r => r.Tag is string).Count();
                roots.Insert(pos, node);
            }
            else
            {
                var items = parent.Items;
                int pos = items.OfType<TreeViewItem>().TakeWhile(r => r.Tag is string).Count();
                items.Insert(pos, node);
            }
            groups[path] = node;
            return node;
        }

        foreach (var h in SshStore.Hosts)
        {
            if (filter != "" && !$"{h.Display} {h.Address} {h.Group} {h.Notes}".Contains(filter, StringComparison.CurrentCultureIgnoreCase)) continue;
            var item = new TreeViewItem { Header = Header("›_", h.Display, h.Display != h.Address ? h.Address : null, false), Tag = h };
            ToolTip.SetTip(item, Tip(h));
            var g = GroupNode(h.Group);
            if (g == null) roots.Add(item); else g.Items.Add(item);
            if (h.Id == selectedId) selected = item;
        }
        if (SshStore.Hosts.Count == 0)
            roots.Add(new TreeViewItem { Header = new TextBlock { Text = L.T("Noch keine Hosts – „Neuer Host“ legt einen an."), TextWrapping = TextWrapping.Wrap, Width = 230 }, IsEnabled = false });
        HostTree.ItemsSource = roots;
        if (selected != null) HostTree.SelectedItem = selected;
    }

    private static string Tip(SshHost h) =>
        $"{h.Address}\n{h.AuthText}" + (h.LastUsed is { } d ? "\n" + L.F("Zuletzt verbunden: {0:g}", d.ToLocalTime()) : "") + (string.IsNullOrWhiteSpace(h.Notes) ? "" : "\n\n" + h.Notes);

    private static Control Header(string icon, string text, string sub, bool group)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(new TextBlock { Text = icon, Opacity = 0.7, FontFamily = new FontFamily("Menlo, Consolas, monospace"), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, FontWeight = group ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center });
        if (sub != null) sp.Children.Add(new TextBlock { Text = sub, FontSize = 11, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private SshHost SelectedHost => (HostTree.SelectedItem as TreeViewItem)?.Tag as SshHost;

    private void HostTree_DoubleTapped(object sender, TappedEventArgs e)
    {
        if (SelectedHost is { } h) { _ = ConnectAsync(h); e.Handled = true; }
    }

    private void HostTree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SelectedHost is { } h) { _ = ConnectAsync(h); e.Handled = true; }
        else if (e.Key is Key.Delete or Key.Back && SelectedHost != null) { Delete_Click(sender, null); e.Handled = true; }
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

    private void QuickConnect()
    {
        var text = (QuickBox.Text ?? "").Trim();
        if (text.StartsWith("ssh ", StringComparison.OrdinalIgnoreCase)) text = text[4..].Trim();
        if (text == "") return;
        if (SshStore.Find(text) is { } saved) { _ = ConnectAsync(saved); return; }   // mit gespeicherter Anmeldung
        var h = new SshHost();
        int at = text.LastIndexOf('@');
        if (at > 0) { h.User = text[..at]; text = text[(at + 1)..]; }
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
        var group = (HostTree.SelectedItem as TreeViewItem)?.Tag switch { string g => g, SshHost h => h.Group, _ => "" };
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

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedHost is not { } h) return;
        if (await AskYesNoAsync(L.T("Host löschen"), L.F("Host „{0}“ löschen? Gespeichertes Passwort bzw. Schlüssel werden mitgelöscht – auf allen Geräten.", h.Display), L.T("Löschen"), true))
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
        PasswordEdit.Text = "";
        PassphraseEdit.Text = "";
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
        EditorPanel.IsVisible = true;
        SessionTabs.IsVisible = EmptyPanel.IsVisible = false;
        HostEdit.Focus();
    }

    private void HideEditor()
    {
        _editing = null;
        EditorPanel.IsVisible = false;
        UpdatePanels();
    }

    private async void LoadKey_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickOpenFileAsync(L.T("Alle Dateien"), "*");
        if (file == null) return;
        try
        {
            var text = await File.ReadAllTextAsync(file);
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

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (await SaveEditorAsync() is { } h) { HideEditor(); SelectHost(h); }
    }

    private async void SaveConnect_Click(object sender, RoutedEventArgs e)
    {
        if (await SaveEditorAsync() is not { } h) return;
        HideEditor();
        SelectHost(h);
        _ = ConnectAsync(h);
    }

    private async Task<SshHost> SaveEditorAsync()
    {
        var h = _editing;
        if (h == null) return null;
        if (string.IsNullOrWhiteSpace(HostEdit.Text)) { EditorStatus.Text = L.T("Bitte Host oder IP-Adresse angeben."); return null; }
        bool key = AuthEdit.SelectedIndex == 1;
        string password = PasswordEdit.Text ?? "", keyText = (KeyEdit.Text ?? "").Trim(), passphrase = PassphraseEdit.Text ?? "";
        bool newSecret = !key && password != "" || key && (keyText != "" || passphrase != "");
        if (newSecret && !await EnsureVaultAsync(forSaving: true)) { EditorStatus.Text = L.T("Ohne Tresor werden keine Passwörter gespeichert."); return null; }
        try
        {
            h.Name = (NameEdit.Text ?? "").Trim();
            h.Group = (GroupEdit.Text ?? "").Trim().Trim('/');
            h.Host = HostEdit.Text.Trim();
            h.Port = (int)(PortEdit.Value ?? 22);
            h.User = (UserEdit.Text ?? "").Trim();
            h.Auth = key ? SshAuth.Key : SshAuth.Password;
            if (!key && password != "") h.Password = SshVault.Protect(password);
            if (key && keyText != "") h.PrivateKey = SshVault.Protect(keyText);
            if (key && passphrase != "") h.KeyPassphrase = SshVault.Protect(passphrase);
            if (key && string.IsNullOrEmpty(h.PrivateKey)) { EditorStatus.Text = L.T("Bitte den privaten Schlüssel einfügen oder laden."); return null; }
            h.StartCommand = (StartEdit.Text ?? "").Trim();
            h.Notes = (NotesEdit.Text ?? "").Trim();
            SshStore.AddOrUpdate(h);
            return h;
        }
        catch (Exception ex) { EditorStatus.Text = L.T("Fehler: ") + NetUtil.ErrorText(ex); return null; }
        finally
        {
            PasswordEdit.Text = "";
            PassphraseEdit.Text = "";
        }
    }

    private void SelectHost(SshHost h)
    {
        IEnumerable<TreeViewItem> All(IEnumerable<object> items) =>
            items.OfType<TreeViewItem>().SelectMany(t => new[] { t }.Concat(All(t.Items.Cast<object>())));
        var item = All(HostTree.ItemsSource?.Cast<object>() ?? Array.Empty<object>()).FirstOrDefault(t => t.Tag is SshHost x && x.Id == h.Id);
        if (item != null) HostTree.SelectedItem = item;
    }

    /* ------------------------------------------------------------------ Tresor */

    private void ShowVault()
    {
        if (!SshVault.Exists)
        {
            VaultText.Text = L.T("Tresor: wird beim ersten gespeicherten Passwort angelegt.");
            VaultButton.IsVisible = false;
        }
        else
        {
            VaultText.Text = SshVault.IsUnlocked ? "🔓 " + L.T("Tresor entsperrt") : "🔒 " + L.T("Tresor gesperrt");
            VaultButton.Content = SshVault.IsUnlocked ? L.T("Sperren") : L.T("Entsperren");
            VaultButton.IsVisible = true;
        }
    }

    private async void Vault_Click(object sender, RoutedEventArgs e)
    {
        if (SshVault.IsUnlocked) SshVault.Lock(forget: true);
        else await EnsureVaultAsync(forSaving: false);
    }

    private async Task<bool> EnsureVaultAsync(bool forSaving)
    {
        if (SshVault.IsUnlocked || SshVault.TryUnlockFromDevice()) return true;
        if (!SshVault.Exists)
        {
            if (!forSaving) return false;
            var pw = await AskSecretAsync(L.T("Master-Passwort festlegen"),
                L.T("Passwörter und Schlüssel werden mit diesem Master-Passwort verschlüsselt und so – auch in der Cloud – gespeichert. Auf Ihren anderen Geräten entsperren Sie den Tresor mit demselben Passwort.\n\nWichtig: Das Master-Passwort wird nirgends gespeichert und kann nicht wiederhergestellt werden."),
                L.T("Tresor anlegen"), confirm: true, validate: s => s.Length < 8 ? L.T("Das Master-Passwort muss mindestens 8 Zeichen haben.") : null);
            if (pw == null) return false;
            SshVault.Create(pw, remember: SshVault.CanRemember);
            return true;
        }
        var u = await AskSecretAsync(L.T("Tresor entsperren"), L.T("Master-Passwort für die gespeicherten SSH-Passwörter und Schlüssel:"), L.T("Entsperren"),
            validate: s => SshVault.Unlock(s, SshVault.CanRemember) ? null : L.T("Falsches Master-Passwort."));
        return u != null && SshVault.IsUnlocked;
    }

    /* ------------------------------------------------------------------ Rückfragen (Overlay) */

    private Task<string> AskSecretAsync(string title, string message, string okText, bool confirm = false, Func<string, string> validate = null)
    {
        var tcs = new TaskCompletionSource<string>();
        OverlayPanel.Children.Clear();
        OverlayPanel.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(message)) OverlayPanel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Classes = { "Status" } });
        var pw1 = new TextBox { PasswordChar = '•' };
        OverlayPanel.Children.Add(pw1);
        TextBox pw2 = null;
        if (confirm)
        {
            OverlayPanel.Children.Add(new TextBlock { Text = L.T("Wiederholen"), Classes = { "Label" } });
            pw2 = new TextBox { PasswordChar = '•' };
            OverlayPanel.Children.Add(pw2);
        }
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x51, 0x49)), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        OverlayPanel.Children.Add(error);
        var ok = new Button { Content = okText, Classes = { "accent" }, IsDefault = true };
        var cancel = new Button { Content = L.T("Abbrechen"), IsCancel = true };
        OverlayPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } });

        ok.Click += (_, _) =>
        {
            var s = pw1.Text ?? "";
            string problem = confirm && s != (pw2.Text ?? "") ? L.T("Die beiden Eingaben stimmen nicht überein.") : validate?.Invoke(s);
            if (problem != null) { error.Text = problem; error.IsVisible = true; pw1.Focus(); return; }
            Overlay.IsVisible = false;
            tcs.TrySetResult(s);
        };
        cancel.Click += (_, _) => { Overlay.IsVisible = false; tcs.TrySetResult(null); };
        Overlay.IsVisible = true;
        Dispatcher.UIThread.Post(() => pw1.Focus(), DispatcherPriority.Input);
        return tcs.Task;
    }

    private Task<bool> AskYesNoAsync(string title, string message, string yesText, bool danger)
    {
        var tcs = new TaskCompletionSource<bool>();
        OverlayPanel.Children.Clear();
        var head = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        if (danger) head.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));
        OverlayPanel.Children.Add(head);
        OverlayPanel.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        var yes = new Button { Content = yesText };
        if (danger) { yes.Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)); yes.Foreground = Brushes.White; }
        else yes.Classes.Add("accent");
        var no = new Button { Content = L.T("Abbrechen"), IsCancel = true, IsDefault = danger };
        if (!danger) yes.IsDefault = true;
        OverlayPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { no, yes } });
        yes.Click += (_, _) => { Overlay.IsVisible = false; tcs.TrySetResult(true); };
        no.Click += (_, _) => { Overlay.IsVisible = false; tcs.TrySetResult(false); };
        Overlay.IsVisible = true;
        Dispatcher.UIThread.Post(() => (danger ? no : yes).Focus(), DispatcherPriority.Input);
        return tcs.Task;
    }

    /* ------------------------------------------------------------------ Sitzungen */

    private async Task ConnectAsync(SshHost host, bool temporary = false, SessionTab tab = null)
    {
        if (host.HasSecret && !await EnsureVaultAsync(forSaving: false)) return;
        HideEditor();
        tab ??= NewTab(host, temporary);
        tab.Session?.Dispose();
        var session = new SshSession(host, tab.View.Terminal?.Cols ?? 100, tab.View.Terminal?.Rows ?? 30);
        tab.Session = session;
        tab.Ended = false;
        var term = session.Terminal;
        tab.View.Terminal = term;
        term.Feed($"\x1b[90m{L.F("Verbinde mit {0} …", host.Address)}\x1b[0m\r\n");
        tab.Header.Text = host.Display;
        _lastTarget = host.Address;

        // Rückfragen kommen aus dem Verbindungs-Thread: im UI-Thread anzeigen und dort auf die Antwort warten
        session.ConfirmHostKey = p => Dispatcher.UIThread.InvokeAsync(() => ConfirmHostKeyAsync(p)).GetAwaiter().GetResult();
        session.AskSecret = prompt => Dispatcher.UIThread.InvokeAsync(() => AskSecretAsync(host.Display, prompt, L.T("Anmelden"))).GetAwaiter().GetResult();
        session.Closed += reason => Dispatcher.UIThread.Post(() =>
        {
            if (tab.Session != session) return;
            tab.Ended = true;
            term.Feed("\r\n\x1b[0m\x1b[90m" + (string.IsNullOrEmpty(reason) ? L.T("Verbindung beendet.") : L.F("Verbindung getrennt: {0}", reason))
                      + " " + L.T("Enter = neu verbinden") + "\x1b[0m\r\n");
            tab.Header.Opacity = 0.6;
        });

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

    private Task<bool> ConfirmHostKeyAsync(SshHostKeyPrompt p) => p.Status == SshStore.HostKeyStatus.Changed
        ? AskYesNoAsync(L.T("Host-Schlüssel geändert"),
            L.F("ACHTUNG: Der Host-Schlüssel von {0} hat sich geändert!\n\nBisher: {1} SHA256:{2}\nJetzt:  {1} SHA256:{3}\n\nDas kann eine Neuinstallation des Servers sein – oder ein Angriff (jemand gibt sich als der Server aus). Nur fortfahren, wenn Sie den neuen Schlüssel geprüft haben.\n\nNeuen Schlüssel annehmen und verbinden?",
                $"{p.Host}:{p.Port}", p.KeyType, p.PreviousFingerprint, p.Fingerprint), L.T("Annehmen und verbinden"), true)
        : AskYesNoAsync(L.T("Unbekannter Host"),
            L.F("Erste Verbindung zu {0}.\n\nDer Server weist sich mit diesem Schlüssel aus:\n{1} SHA256:{2}\n\nWenn Sie den Fingerabdruck kennen, vergleichen Sie ihn. Der Schlüssel wird gespeichert (auf allen Geräten) und beim nächsten Mal geprüft.\n\nVerbinden?",
                $"{p.Host}:{p.Port}", p.KeyType, p.Fingerprint), L.T("Verbinden"), false);

    private SessionTab NewTab(SshHost host, bool temporary)
    {
        var tab = new SessionTab { Host = host, View = new TerminalView(), Temporary = temporary };
        tab.Header = new TextBlock { Text = host.Display, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = "✕", Padding = new Thickness(6, 0), Margin = new Thickness(8, 0, -4, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 11 };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Children = { tab.Header, close } };

        var content = new DockPanel();
        if (OperatingSystem.IsIOS()) content.Children.Add(KeyBar(tab));
        content.Children.Add(new Border { Child = tab.View, Background = new SolidColorBrush(Color.FromRgb(12, 12, 12)), CornerRadius = new CornerRadius(6), Padding = new Thickness(4) });
        tab.Tab = new TabItem { Header = header, Content = content };

        tab.View.Input += s =>
        {
            if (tab.Ended)
            {
                if (s == "\r") _ = ConnectAsync(tab.Host, tab.Temporary, tab);
                return;
            }
            tab.Session?.Send(s);
        };
        tab.View.TerminalSizeChanged += (c, r) =>
        {
            if (tab.Session != null) tab.Session.Resize(c, r);
            else tab.View.Terminal?.Resize(c, r);
        };
        close.Click += (_, _) => _ = CloseTabAsync(tab);
        _sessions.Add(tab);
        var items = SessionTabs.Items;
        items.Add(tab.Tab);
        SessionTabs.SelectedItem = tab.Tab;
        UpdatePanels();
        return tab;
    }

    /// <summary>iPhone/iPad: Bildschirmtastatur über ein Eingabefeld, dazu Tasten, die dort fehlen (Esc, Tab, Strg, Pfeile).</summary>
    private Control KeyBar(SessionTab tab)
    {
        var bar = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(bar, Dock.Bottom);
        var input = new TextBox { Width = 180, PlaceholderText = L.T("Tippen …"), Margin = new Thickness(0, 0, 6, 6) };
        input.TextChanged += (_, _) =>
        {
            var t = input.Text;
            if (string.IsNullOrEmpty(t)) return;
            if (tab.CtrlArmed && Services.Terminal.TerminalKeys.Control(t[0]) is { } ctl) { tab.View.Send(ctl); t = t[1..]; tab.CtrlArmed = false; }
            tab.View.Send(t);
            input.Text = "";
        };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { tab.View.Send("\r"); e.Handled = true; }
            else if (e.Key == Key.Back && string.IsNullOrEmpty(input.Text)) { tab.View.Send("\x7f"); e.Handled = true; }
        };
        bar.Children.Add(input);
        void Add(string label, Func<string> seq)
        {
            var b = new Button { Content = label, MinWidth = 44, Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) => { tab.View.Send(seq()); input.Focus(); };
            bar.Children.Add(b);
        }
        bool app() => tab.View.Terminal?.ApplicationCursorKeys == true;
        Add("Esc", () => "\x1b");
        Add("Tab", () => "\t");
        var ctrl = new ToggleButton { Content = "Ctrl", MinWidth = 44, Margin = new Thickness(0, 0, 6, 6) };
        ctrl.IsCheckedChanged += (_, _) => tab.CtrlArmed = ctrl.IsChecked == true;
        bar.Children.Add(ctrl);
        Add("↑", () => Services.Terminal.TerminalKeys.Encode(Services.Terminal.TermKey.Up, false, false, false, app()));
        Add("↓", () => Services.Terminal.TerminalKeys.Encode(Services.Terminal.TermKey.Down, false, false, false, app()));
        Add("←", () => Services.Terminal.TerminalKeys.Encode(Services.Terminal.TermKey.Left, false, false, false, app()));
        Add("→", () => Services.Terminal.TerminalKeys.Encode(Services.Terminal.TermKey.Right, false, false, false, app()));
        Add("⏎", () => "\r");
        Add(L.T("Einfügen"), () => { _ = tab.View.PasteAsync(); return ""; });
        return bar;
    }

    private async Task CloseTabAsync(SessionTab tab)
    {
        if (!tab.Ended && !await AskYesNoAsync(L.T("Sitzung beenden"), L.F("Sitzung mit {0} beenden?", tab.Host.Display), L.T("Beenden"), false)) return;
        tab.Session?.Dispose();
        _sessions.Remove(tab);
        SessionTabs.Items.Remove(tab.Tab);
        UpdatePanels();
    }

    private void UpdatePanels()
    {
        if (EditorPanel.IsVisible) return;
        bool any = _sessions.Count > 0;
        SessionTabs.IsVisible = any;
        EmptyPanel.IsVisible = !any;
    }
}

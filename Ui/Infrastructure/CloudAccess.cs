using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace NetStuff.Ui.Infrastructure;

/// <summary>
/// Cloud-Speicher in der Avalonia-App (macOS, iOS). In der Sandbox darf die App Cloud-Laufwerke nicht selbst
/// durchsuchen: Der Nutzer wählt den Ordner einmal aus, die App merkt sich die Freigabe (Bookmark) und öffnet
/// ihn bei jedem Start wieder. Außerhalb der Sandbox (Entwickler-Build) funktioniert auch die automatische Suche.
/// </summary>
public static class CloudAccess
{
    /// <summary>Geöffneter Cloud-Ordner – hält auf Mac/iOS den Zugriff (security-scoped) offen, solange die App läuft.</summary>
    private static IStorageFolder _folder;
    private static bool _started;

    /// <summary>Ordner wählen (iCloud Drive, OneDrive …), Freigabe merken und Daten dorthin übernehmen. null = abgebrochen.</summary>
    public static async Task<string> PickAndUseAsync(TopLevel top)
    {
        var storage = top?.StorageProvider;
        if (storage == null || !storage.CanPickFolder) return null;
        var start = await TryStartFolderAsync(storage);
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = L.T("Ordner im Cloud-Laufwerk wählen (z. B. iCloud Drive oder OneDrive)"),
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        if (picked.Count == 0) return null;
        var folder = picked[0];
        var path = folder.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) throw new IOException(L.T("Dieser Ordner hat keinen lokalen Pfad und kann nicht verwendet werden."));

        string bookmark = "";
        if (folder.CanBookmark)
        {
            try { bookmark = await folder.SaveBookmarkAsync() ?? ""; } catch { }
        }
        _folder = folder;
        var target = CloudStorage.FolderFor(path);
        CloudStorage.Use(target, CloudStorage.GuessName(path));
        AppSettings.Current.CloudBookmark = bookmark;
        AppSettings.Current.SaveLocal();
        return target;
    }

    private static async Task<IStorageFolder> TryStartFolderAsync(IStorageProvider storage)
    {
        try { return await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Documents); }
        catch { return null; }
    }

    /// <summary>
    /// Beim Start: gespeicherte Freigabe öffnen, Änderungen anderer Geräte regelmäßig übernehmen
    /// und – wenn noch kein Speicherort entschieden ist – einmal nachfragen.
    /// </summary>
    public static async Task StartAsync(Control view)
    {
        if (_started) return;
        _started = true;
        var top = TopLevel.GetTopLevel(view);

        await RestoreAsync(top);

        // Änderungen anderer Geräte: beim Zurückkehren in die App und jede Minute
        if (Avalonia.Application.Current?.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime life)
            life.Activated += (_, _) => Dispatcher.UIThread.Post(() => CloudStorage.Refresh());
        if (top is Window w) w.Activated += (_, _) => CloudStorage.Refresh();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += (_, _) => CloudStorage.Refresh();
        timer.Start();

        if (AppSettings.Current.CloudFolder == null && CloudStorage.AutoDetect && !CloudStorage.IsCloud) await AskAsync(view, top);
    }

    /// <summary>Gespeicherte Freigabe (Mac/iOS) wieder öffnen und den Cloud-Ordner aktivieren.</summary>
    private static async Task RestoreAsync(TopLevel top)
    {
        var s = AppSettings.Current;
        if (string.IsNullOrEmpty(s.CloudBookmark) || CloudStorage.IsCloud || top?.StorageProvider == null) return;
        try
        {
            var folder = await top.StorageProvider.OpenFolderBookmarkAsync(s.CloudBookmark);
            var path = folder?.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) return;
            _folder = folder;
            CloudStorage.Activate(CloudStorage.FolderFor(path));
        }
        catch { /* Freigabe ungültig (Ordner gelöscht/umbenannt) – Einstellungen zeigen „nicht erreichbar“ */ }
    }

    /// <summary>Erster Start ohne erkanntes Cloud-Laufwerk (Mac-Sandbox): einmal fragen.</summary>
    private static async Task AskAsync(Control view, TopLevel top)
    {
        var s = AppSettings.Current;
        bool yes = await ToolView.ConfirmAsync(view, L.T("Daten in der Cloud speichern?"),
            L.T("Damit Projekte, Favoriten, Verlauf und Firmendaten auf allen Ihren Geräten (Mac, iPhone/iPad, Windows) verfügbar sind, speichert Net-Stuff sie in einem Ordner „Net-Stuff“ in Ihrem Cloud-Laufwerk.\n\nWählen Sie dazu im nächsten Schritt iCloud Drive, OneDrive oder ein anderes Cloud-Laufwerk – am besten dasselbe wie auf Ihren anderen Geräten. Sie können das später in den Einstellungen ändern."),
            L.T("Ordner wählen …"), false, "Nur auf diesem Gerät");
        if (!yes)
        {
            // iOS hat keine Fenster-Rückfrage – dort nicht festlegen, sondern beim nächsten Start bzw. in den Einstellungen
            if (top is Window) { s.CloudFolder = ""; s.SaveLocal(); }
            return;
        }
        try { await PickAndUseAsync(top); }
        catch (Exception ex) { await ToolView.ConfirmAsync(view, "Net-Stuff", Services.NetUtil.ErrorText(ex), "OK", false, null); }
    }
}

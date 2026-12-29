using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetStuff.Infrastructure;

/// <summary>Ein erkanntes Cloud-Laufwerk mit lokalem Ordner (OneDrive, iCloud Drive, Dropbox, Google Drive …).</summary>
public sealed record CloudProvider(string Name, string Root)
{
    /// <summary>Datenordner von Net-Stuff in diesem Laufwerk.</summary>
    public string Folder => Path.Combine(Root, CloudStorage.FolderName);

    /// <summary>Enthält das Laufwerk schon Net-Stuff-Daten (z. B. von einem anderen Gerät)?</summary>
    public bool HasData => CloudStorage.HasData(Folder);

    public override string ToString() => Name;
}

/// <summary>
/// Speicherort für alles, was geräteübergreifend gebraucht wird (Projekte, Favoriten, Verlauf, WoL-Geräte, Monitore,
/// WLAN-Messpunkte, Firmendaten, Logo). Liegt – wenn möglich – in einem Ordner „Net-Stuff“ im Cloud-Laufwerk;
/// die Übertragung zwischen den Geräten erledigt der Cloud-Client (OneDrive, iCloud, Dropbox, Google Drive).
/// Zwischenspeicher, Protokolle und Geräteeinstellungen bleiben in <see cref="Platform.DataDir"/>.
/// </summary>
public static class CloudStorage
{
    public const string FolderName = "Net-Stuff";

    /// <summary>Dateien im gemeinsamen Ordner (Listen); Projekte liegen zusätzlich im Unterordner „projects“.</summary>
    internal static readonly string[] ListFiles = { "history.json", "favorites.json", "wol.json", "monitors.json", "survey.json", "ssh-hosts.json", "ssh-known-hosts.json" };

    /// <summary>Dateien, die nur kopiert werden, wenn das Ziel sie noch nicht hat (nie zusammenführen: der Tresor gehört zu seinen Geheimnissen).</summary>
    internal static readonly string[] CopyOnlyFiles = { "ssh-vault.json" };
    internal const string SharedSettingsFile = "shared-settings.json";

    private static string _dir;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, DateTime> Seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>false = keine automatische Suche nach Cloud-Laufwerken (Testläufe mit --datadir, Selbsttest).</summary>
    public static bool AutoDetect { get; set; } = true;

    /// <summary>Testläufe (--cloud ordner): statt der echten Cloud-Laufwerke nur diesen Ordner als „Test-Cloud“ anbieten.</summary>
    public static string TestRoot { get; set; }

    /// <summary>Wird nach einem Wechsel des Speicherorts oder nach geänderten Dateien von anderen Geräten ausgelöst.</summary>
    public static event EventHandler Changed;

    /// <summary>Aktueller Ordner für gemeinsame Daten (Cloud-Ordner oder – ohne Cloud – der lokale Datenordner).</summary>
    public static string Dir
    {
        get
        {
            if (_dir != null) return _dir;
            lock (Gate)
            {
                if (_dir == null) Init();
                return _dir;
            }
        }
    }

    /// <summary>
    /// Selbsttest: Ordner umstellen, ohne Listen neu zu laden, Einstellungen zu ändern oder den echten Speicherort zu suchen.
    /// Rückgabe: bisheriger Ordner (null = noch nicht ermittelt) zum Zurückstellen.
    /// </summary>
    internal static string TestDir(string dir)
    {
        if (dir != null) Directory.CreateDirectory(dir);
        lock (Gate) { var old = _dir; _dir = dir; return old; }
    }

    /// <summary>Daten liegen gerade im Cloud-Ordner.</summary>
    public static bool IsCloud => !SamePath(Dir, Platform.DataDir);

    /// <summary>Ein Cloud-Ordner ist eingestellt, aber gerade nicht erreichbar (Laufwerk nicht verbunden, Freigabe am Mac noch nicht geladen).</summary>
    public static bool IsUnavailable => !string.IsNullOrEmpty(AppSettings.Current.CloudFolder) && !IsCloud;

    /// <summary>Wurde der Cloud-Ordner beim Start automatisch gewählt (Hinweis in den Einstellungen)?</summary>
    public static bool AutoChosen { get; private set; }

    private static void Init()
    {
        var s = AppSettings.Current;
        if (s.CloudFolder == null && AutoDetect)
        {
            try
            {
                var p = ChooseAutomatically(Detect());
                if (p != null)
                {
                    Migrate(Platform.DataDir, p.Folder);
                    s.CloudFolder = p.Folder;
                    s.CloudName = p.Name;
                    s.SaveLocal();
                    AutoChosen = true;
                }
            }
            catch { /* kein Cloud-Laufwerk nutzbar – lokal weiterarbeiten, beim nächsten Start neu versuchen */ }
        }
        _dir = !string.IsNullOrEmpty(s.CloudFolder) && TryCreate(s.CloudFolder) ? s.CloudFolder : Platform.DataDir;
    }

    /// <summary>Bevorzugt ein Laufwerk, das schon Net-Stuff-Daten enthält (anderes Gerät); sonst das erste in der Rangfolge.</summary>
    public static CloudProvider ChooseAutomatically(IReadOnlyList<CloudProvider> providers) =>
        providers.FirstOrDefault(p => p.HasData) ?? providers.FirstOrDefault();

    /// <summary>
    /// Ordner anlegen und prüfen, ob er wirklich lesbar ist. In der Mac-Sandbox meldet <see cref="Directory.Exists"/>
    /// einen vom Nutzer gewählten Ordner auch ohne geöffnete Freigabe als vorhanden – erst das Lesen scheitert.
    /// </summary>
    private static bool TryCreate(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            using var e = Directory.EnumerateFileSystemEntries(dir).GetEnumerator();
            e.MoveNext();
            return true;
        }
        catch { return false; }
    }

    internal static bool HasData(string folder)
    {
        try
        {
            return Directory.Exists(folder) && (Directory.EnumerateFiles(folder, "*.json").Any()
                || Directory.Exists(Path.Combine(folder, "projects")) && Directory.EnumerateFileSystemEntries(Path.Combine(folder, "projects")).Any());
        }
        catch { return false; }
    }

    /* ------------------------------------------------------------------ Erkennen */

    /// <summary>Cloud-Laufwerke mit lokalem Ordner auf diesem Gerät, in der Rangfolge OneDrive, iCloud Drive, Dropbox, Google Drive, andere.</summary>
    public static List<CloudProvider> Detect()
    {
        var list = new List<CloudProvider>();
        if (TestRoot != null)
        {
            Directory.CreateDirectory(TestRoot);
            return new List<CloudProvider> { new("Test-Cloud", Path.GetFullPath(TestRoot)) };
        }
        void Add(string name, string root)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
                root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
                if (list.Any(p => SamePath(p.Root, root))) return;
                list.Add(new CloudProvider(name, root));
            }
            catch { }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            // OneDrive für Arbeit/Schule zuerst (Firmen-Konto), dann privat
            var business = Environment.GetEnvironmentVariable("OneDriveCommercial");
            Add(OneDriveName(business), business);
            Add("OneDrive", Environment.GetEnvironmentVariable("OneDriveConsumer"));
            var od = Environment.GetEnvironmentVariable("OneDrive");
            Add(OneDriveName(od), od);
            Add("iCloud Drive", Path.Combine(home, "iCloudDrive"));
            foreach (var (name, path) in DropboxFolders()) Add(name, path);
            foreach (var path in GoogleDriveFolders(home)) Add("Google Drive", path);
        }
        else if (OperatingSystem.IsMacOS())
        {
            var cloudStorage = Path.Combine(home, "Library", "CloudStorage");
            var entries = SafeDirs(cloudStorage);
            foreach (var d in entries.Where(d => Path.GetFileName(d).StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(d => Path.GetFileName(d).Contains('-') ? 0 : 1))
                Add(OneDriveName(d), d);
            Add("iCloud Drive", Path.Combine(home, "Library", "Mobile Documents", "com~apple~CloudDocs"));
            foreach (var d in entries.Where(d => Path.GetFileName(d).StartsWith("Dropbox", StringComparison.OrdinalIgnoreCase)))
                Add("Dropbox", d);
            Add("Dropbox", Path.Combine(home, "Dropbox"));
            foreach (var d in entries.Where(d => Path.GetFileName(d).StartsWith("GoogleDrive", StringComparison.OrdinalIgnoreCase)))
                foreach (var sub in new[] { "My Drive", "Meine Ablage" })
                    Add("Google Drive", Path.Combine(d, sub));
            foreach (var d in entries.Where(d => !list.Any(p => p.Root.StartsWith(d, StringComparison.OrdinalIgnoreCase))))
                Add(Path.GetFileName(d).Split('-')[0], d);   // Box, pCloud, Nextcloud …
        }
        return list;
    }

    /// <summary>„OneDrive - Firma“ → „OneDrive (Firma)“.</summary>
    private static string OneDriveName(string path)
    {
        var name = string.IsNullOrEmpty(path) ? "OneDrive" : Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
        int i = name.IndexOf('-');
        return i > 0 && name.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)
            ? $"OneDrive ({name[(i + 1)..].Trim()})"
            : "OneDrive";
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>Dropbox schreibt seine Ordner nach %APPDATA%\Dropbox\info.json bzw. %LOCALAPPDATA%\Dropbox\info.json.</summary>
    private static IEnumerable<(string, string)> DropboxFolders()
    {
        var result = new List<(string, string)>();
        foreach (var baseDir in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            try
            {
                var info = Path.Combine(Environment.GetFolderPath(baseDir), "Dropbox", "info.json");
                if (!File.Exists(info)) continue;
                var root = JsonNode.Parse(File.ReadAllText(info));
                foreach (var kind in new[] { "business", "personal" })
                    if (root?[kind]?["path"]?.GetValue<string>() is { Length: > 0 } p)
                        result.Add((kind == "business" ? "Dropbox (Business)" : "Dropbox", p));
            }
            catch { }
        }
        return result;
    }

    /// <summary>Google Drive für Desktop: eigenes Laufwerk („G:\Meine Ablage“), ältere Versionen: %USERPROFILE%\Google Drive.</summary>
    private static IEnumerable<string> GoogleDriveFolders(string home)
    {
        var result = new List<string>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed) continue;   // Netzlaufwerke nicht anfassen (können hängen)
                foreach (var sub in new[] { "My Drive", "Meine Ablage" })
                {
                    var p = Path.Combine(d.RootDirectory.FullName, sub);
                    if (Directory.Exists(p)) result.Add(p);
                }
            }
        }
        catch { }
        result.Add(Path.Combine(home, "Google Drive"));
        return result;
    }

    /* ------------------------------------------------------------------ Wechseln */

    /// <summary>Vom Nutzer gewählter Ordner → Net-Stuff-Ordner darin (oder der gewählte selbst, wenn er schon so heißt).</summary>
    public static string FolderFor(string picked) =>
        string.Equals(Path.GetFileName(picked.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), FolderName, StringComparison.OrdinalIgnoreCase)
            ? picked
            : Path.Combine(picked, FolderName);

    /// <summary>Anzeigename für einen vom Nutzer gewählten Ordner („iCloud Drive“, „OneDrive (Firma)“, sonst der Ordnername).</summary>
    public static string GuessName(string path)
    {
        var known = Detect().FirstOrDefault(p => path.StartsWith(p.Root, StringComparison.OrdinalIgnoreCase));
        if (known != null) return known.Name;
        if (path.Contains("Mobile Documents", StringComparison.OrdinalIgnoreCase) || path.Contains("iCloud", StringComparison.OrdinalIgnoreCase)) return "iCloud Drive";
        foreach (var name in new[] { "OneDrive", "Dropbox", "GoogleDrive", "Google Drive", "Nextcloud", "Box" })
            if (path.Contains(name, StringComparison.OrdinalIgnoreCase)) return name == "GoogleDrive" ? "Google Drive" : name;
        return Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    /// <summary>Kurzer Text zum aktuellen Speicherort für die Einstellungen, dazu Hinweise auf beschädigte Dateien.</summary>
    public static string StatusText()
    {
        var notice = JsonStore.Notice;
        return LocationText() + (notice == "" ? "" : "\n" + notice);
    }

    private static string LocationText()
    {
        var s = AppSettings.Current;
        if (IsUnavailable)
            return L.F("⚠ {0} ist gerade nicht erreichbar – Änderungen werden vorerst nur auf diesem Gerät gespeichert ({1}).", Name(s), Dir);
        if (IsCloud)
            return L.F("Gespeichert in {0}: {1}", Name(s), Dir) + (AutoChosen ? "\n" + L.T("Beim Start automatisch gewählt – vorhandene Daten wurden übernommen.") : "");
        return L.F("Nur auf diesem Gerät: {0}", Dir);
    }

    private static string Name(AppSettings s) => string.IsNullOrEmpty(s.CloudName) ? L.T("Cloud-Ordner") : s.CloudName;

    /// <summary>
    /// Speicherort wechseln: übernimmt die vorhandenen Daten in den neuen Ordner (zusammenführen, nichts überschreiben,
    /// was dort neuer ist) und lädt alles neu. <paramref name="folder"/> leer = nur auf diesem Gerät.
    /// Die alten Dateien bleiben als Sicherung liegen.
    /// </summary>
    public static void Use(string folder, string name)
    {
        var target = string.IsNullOrEmpty(folder) ? Platform.DataDir : Path.GetFullPath(folder);
        Directory.CreateDirectory(target);
        if (!SamePath(target, Dir)) Migrate(Dir, target);
        var s = AppSettings.Current;
        s.CloudFolder = string.IsNullOrEmpty(folder) ? "" : target;
        s.CloudName = string.IsNullOrEmpty(folder) ? "" : name;
        if (string.IsNullOrEmpty(folder)) s.CloudBookmark = "";
        s.SaveLocal();
        AutoChosen = false;
        Switch(target);
    }

    /// <summary>
    /// Bereits eingestellten Cloud-Ordner aktivieren, sobald er erreichbar ist (Mac/iOS: nach dem Auflösen der
    /// gespeicherten Freigabe). Ohne Zusammenführen – der Ordner ist schon der maßgebliche Stand.
    /// </summary>
    public static void Activate(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !TryCreate(folder) || SamePath(folder, _dir)) return;
        Switch(Path.GetFullPath(folder));
    }

    private static void Switch(string dir)
    {
        lock (Gate)
        {
            _dir = dir;
            Seen.Clear();
        }
        ReloadStores();
    }

    /// <summary>Daten von <paramref name="from"/> nach <paramref name="to"/> übernehmen: Listen vereinigen, je Projekt die neuere Datei.</summary>
    internal static void Migrate(string from, string to)
    {
        Directory.CreateDirectory(to);
        if (string.IsNullOrEmpty(from) || !Directory.Exists(from) || SamePath(from, to)) return;

        foreach (var file in ListFiles)
        {
            var src = Path.Combine(from, file);
            var dst = Path.Combine(to, file);
            if (!File.Exists(src)) continue;
            EnsureDownloaded(dst);
            if (!Exists(dst)) { File.Copy(src, dst); continue; }
            try
            {
                if (!File.Exists(dst)) { JsonStore.Defer(dst, File.ReadAllText(src)); continue; }   // liegt noch in iCloud: später zusammenführen
                var merged = MergeLists(JsonNode.Parse(File.ReadAllText(dst)) as JsonArray, JsonNode.Parse(File.ReadAllText(src)) as JsonArray,
                    file == "history.json");
                WriteAllText(dst, merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        foreach (var file in CopyOnlyFiles)
        {
            var src = Path.Combine(from, file);
            var dst = Path.Combine(to, file);
            try { if (File.Exists(src) && !Exists(dst)) File.Copy(src, dst); } catch { }
        }

        var srcProjects = Path.Combine(from, "projects");
        var dstProjects = Path.Combine(to, "projects");
        if (Directory.Exists(srcProjects))
        {
            Directory.CreateDirectory(dstProjects);
            foreach (var src in Directory.GetFiles(srcProjects, "*.json"))
            {
                var dst = Path.Combine(dstProjects, Path.GetFileName(src));
                try
                {
                    if (!File.Exists(dst) || File.GetLastWriteTimeUtc(src) > File.GetLastWriteTimeUtc(dst)) File.Copy(src, dst, true);
                }
                catch { }
            }
        }

        // Firmendaten: was im Ziel schon steht (anderes Gerät), gilt; leere Felder füllt dieses Gerät auf
        var srcShared = Path.Combine(from, SharedSettingsFile);
        var dstShared = Path.Combine(to, SharedSettingsFile);
        try
        {
            var a = File.Exists(dstShared) ? JsonNode.Parse(File.ReadAllText(dstShared)) as JsonObject : null;
            var b = File.Exists(srcShared) ? JsonNode.Parse(File.ReadAllText(srcShared)) as JsonObject
                : JsonSerializer.SerializeToNode(AppSettings.Current.Shared) as JsonObject;   // ältere Versionen: Firmendaten nur in settings.json
            if (b != null)
            {
                a ??= new JsonObject();
                foreach (var (key, value) in b)
                    if (a[key] is null || a[key].ToString() == "") a[key] = value?.DeepClone();
                WriteAllText(dstShared, a.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch { }

        // Logo mitnehmen
        try
        {
            var lf = AppSettings.Current.LogoFile;   // nicht LogoPath: der liest CloudStorage.Dir (hier evtl. noch nicht gesetzt)
            var logo = string.IsNullOrEmpty(lf) ? "" : Path.IsPathRooted(lf) ? lf : Path.Combine(from, lf);
            if (!string.IsNullOrEmpty(logo) && File.Exists(logo))
            {
                var dst = Path.Combine(to, Path.GetFileName(logo));
                if (!File.Exists(dst)) File.Copy(logo, dst);
            }
        }
        catch { }
    }

    /// <summary>Vereinigt zwei JSON-Listen ohne Doppelte; der Verlauf bleibt nach Zeit sortiert und auf 300 Einträge begrenzt.</summary>
    internal static JsonArray MergeLists(JsonArray a, JsonArray b, bool history)
    {
        var items = new List<JsonNode>();
        var seen = new HashSet<string>();
        foreach (var n in (a ?? new JsonArray()).Concat(b ?? new JsonArray()))
        {
            if (n == null || !seen.Add(n.ToJsonString())) continue;
            items.Add(n.DeepClone());
        }
        if (history)
            items = items.OrderByDescending(n => n["Time"]?.ToString() is { } t && DateTime.TryParse(t, out var d) ? d : DateTime.MinValue)
                .Take(300).ToList();
        return new JsonArray(items.ToArray());
    }

    /* ------------------------------------------------------------------ Lesen/Schreiben */

    /// <summary>
    /// Datei aus dem gemeinsamen Ordner lesen (lädt iCloud-Platzhalter zuerst herunter); null = nicht vorhanden.
    /// Ist sie vorhanden, aber noch nicht geladen oder gesperrt: IOException – nie mit „nicht vorhanden“ verwechseln, sonst wird sie überschrieben.
    /// </summary>
    public static string ReadAllText(string path)
    {
        EnsureDownloaded(path);
        if (!File.Exists(path))
            return File.Exists(Placeholder(path)) ? throw new IOException(L.F("{0} wird noch aus der Cloud geladen – bitte kurz warten.", Path.GetFileName(path))) : null;
        for (int i = 0; ; i++)
        {
            try
            {
                var text = File.ReadAllText(path);
                Remember(path);
                return text;
            }
            catch (IOException) when (i < 3) { Thread.Sleep(150); }   // Cloud-Client schreibt gerade
        }
    }

    /// <summary>
    /// Schreibt erst in eine Hilfsdatei und ersetzt dann die Datei – so sieht der Cloud-Client (und ein anderes Gerät)
    /// nie eine halb geschriebene Datei.
    /// </summary>
    public static void WriteAllText(string path, string text)
    {
        JsonStore.WriteAtomic(path, text);
        Remember(path);
    }

    /// <summary>Datei beim nächsten <see cref="Refresh"/> als geändert behandeln (neu laden).</summary>
    internal static void Forget(string path) { lock (Gate) Seen.Remove(path); }

    /// <summary>Vorhanden – auch wenn iCloud die Datei gerade ausgelagert hat.</summary>
    internal static bool Exists(string path) => File.Exists(path) || File.Exists(Placeholder(path));

    /// <summary>Platzhalter einer von iCloud ausgelagerten Datei.</summary>
    private static string Placeholder(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", "." + Path.GetFileName(path) + ".icloud");

    private static void Remember(string path)
    {
        try { lock (Gate) Seen[path] = File.GetLastWriteTimeUtc(path); } catch { }
    }

    /* ------------------------------------------------------------------ Änderungen anderer Geräte */

    /// <summary>
    /// Prüft, ob ein anderes Gerät gemeinsame Dateien geändert hat, und lädt sie dann neu.
    /// Aufrufen im UI-Thread (z. B. wenn das Fenster wieder aktiv wird) – die Listen sind an die Oberfläche gebunden.
    /// </summary>
    public static bool Refresh()
    {
        if (_dir == null || !HasChanges()) return false;
        ReloadStores();
        return true;
    }

    private static bool HasChanges()
    {
        try
        {
            foreach (var file in new[] { "history.json", "favorites.json", "ssh-hosts.json", SharedSettingsFile })
                if (IsChanged(Path.Combine(_dir, file))) return true;
            var projects = Path.Combine(_dir, "projects");
            if (!Directory.Exists(projects)) return false;
            var files = Directory.GetFiles(projects, "*.json");
            lock (Gate)
            {
                var known = Seen.Keys.Where(k => k.StartsWith(projects, StringComparison.OrdinalIgnoreCase)).ToList();
                if (known.Count != files.Length) return true;
            }
            if (files.Any(IsChanged)) return true;
            return Directory.GetFiles(projects, "*.icloud").Length > 0;   // noch nicht geladene Projekte vom anderen Gerät
        }
        catch { return false; }

        bool IsChanged(string path)
        {
            var exists = File.Exists(path);
            lock (Gate)
            {
                if (!Seen.TryGetValue(path, out var t)) return exists;
                return !exists || File.GetLastWriteTimeUtc(path) != t;
            }
        }
    }

    private static void ReloadStores()
    {
        AppSettings.Current.ReloadShared();
        HistoryStore.Reload();
        ProjectStore.Reload();
        Services.Ssh.SshStore.Reload();
        try { Changed?.Invoke(null, EventArgs.Empty); } catch { }
    }

    /* ------------------------------------------------------------------ iCloud-Platzhalter (macOS/iOS) */

    /// <summary>
    /// iCloud lagert selten genutzte Dateien aus („.name.json.icloud“). Dann den Download anstoßen und kurz warten.
    /// OneDrive/Dropbox laden Platzhalter beim Lesen selbst.
    /// </summary>
    internal static void EnsureDownloaded(string path)
    {
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsIOS()) || File.Exists(path)) return;
        if (!File.Exists(Placeholder(path))) return;
        StartDownload(path);
        for (int i = 0; i < 25 && !File.Exists(path); i++) Thread.Sleep(200);
    }

    /// <summary>Alle ausgelagerten iCloud-Dateien eines Ordners anfordern (ohne zu warten).</summary>
    internal static void RequestDownloads(string dir)
    {
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsIOS()) || !Directory.Exists(dir)) return;
        try
        {
            foreach (var stub in Directory.GetFiles(dir, ".*.icloud"))
            {
                var name = Path.GetFileName(stub);
                StartDownload(Path.Combine(dir, name[1..^".icloud".Length]));
            }
        }
        catch { }
    }

    private const string ObjC = "/usr/lib/libobjc.dylib";
    [DllImport(ObjC)] private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr target, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr MsgPtr(IntPtr target, IntPtr sel, IntPtr arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr MsgStr(IntPtr target, IntPtr sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte MsgDownload(IntPtr target, IntPtr sel, IntPtr url, out IntPtr error);

    /// <summary>-[NSFileManager startDownloadingUbiquitousItemAtURL:error:]</summary>
    private static void StartDownload(string path)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) NativeLibrary.TryLoad("/System/Library/Frameworks/Foundation.framework/Foundation", out _);
            var pool = objc_autoreleasePoolPush();
            try
            {
                var str = MsgStr(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), path);
                var url = MsgPtr(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), str);
                var fm = Msg(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
                if (url != IntPtr.Zero && fm != IntPtr.Zero)
                    MsgDownload(fm, sel_registerName("startDownloadingUbiquitousItemAtURL:error:"), url, out _);
            }
            finally { objc_autoreleasePoolPop(pool); }
        }
        catch { }
    }

    public static bool SamePath(string a, string b)
    {
        if (a == null || b == null) return false;
        try
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
                OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch { return false; }
    }
}

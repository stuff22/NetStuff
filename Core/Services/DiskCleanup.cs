using System.Globalization;
using System.Text.RegularExpressions;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>Wie gefahrlos sich ein Eintrag löschen lässt.</summary>
public enum CleanupSafety
{
    /// <summary>Wird neu erzeugt oder ist sicher überflüssig (Papierkorb, Caches, alte Temp-Dateien …).</summary>
    Safe,
    /// <summary>Wahrscheinlich überflüssig, aber vor dem Löschen ansehen (Installer, Sicherungen, ältere Versionen …).</summary>
    Review,
    /// <summary>Nicht von Hand löschen: Systemordner, vom System verwaltete Dateien, Programm- oder Mediathek-Pakete.</summary>
    Keep,
}

/// <summary>Ein Löschvorschlag aus den Aufräum-Kandidaten, mit Sicherheitsstufe und Begründung.</summary>
public sealed class CleanupSuggestion
{
    public DiskNode Node { get; init; }
    public string Category { get; init; }
    public CleanupSafety Safety { get; init; }
    public string Reason { get; init; }

    public string Name => Node.Name;
    public string FullPath => Node.FullPath;
    public string FolderPath => Node.FolderPath;
    public long Size => Node.Size;
    public string SizeText => Node.SizeText;
    public string ModifiedText => Node.ModifiedText;
    public string CategoryText => L.T(Category);
    public string ReasonText => L.T(Reason);
    public Level Level => DiskCleanup.LevelOf(Safety);
    public string SafetyText => DiskCleanup.SafetyText(Safety);
    /// <summary>Für die Sortierung: gefahrlos zuerst, darin die größten.</summary>
    public int SafetyOrder => (int)Safety;
}

/// <summary>Mehrere Versionen derselben Datei in einem Ordner (Angebot_v2/v3, Bericht (1), Setup-1.4/1.5 …).</summary>
public sealed class VersionGroup
{
    public string Name { get; init; }
    public string Folder { get; init; }
    public List<VersionFile> Files { get; } = new();
    /// <summary>Fotos, Videos, Musik: nur identische Kopien zählen – „(1)“ ist dort oft einfach ein anderes Foto mit gleichem Namen.</summary>
    public bool Media { get; init; }
    public VersionFile Keeper => Files.FirstOrDefault(f => f.Keep);
    /// <summary>Platz, der frei würde, wenn alle Vorschläge zum Löschen umgesetzt werden.</summary>
    public long Reclaimable => Files.Where(f => !f.Keep && f.Safety != CleanupSafety.Keep).Sum(f => f.Node.Size);
}

/// <summary>Eine Datei einer <see cref="VersionGroup"/> mit Vergleich zur behaltenen Version.</summary>
public sealed class VersionFile
{
    public VersionGroup Group { get; init; }
    public DiskNode Node { get; init; }
    /// <summary>Gefundenes Merkmal im Namen, z. B. „v3“, „1.5.0“, „2025-04-12“, „Kopie (2)“.</summary>
    public string Marker { get; init; }
    public bool Keep { get; internal set; }
    public bool? Identical { get; internal set; }
    public CleanupSafety Safety { get; internal set; }
    public string Suggestion { get; internal set; }
    public string Comparison { get; internal set; }

    internal long[] Version;
    internal DateTime? NameDate;
    internal bool IsCopy;

    public string GroupName => Group.Name;
    /// <summary>Gruppenzeile in der Tabelle: „angebot.docx · /Pfad · 1,2 MB frei“.</summary>
    public string GroupLabel => $"{Group.Name}  ·  {Group.Folder}  ·  " + L.F("{0} frei", DiskAnalyzer.FormatSize(Group.Reclaimable));
    public string Name => Node.Name;
    public string FullPath => Node.FullPath;
    public string FolderPath => Node.FolderPath;
    public long Size => Node.Size;
    public string SizeText => Node.SizeText;
    public DateTime Modified => Node.Modified;
    public string ModifiedText => Node.Modified == default ? "" : Node.Modified.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public string MarkerText => string.IsNullOrEmpty(Marker) ? L.T("(ohne)") : Marker;
    public string SuggestionText => L.T(Suggestion);
    public string ComparisonText => Comparison;
    public Level Level => Keep ? Level.Info : DiskCleanup.LevelOf(Safety);
    /// <summary>Für die Sortierung: Gruppe mit dem meisten Einsparpotenzial zuerst, darin die behaltene Datei oben.</summary>
    public long GroupOrder => -Group.Reclaimable;
}

/// <summary>
/// Löschvorschläge für den Speicher-Checker (nur Windows und macOS): stuft die Aufräum-Kandidaten nach Gefahr ein
/// und findet mehrere Versionen derselben Datei. Löscht selbst nichts.
/// </summary>
public static class DiskCleanup
{
    public static Level LevelOf(CleanupSafety s) => s switch
    {
        CleanupSafety.Safe => Level.Ok,
        CleanupSafety.Review => Level.Warn,
        _ => Level.Bad,
    };

    public static string SafetyText(CleanupSafety s) => s switch
    {
        CleanupSafety.Safe => L.T("Gefahrlos"),
        CleanupSafety.Review => L.T("Prüfen"),
        _ => L.T("Nicht löschen"),
    };

    /* ------------------------------------------------------------------ Geschützte Orte */

    /// <summary>Dateiendungen von Paketen, deren Inhalt nur das Programm selbst verwalten darf (Apps, Mediatheken, Bundles).</summary>
    private static readonly string[] PackageSuffixes =
    {
        ".app", ".framework", ".bundle", ".kext", ".plugin", ".photoslibrary", ".photolibrary", ".musiclibrary", ".tvlibrary",
        ".imovielibrary", ".fcpbundle", ".logicx", ".band", ".aplibrary", ".sparsebundle", ".backupbundle", ".xcarchive",
    };

    private static readonly HashSet<string> VcsDirs = new(StringComparer.OrdinalIgnoreCase) { ".git", ".svn", ".hg" };

    /// <summary>
    /// Liegt der Pfad an einem Ort, an dem man nicht von Hand löschen soll? Liefert die höchste erlaubte Stufe
    /// (<see cref="CleanupSafety.Keep"/> = gar nicht, <see cref="CleanupSafety.Review"/> = höchstens „prüfen“) und den Grund.
    /// Geprüft werden Windows- und macOS-Pfade gleichermaßen (auch auf Netzwerkfreigaben und externen Laufwerken).
    /// </summary>
    public static (CleanupSafety Cap, string Reason)? Protection(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var seg = path.Split('/', '\\').Where(s => s != "").ToList();
        if (seg.Count == 0) return null;

        foreach (var s in seg)
        {
            if (PackageSuffixes.Any(x => s.EndsWith(x, StringComparison.OrdinalIgnoreCase) && s.Length > x.Length))
                return (CleanupSafety.Keep, "Liegt in einem Programm- oder Mediathek-Paket – nur über das Programm selbst aufräumen.");
            if (VcsDirs.Contains(s))
                return (CleanupSafety.Keep, "Gehört zur Versionsverwaltung (Git/SVN) – Löschen zerstört den Verlauf des Projekts.");
            if (s.Equals("Backups.backupdb", StringComparison.OrdinalIgnoreCase) || s.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase))
                return (CleanupSafety.Keep, "Vom System verwaltete Sicherung bzw. Wiederherstellungspunkte – nicht von Hand löschen.");
        }

        // Pfad relativ zur Wurzel des Laufwerks: „C:“, „\\server\share“, „/Volumes/Name“ überspringen
        int start = 0;
        if (seg[0].Length == 2 && seg[0][1] == ':') start = 1;
        else if (path.StartsWith(@"\\") || path.StartsWith("//")) start = Math.Min(2, seg.Count);
        else if (seg[0] == "Volumes" && seg.Count >= 2) start = 2;
        var rel = seg.Skip(start).ToList();
        if (rel.Count == 0) return null;
        bool Is(int i, string name) => rel.Count > i && rel[i].Equals(name, StringComparison.OrdinalIgnoreCase);

        // Windows
        if (Is(0, "Windows"))
        {
            if (Is(1, "Temp")) return (CleanupSafety.Review, "Temporärer Ordner von Windows – besser über „Temporäre Dateien entfernen“ in den Einstellungen.");
            if (Is(1, "SoftwareDistribution") && Is(2, "Download")) return (CleanupSafety.Review, "Update-Downloads – besser über die Datenträgerbereinigung entfernen.");
            if (Is(1, "Installer")) return (CleanupSafety.Keep, "Windows-Installer-Cache – wird zum Reparieren und Deinstallieren von Programmen gebraucht.");
            return (CleanupSafety.Keep, "Windows-Systemordner – nicht von Hand löschen.");
        }
        if (Is(0, "Program Files") || Is(0, "Program Files (x86)"))
            return (CleanupSafety.Keep, "Programmordner – Programme über „Apps“ in den Einstellungen deinstallieren.");
        if (Is(0, "ProgramData"))
            return Is(1, "Package Cache")
                ? (CleanupSafety.Keep, "Installationspakete von Programmen – werden für Updates und Deinstallation gebraucht.")
                : (CleanupSafety.Review, "Programmdaten für alle Benutzer – nur löschen, wenn das Programm nicht mehr installiert ist.");
        if (Is(0, "Recovery") || Is(0, "Boot") || Is(0, "$WinREAgent") || Is(0, "$SysReset"))
            return (CleanupSafety.Keep, "Wiederherstellung bzw. Start von Windows – nicht löschen.");
        int appData = rel.FindIndex(s => s.Equals("AppData", StringComparison.OrdinalIgnoreCase));
        if (appData >= 0 && rel.Count > appData + 2 && rel[appData + 1].Equals("Local", StringComparison.OrdinalIgnoreCase)
            && rel[appData + 2].Equals("Packages", StringComparison.OrdinalIgnoreCase))
            return (CleanupSafety.Review, "Daten einer Store-App – besser über Einstellungen › Apps › Erweiterte Optionen › Zurücksetzen.");

        // macOS
        if (Is(0, "System") || Is(0, "usr") || Is(0, "bin") || Is(0, "sbin") || Is(0, "private"))
            return (CleanupSafety.Keep, "macOS-Systemordner – wird vom System verwaltet.");
        if (Is(0, "Applications"))
            return (CleanupSafety.Keep, "Programme – über den Finder (in den Papierkorb ziehen) oder das Deinstallationsprogramm entfernen.");
        if (Is(0, "Library"))
            return (CleanupSafety.Review, "Systemweite Bibliothek – betrifft alle Benutzer, nur gezielt löschen.");
        if (seg.Any(s => s.Equals("CloudStorage", StringComparison.OrdinalIgnoreCase) || s.Equals("Mobile Documents", StringComparison.OrdinalIgnoreCase)
                         || s.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) || s.Equals("Dropbox", StringComparison.OrdinalIgnoreCase)
                         || s.Equals("Google Drive", StringComparison.OrdinalIgnoreCase) || s.Equals("iCloudDrive", StringComparison.OrdinalIgnoreCase)
                         || s.Equals("iCloud Drive", StringComparison.OrdinalIgnoreCase) || s.StartsWith("Nextcloud", StringComparison.OrdinalIgnoreCase)))
            return (CleanupSafety.Review, "Liegt in einem Cloud-Ordner – Löschen entfernt die Datei auf allen Geräten.");
        int lib = rel.FindIndex(s => s.Equals("Library", StringComparison.OrdinalIgnoreCase));
        if (lib >= 0 && rel.Count > lib + 1 && (rel[lib + 1].Equals("Containers", StringComparison.OrdinalIgnoreCase)
            || rel[lib + 1].Equals("Group Containers", StringComparison.OrdinalIgnoreCase)))
            return (CleanupSafety.Review, "Daten einer Mac-App (Sandbox-Container) – nur löschen, wenn die App nicht mehr verwendet wird.");
        return null;
    }

    /* ------------------------------------------------------------------ Programm- und Website-Ordner */

    /// <summary>Dateien, an denen man den Stammordner eines Software-Projekts oder einer Website erkennt.</summary>
    private static readonly HashSet<string> ProjectMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json", "composer.json", "wp-config.php", "wp-load.php", "pom.xml", "build.gradle", "build.gradle.kts", "Cargo.toml",
        "go.mod", "pyproject.toml", "setup.py", "Gemfile", "Podfile", "Package.swift", "CMakeLists.txt", "artisan", ".git",
    };

    private static readonly string[] ProjectMarkerSuffixes = { ".csproj", ".sln", ".slnx", ".xcodeproj", ".vcxproj", ".fsproj" };

    /// <summary>Ordnernamen, die nur in Programmen und Websites vorkommen.</summary>
    private static readonly HashSet<string> CodeDirs = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "vendor", "wp-content", "wp-includes", "wp-admin", "site-packages", "bower_components", "Pods", ".venv", "venv" };

    /// <summary>
    /// Gehört der Ordner zu einem Software-Projekt oder einer Website? Dort heißen auch Programmteile „Cache“ oder „tmp“,
    /// und Dateien wie „v4-shims.scss“ sind keine Versionen – also nie „gefahrlos“ und keine Versionsvorschläge.
    /// </summary>
    public static bool IsCodeTree(DiskNode folder, Dictionary<DiskNode, bool> cache = null)
    {
        var visited = new List<DiskNode>();
        bool result = false;
        for (var d = folder; d != null; d = d.Parent)
        {
            if (cache != null && cache.TryGetValue(d, out var known)) { result = known; break; }
            visited.Add(d);
            if (CodeDirs.Contains(d.Name) || !IsUserFolder(d) && d.Children?.Any(c =>
                    ProjectMarkers.Contains(c.Name) || ProjectMarkerSuffixes.Any(x => c.Name.EndsWith(x, StringComparison.OrdinalIgnoreCase))) == true)
            {
                result = true;
                break;
            }
        }
        if (cache != null) foreach (var v in visited) cache[v] = result;
        return result;
    }

    /// <summary>Downloads, Schreibtisch, Dokumente, Benutzerordner: dort liegen Projektdateien oft nur lose herum.</summary>
    private static bool IsUserFolder(DiskNode d) =>
        UserFolderNames.Contains(d.Name) || d.Parent?.Name is "Users" or "home" or "Benutzer";

    private static readonly HashSet<string> UserFolderNames = new(StringComparer.OrdinalIgnoreCase)
        { "Downloads", "Download", "Desktop", "Schreibtisch", "Documents", "Dokumente", "OneDrive", "iCloud Drive" };

    /// <summary>Bekannte Orte, an denen Caches liegen, die Programme selbst neu erzeugen.</summary>
    private static bool InKnownCacheLocation(DiskNode n)
    {
        if (KnownCacheNames.Contains(n.Name)) return true;
        for (var p = n.Parent; p != null; p = p.Parent)
        {
            if (p.Name.Equals("AppData", StringComparison.OrdinalIgnoreCase) || p.Name.Equals(".cache", StringComparison.OrdinalIgnoreCase)) return true;
            if (p.Name.Equals("Caches", StringComparison.OrdinalIgnoreCase) && p.Parent?.Name.Equals("Library", StringComparison.OrdinalIgnoreCase) == true) return true;
        }
        return n.Name.Equals("Caches", StringComparison.OrdinalIgnoreCase) && n.Parent?.Name.Equals("Library", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>Protokoll- und Absturzordner von System und Programmen (nicht: Protokolle in Dokumenten und Kundendaten).</summary>
    private static bool InKnownLogLocation(DiskNode n)
    {
        for (var p = n.IsDir ? n : n.Parent; p != null; p = p.Parent)
        {
            if (LogDirs.Contains(p.Name)) return true;
            if (p.Name.Equals("Logs", StringComparison.OrdinalIgnoreCase) && p.Parent?.Name.Equals("Library", StringComparison.OrdinalIgnoreCase) == true) return true;
            if (p.Name.Equals("AppData", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static readonly HashSet<string> LogDirs = new(StringComparer.OrdinalIgnoreCase)
        { "CrashDumps", "Minidump", "DiagnosticReports", "WER", "LiveKernelReports", "CrashReporter" };

    /// <summary>Cache-Ordnernamen, die eindeutig von Browsern/Laufzeitumgebungen stammen (egal wo sie liegen).</summary>
    private static readonly HashSet<string> KnownCacheNames = new(StringComparer.OrdinalIgnoreCase)
        { "cache2", "Code Cache", "GPUCache", "INetCache", "CachedData", "ShaderCache", "DXCache", "D3DSCache", "__pycache__", "CrashpadMetrics", "Service Worker", "WebCache" };

    /* ------------------------------------------------------------------ Löschvorschläge */

    /// <summary>Alle Aufräum-Kandidaten als einzelne Vorschläge mit Sicherheitsstufe, gefahrlose und große zuerst.</summary>
    public static List<CleanupSuggestion> Suggestions(DiskReport report, DateTime? now = null)
    {
        var today = now ?? DateTime.UtcNow;
        var list = new List<CleanupSuggestion>();
        var code = new Dictionary<DiskNode, bool>();
        foreach (var h in report.Hints)
            foreach (var n in h.Entries)
            {
                var (safety, reason) = Assess(h.Title, n, today);
                if (safety == CleanupSafety.Safe && h.Title != "Papierkorb" && n.Parent != null && IsCodeTree(n.IsDir ? n : n.Parent, code))
                    (safety, reason) = (CleanupSafety.Review, "Liegt in einem Programm- oder Website-Ordner – kann ein Bestandteil davon sein, nicht nur ein Zwischenspeicher.");
                if (Protection(n.FullPath) is { } p && p.Cap > safety)
                    (safety, reason) = (p.Cap, p.Reason);
                list.Add(new CleanupSuggestion { Node = n, Category = h.Title, Safety = safety, Reason = reason });
            }
        return list.OrderBy(s => s.Safety).ThenByDescending(s => s.Size).ToList();
    }

    private static readonly HashSet<string> RegenerableDev = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".npm", ".nuget", ".gradle", "DerivedData", "bower_components" };

    private static (CleanupSafety, string) Assess(string rule, DiskNode n, DateTime now)
    {
        double days = n.Modified == default ? 9999 : (now - n.Modified).TotalDays;
        switch (rule)
        {
            case "Papierkorb":
                return (CleanupSafety.Safe, "Bereits gelöscht – Papierkorb leeren.");
            case "Reste von Windows-Upgrades":
                return (CleanupSafety.Keep, "Nicht von Hand löschen: Einstellungen › System › Speicher › Temporäre Dateien › „Vorherige Windows-Installation“.");
            case "Temporäre Dateien":
                return days >= 7
                    ? (CleanupSafety.Safe, "Temporär und seit über einer Woche unverändert.")
                    : (CleanupSafety.Review, "Temporär, aber kürzlich geändert – vielleicht noch in Benutzung.");
            case "Caches (Zwischenspeicher)":
                return InKnownCacheLocation(n)
                    ? (CleanupSafety.Safe, "Wird bei Bedarf neu erstellt. Das Programm vorher schließen.")
                    : (CleanupSafety.Review, "Heißt „Cache“, liegt aber nicht an einem bekannten Cache-Ort – prüfen, ob ein Programm ihn braucht.");
            case "Installationsdateien & Abbilder":
                return (CleanupSafety.Review, "Installer bzw. Abbild – nach der Installation meist nicht mehr nötig.");
            case "Bereits entpackte Archive":
                return (CleanupSafety.Review, "Daneben liegt ein gleichnamiger Ordner – prüfen, ob der Inhalt vollständig entpackt ist.");
            case "Sicherungskopien":
                return (CleanupSafety.Review, "Sicherungskopie – prüfen, ob die Originaldatei noch existiert.");
            case "Absturzabbilder & große Protokolle":
                if (!InKnownLogLocation(n))
                    return (CleanupSafety.Review, "Protokoll bzw. Abbild außerhalb der System-Protokollordner – kann zu Kundendaten oder einer Sicherung gehören.");
                return n.IsDir || n.Extension != "log" || days >= 30
                    ? (CleanupSafety.Safe, "Nur für die Fehlersuche nötig.")
                    : (CleanupSafety.Review, "Protokoll wird noch geschrieben – vielleicht noch in Benutzung.");
            case "Software-Abhängigkeiten":
                return RegenerableDev.Contains(n.Name) && (n.Name != "node_modules" || n.Parent?.Children?.Any(c => c.Name == "package.json") == true)
                    ? (CleanupSafety.Safe, "Lässt sich jederzeit neu herunterladen bzw. erzeugen (z. B. npm install, Build).")
                    : (CleanupSafety.Review, "Build-Ordner bzw. virtuelle Umgebung – lässt sich meist neu erzeugen.");
            case "Virtuelle Festplatten":
                return (CleanupSafety.Review, "Enthält ein ganzes System – nur löschen, wenn die virtuelle Maschine nicht mehr gebraucht wird.");
            case "Outlook-Datendateien":
                return n.Extension == "ost"
                    ? (CleanupSafety.Review, "Zwischenspeicher des Postfachs – Outlook vorher schließen, wird neu geladen.")
                    : (CleanupSafety.Keep, "E-Mail-Archiv (.pst) – enthält oft Mails, die es nirgends sonst gibt.");
            case "Auslagerung & Ruhezustand":
                return (CleanupSafety.Keep, "Vom System verwaltet. Ruhezustand ggf. mit „powercfg /h off“ abschalten.");
            default:
                return (CleanupSafety.Review, "Vor dem Löschen prüfen.");
        }
    }

    /// <summary>Zusammenfassung für die Übersicht und den Bericht.</summary>
    public static CheckSection Summary(List<CleanupSuggestion> list)
    {
        var items = new List<CheckItem>();
        foreach (var s in new[] { CleanupSafety.Safe, CleanupSafety.Review, CleanupSafety.Keep })
        {
            var part = list.Where(x => x.Safety == s).ToList();
            if (part.Count == 0) continue;
            items.Add(new CheckItem(SafetyText(s), L.F("{0} in {1:N0} Einträgen", DiskAnalyzer.FormatSize(part.Sum(x => x.Size)), part.Count), LevelOf(s)));
        }
        if (items.Count == 0) items.Add(new CheckItem("", "Keine Löschvorschläge.", Level.Ok));
        return new CheckSection("Löschvorschläge", items,
            "„Gefahrlos“ wird neu erzeugt oder ist sicher überflüssig. Systemordner, Programme und Mediatheken werden nie als gefahrlos eingestuft. Details im Reiter „Aufräumen“.");
    }

    /* ------------------------------------------------------------------ Versionen */

    private static readonly HashSet<string> MediaCategories = new() { "Bilder", "Videos", "Musik & Audio" };
    private static readonly HashSet<string> SkipCategories = new() { "Programme & Bibliotheken", "Quellcode", "Temporär & Protokolle" };
    private static readonly HashSet<string> SkipExtensions = new(StringComparer.OrdinalIgnoreCase)
        { "scss", "sass", "less", "map", "php", "twig", "inc", "vue", "jsx", "tsx", "sh", "rb", "go", "rs", "swift", "kt", "m", "mm", "lock", "plist", "ini", "cfg", "conf" };

    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Sep = @"[\s_\-.]";
    private static readonly Regex CopyOfPrefix = new(@"^(kopie von|copy of)\s+", Ci);
    private static readonly Regex CopySuffix = new(@"(?:\s*-\s*|[\s_]+)(kopie|copy|kopia)(?:\s*\(?(\d+)\)?)?$", Ci);
    private static readonly Regex NumberSuffix = new(@"\s*\((\d{1,3})\)$", Ci);
    private static readonly Regex DateToken = new(@"(?<![0-9])(?:(\d{4})[-_.](\d{2})[-_.](\d{2})|(\d{4})(\d{2})(\d{2})|(\d{2})\.(\d{2})\.(\d{4}))(?![0-9])", Ci);
    private static readonly Regex VToken = new(@"(?<=^|" + Sep + @")(?:v|ver|version|rev)" + @"[\s._-]?(\d+(?:[._]\d+){0,3})(?=$|" + Sep + ")", Ci);
    private static readonly Regex DottedVersion = new(@"(?<=" + Sep + @"|^)(\d+(?:\.\d+){1,3})(?=$|[\s_\-])", Ci);
    private static readonly Regex StatusWord = new(@"(?<=^|" + Sep + @")(final|finale?|endg(?:ü|ue)ltig|neu|new|alt|old|draft|entwurf|latest|aktuell|updated|korrigiert|überarbeitet)(\d*)(?=$|" + Sep + ")", Ci);
    private static readonly Regex TimeToken = new(@"(?<=^|" + Sep + @"|,)(?:(?:um|at)\s+)?([01]?\d|2[0-3])[.:h\-]([0-5]\d)(?:[.:\-]([0-5]\d))?(?=$|" + Sep + "|,)", Ci);
    private static readonly Regex Separators = new(Sep + "+", Ci);

    /// <summary>Ergebnis der Namenszerlegung: Schlüssel ohne Versions-Merkmale, und was gefunden wurde.</summary>
    public sealed record NameParts(string Key, string Marker, long[] Version, DateTime? Date, bool IsCopy, bool StatusWord = false)
    {
        /// <summary>Unterscheidet sich nur durch ein Datum (Auszüge, Berichte, Sicherungen je Tag) – das sind eigene Dokumente, keine Versionen.</summary>
        public bool DateOnly => Date != null && Version == null && !IsCopy && !StatusWord;
    }

    /// <summary>
    /// Zerlegt einen Dateinamen (ohne Endung) in einen Vergleichsschlüssel und Versions-Merkmale.
    /// Bei Bildern, Videos und Musik zählen nur Kopie-Merkmale („(1)“, „Kopie“) – Datums- und Nummernfolgen sind dort normal.
    /// </summary>
    public static NameParts ParseName(string baseName, bool media = false)
    {
        string s = baseName.Trim();
        var markers = new List<string>();
        bool copy = false;
        long[] version = null;
        DateTime? date = null;
        bool status = false;

        var m = CopyOfPrefix.Match(s);
        if (m.Success) { s = s[m.Length..]; copy = true; markers.Add(L.T("Kopie")); }
        for (bool again = true; again;)
        {
            again = false;
            if ((m = NumberSuffix.Match(s)).Success)
            {
                s = s[..m.Index]; copy = true; markers.Add($"({m.Groups[1].Value})"); again = true;
            }
            if ((m = CopySuffix.Match(s)).Success && m.Index > 0)
            {
                s = s[..m.Index]; copy = true; markers.Add(L.T("Kopie") + (m.Groups[2].Success ? " " + m.Groups[2].Value : "")); again = true;
            }
        }
        if (!media)
        {
            if ((m = DateToken.Match(s)).Success)
            {
                date = ParseDate(m);
                if (date != null)
                {
                    markers.Add(m.Value);
                    s = s.Remove(m.Index, m.Length);
                    // Uhrzeit zum Datum („21.47“, „um 08.42.00“, „at 14.42.02“) ist keine Versionsnummer
                    while ((m = TimeToken.Match(s)).Success) { markers.Add(m.Value); s = s.Remove(m.Index, m.Length); }
                }
            }
            if ((m = VToken.Match(s)).Success)
            {
                version = ParseVersion(m.Groups[1].Value);
                markers.Add(m.Value);
                s = s.Remove(m.Index, m.Length);
            }
            else if ((m = DottedVersion.Match(s)).Success && m.Index > 0 && PlausibleVersion(m.Value))
            {
                version = ParseVersion(m.Value);
                markers.Add(m.Value);
                s = s.Remove(m.Index, m.Length);
            }
            while ((m = StatusWord.Match(s)).Success && Separators.Replace(s.Remove(m.Index, m.Length), "").Length > 0)
            {
                status = true;
                markers.Add(m.Value);
                s = s.Remove(m.Index, m.Length);
            }
        }
        var key = Separators.Replace(s, " ").Trim().ToLowerInvariant();
        // Merkmale in der Reihenfolge, in der sie im Namen stehen
        var ordered = markers.Select(x => (x, i: baseName.IndexOf(x.Trim(' ', '_', '-', '.', '(', ')'), StringComparison.OrdinalIgnoreCase)))
            .OrderBy(t => t.i < 0 ? int.MaxValue : t.i).Select(t => t.x.Trim(' ', '_', '-', '.'));
        return new NameParts(key, string.Join(" ", ordered), version, date, copy, status);
    }

    private static DateTime? ParseDate(Match m)
    {
        int y, mo, d;
        if (m.Groups[1].Success) (y, mo, d) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        else if (m.Groups[4].Success) (y, mo, d) = (int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value), int.Parse(m.Groups[6].Value));
        else (y, mo, d) = (int.Parse(m.Groups[9].Value), int.Parse(m.Groups[8].Value), int.Parse(m.Groups[7].Value));
        if (y < 1980 || y > 2100 || mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) return null;
        return new DateTime(y, mo, d);
    }

    /// <summary>„1.4.2“ ja, Aktenzeichen wie „43183.2021.24848.1“ nein: erster Teil höchstens 4, die übrigen höchstens 3 Ziffern.</summary>
    private static bool PlausibleVersion(string v)
    {
        var parts = v.Split('.');
        if (parts.Length is < 2 or > 4 || parts[0].Length > 4 || parts.Skip(1).Any(p => p.Length > 3)) return false;
        // Uhrzeiten (08.42, 14.42.02) sind keine Versionen
        return !(parts[0].Length == 2 && parts[0][0] == '0') && !(parts.Length == 3 && parts.All(p => p.Length == 2));
    }

    private static long[] ParseVersion(string v) =>
        v.Split('.', '_').Select(p => long.TryParse(p.Length > 18 ? p[..18] : p, out var n) ? n : 0).ToArray();

    private static int CompareVersion(long[] a, long[] b)
    {
        if (a == null || b == null) return (a == null ? 0 : 1) - (b == null ? 0 : 1);
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            long x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    /// <summary>Welche Datei ist „neuer“? Versionsnummer vor Datum im Namen vor Änderungsdatum; Kopien verlieren bei Gleichstand.</summary>
    private static int CompareNewer(VersionFile a, VersionFile b)
    {
        int c = CompareVersion(a.Version, b.Version);
        if (c != 0) return c;
        c = Nullable.Compare(a.NameDate, b.NameDate);
        if (c != 0) return c;
        if (a.IsCopy != b.IsCopy && Math.Abs((a.Modified - b.Modified).TotalMinutes) < 1) return a.IsCopy ? -1 : 1;
        c = a.Modified.CompareTo(b.Modified);
        if (c != 0) return c;
        return a.IsCopy == b.IsCopy ? 0 : a.IsCopy ? -1 : 1;
    }

    /// <summary>Caches, temporäre und versteckte Ordner, Programmdaten (~/Library außer iCloud/Cloud-Speicher, AppData): dort keine Versionsvorschläge.</summary>
    private static bool NotForVersions(DiskNode folder)
    {
        for (var d = folder; d?.Parent != null; d = d.Parent)
        {
            var n = d.Name;
            if (n.StartsWith('.') || n.Equals("AppData", StringComparison.OrdinalIgnoreCase) || NoVersionDirs.Contains(n)) return true;
            if (n.Equals("Library", StringComparison.OrdinalIgnoreCase) && folder != d)
            {
                // ~/Library/Mobile Documents (iCloud Drive) und ~/Library/CloudStorage (OneDrive …) sind Dokumente
                var below = folder;
                while (below.Parent != d) below = below.Parent;
                if (!below.Name.Equals("Mobile Documents", StringComparison.OrdinalIgnoreCase) && !below.Name.Equals("CloudStorage", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    private static readonly HashSet<string> NoVersionDirs = new(StringComparer.OrdinalIgnoreCase)
        { "Cache", "Caches", "cache2", "Temp", "Tmp", "$RECYCLE.BIN", "Code Cache", "GPUCache", "DerivedData", "Logs" };

    /// <summary>Gruppen von Dateien im selben Ordner, die Versionen bzw. Kopien voneinander sind (ohne Inhaltsvergleich).</summary>
    public static List<VersionGroup> FindVersionGroups(DiskNode root)
    {
        var groups = new List<VersionGroup>();
        var code = new Dictionary<DiskNode, bool>();
        foreach (var folder in root.AllFolders())
        {
            if (folder.Children == null || Protection(folder.FullPath) is { Cap: CleanupSafety.Keep } || IsCodeTree(folder, code) || NotForVersions(folder)) continue;
            var files = folder.Children.Where(c => !c.IsDir && c.Size > 0 && !c.CloudOnly).ToList();
            if (files.Count < 2) continue;
            var parsed = new List<(DiskNode File, string Ext, NameParts Parts)>();
            foreach (var f in files)
            {
                var ext = f.Extension;
                var cat = DiskAnalyzer.CategoryOf(ext);
                if (SkipCategories.Contains(cat) || SkipExtensions.Contains(ext) || f.Name.StartsWith('.') || f.Name.StartsWith("~$")) continue;
                var baseName = ext == "" ? f.Name : f.Name[..^(ext.Length + 1)];
                var parts = ParseName(baseName, MediaCategories.Contains(cat));
                if (parts.Key.Length < 2) continue;
                parsed.Add((f, ext.ToLowerInvariant(), parts));
            }
            foreach (var g in parsed.GroupBy(p => (p.Ext, p.Parts.Key)))
            {
                // Mindestens ein echtes Versions-/Kopie-Merkmal; reine Datumsreihen sind eigene Dokumente
                if (g.Count() < 2 || g.All(p => p.Parts.Marker == "" || p.Parts.DateOnly)) continue;
                var vg = new VersionGroup
                {
                    Name = g.Key.Key + (g.Key.Ext != "" ? "." + g.Key.Ext : ""), Folder = folder.FullPath,
                    Media = MediaCategories.Contains(DiskAnalyzer.CategoryOf(g.Key.Ext)),
                };
                foreach (var p in g)
                    vg.Files.Add(new VersionFile
                    {
                        Group = vg, Node = p.File, Marker = p.Parts.Marker,
                        Version = p.Parts.Version, NameDate = p.Parts.Date, IsCopy = p.Parts.IsCopy,
                    });
                groups.Add(vg);
            }
        }
        return groups;
    }

    /// <summary>
    /// Findet Versionen und Kopien, wählt je Gruppe die neueste zum Behalten und vergleicht die übrigen mit ihr
    /// (gleiche Größe → Inhalt per SHA-256). Fortschritt in gelesenen Bytes.
    /// </summary>
    public static async Task<List<VersionGroup>> FindVersionsAsync(DiskNode root, IProgress<(long Done, long Total)> progress, CancellationToken ct)
    {
        var groups = await Task.Run(() => FindVersionGroups(root), ct);
        foreach (var g in groups)
        {
            var pool = g.Media && g.Files.Any(f => !f.IsCopy) ? g.Files.Where(f => !f.IsCopy).ToList() : g.Files;
            var keeper = pool.Aggregate((a, b) => CompareNewer(a, b) >= 0 ? a : b);
            keeper.Keep = true;
        }

        // Inhaltsvergleich nur, wo die Größe gleich ist (sonst sicher verschieden)
        var toHash = new List<VersionFile>();
        foreach (var g in groups)
        {
            var same = g.Files.Where(f => !f.Keep && f.Size == g.Keeper.Size).ToList();
            if (same.Count == 0) continue;
            toHash.Add(g.Keeper);
            toHash.AddRange(same);
        }
        long total = toHash.Sum(f => f.Size), done = 0;
        void Report(long n) => progress?.Report((Interlocked.Add(ref done, n), total));
        var hashes = new System.Collections.Concurrent.ConcurrentDictionary<VersionFile, string>();
        var po = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct };
        await Parallel.ForEachAsync(toHash, po, async (f, token) =>
        {
            var h = await DiskAnalyzer.FullHashAsync(f.FullPath, token, Report);
            if (h != null) hashes[f] = h;
        });

        foreach (var g in groups) Evaluate(g, hashes);
        // Medien: andere Fotos/Videos mit gleichem Namen sind keine Kopien – nur identische behalten
        foreach (var g in groups.Where(g => g.Media))
            g.Files.RemoveAll(f => !f.Keep && f.Identical != true);
        return groups.Where(g => g.Files.Count >= 2).OrderByDescending(g => g.Reclaimable).ToList();
    }

    private static void Evaluate(VersionGroup g, IDictionary<VersionFile, string> hashes)
    {
        var k = g.Keeper;
        hashes.TryGetValue(k, out var kh);
        // Bei identischem Inhalt lieber die Datei ohne „Kopie“/„(1)“ im Namen behalten
        var plain = g.Files.FirstOrDefault(f => f != k && k.IsCopy && !f.IsCopy && kh != null && hashes.TryGetValue(f, out var fh) && fh == kh);
        if (plain != null) { k.Keep = false; plain.Keep = true; k = plain; }

        k.Safety = CleanupSafety.Keep;
        k.Suggestion = "Behalten – neueste Version";
        k.Comparison = L.T("Vergleichsbasis");
        k.Identical = null;
        if (Protection(k.FullPath) is { } kp && kp.Cap == CleanupSafety.Keep) k.Suggestion = kp.Reason;

        foreach (var f in g.Files.Where(f => f != k))
        {
            bool same = kh != null && f.Size == k.Size && hashes.TryGetValue(f, out var fh) && fh == kh;
            f.Identical = f.Size != k.Size ? false : kh != null && hashes.ContainsKey(f) ? same : null;
            var parts = new List<string>();
            if (same) parts.Add(L.T("Inhalt identisch"));
            else
            {
                long diff = f.Size - k.Size;
                parts.Add(f.Identical == null ? L.T("gleich groß, Inhalt nicht lesbar")
                    : diff == 0 ? L.T("gleich groß, Inhalt verschieden")
                    : L.F("{0} {1}", DiskAnalyzer.FormatSize(Math.Abs(diff)), diff > 0 ? L.T("größer") : L.T("kleiner")));
            }
            var age = k.Modified - f.Modified;
            if (Math.Abs(age.TotalDays) >= 1)
                parts.Add(age.TotalDays > 0 ? L.F("{0:N0} Tage älter", age.TotalDays) : L.F("{0:N0} Tage später geändert", -age.TotalDays));
            f.Comparison = string.Join(" · ", parts);

            if (same)
            {
                f.Safety = CleanupSafety.Safe;
                f.Suggestion = "Löschen – identische Kopie";
            }
            else if (f.Modified > k.Modified.AddMinutes(1))
            {
                f.Safety = CleanupSafety.Review;
                f.Suggestion = "Prüfen – später geändert als die behaltene Version";
            }
            else if (CompareVersion(f.Version, k.Version) < 0 || Nullable.Compare(f.NameDate, k.NameDate) < 0
                     || (f.Version == null && k.Version != null) || f.Marker != "" && StatusWord.IsMatch(f.Marker) && !f.IsCopy)
            {
                f.Safety = CleanupSafety.Review;
                f.Suggestion = "Löschen möglich – ältere Version";
            }
            else
            {
                f.Safety = CleanupSafety.Review;
                f.Suggestion = "Prüfen – anderer Inhalt (kein Duplikat)";
            }
            if (Protection(f.FullPath) is { } p && p.Cap > f.Safety) { f.Safety = p.Cap; f.Suggestion = p.Reason; }
        }
        // Behaltene Datei zuerst, dann neueste zuerst
        var ordered = g.Files.OrderByDescending(f => f.Keep).ThenByDescending(f => f, Comparer<VersionFile>.Create(CompareNewer)).ToList();
        g.Files.Clear();
        g.Files.AddRange(ordered);
    }

    /// <summary>Zusammenfassung der Versionssuche für den Bericht.</summary>
    /// <summary>
    /// Löschbare Einträge aus markierten Zeilen (Ordner, Vorschläge, Versionen). „Nicht löschen“ und die zu behaltende
    /// Version werden übersprungen – <paramref name="skipped"/> zählt sie für den Hinweis.
    /// </summary>
    public static List<DiskNode> DeletableNodes(IEnumerable<object> items, out int skipped)
    {
        var list = new List<DiskNode>();
        skipped = 0;
        foreach (var item in items)
        {
            var node = item switch
            {
                DiskNode n => n,
                CleanupSuggestion s when s.Safety != CleanupSafety.Keep => s.Node,
                VersionFile v when !v.Keep => v.Node,
                _ => null,
            };
            if (node != null) list.Add(node);
            else if (item is CleanupSuggestion or VersionFile) skipped++;
        }
        return list;
    }

    /// <summary>Nach dem Löschen: gelöschte Dateien entfernen, Gruppen mit nur noch einer Datei auflösen.</summary>
    public static List<VersionGroup> WithoutRemoved(List<VersionGroup> groups)
    {
        foreach (var g in groups) g.Files.RemoveAll(f => f.Node == null || f.Node.IsRemoved);
        return groups.Where(g => g.Files.Count > 1).ToList();
    }

    public static CheckSection VersionSummary(List<VersionGroup> groups)
    {
        if (groups.Count == 0) return new CheckSection("Mehrere Versionen", new[] { new CheckItem("", "Keine Dateien mit mehreren Versionen gefunden.", Level.Ok) });
        var items = new List<CheckItem>
        {
            new("Gruppen", groups.Count.ToString("N0", CultureInfo.CurrentCulture)),
            new("Identische Kopien", FormatPart(groups.SelectMany(g => g.Files).Where(f => !f.Keep && f.Safety == CleanupSafety.Safe).ToList()), Level.Ok),
            new("Ältere Versionen (prüfen)", FormatPart(groups.SelectMany(g => g.Files).Where(f => !f.Keep && f.Safety == CleanupSafety.Review).ToList()), Level.Warn),
        };
        foreach (var g in groups.Take(15))
            items.Add(new CheckItem(g.Name, L.F("behalten: {0}", g.Keeper.Name) + " · " + L.F("{0} frei", DiskAnalyzer.FormatSize(g.Reclaimable)) + "\n" + g.Folder));
        return new CheckSection("Mehrere Versionen", items);

        static string FormatPart(List<VersionFile> l) => L.F("{0} in {1:N0} Dateien", DiskAnalyzer.FormatSize(l.Sum(f => f.Size)), l.Count);
    }
}

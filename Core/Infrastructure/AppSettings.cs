using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetStuff.Infrastructure;

/// <summary>Einstellungen, die auf allen Geräten gleich sein sollen (Firmendaten für Berichte, Logo, iPerf-Server).</summary>
public class SharedSettings
{
    public string CompanyName { get; set; } = "";
    public string Technician { get; set; } = "";
    public string CompanyContact { get; set; } = "";
    /// <summary>Dateiname im gemeinsamen Ordner (z. B. „logo.png“); ältere Versionen: vollständiger Pfad.</summary>
    public string LogoFile { get; set; } = "";
    public string IperfServer { get; set; } = "";
}

/// <summary>
/// Benutzereinstellungen. Geräteeinstellungen (Sprache, Design, Router …) liegen in Platform.DataDir/settings.json,
/// die gemeinsamen (<see cref="SharedSettings"/>) zusätzlich im Cloud-Ordner (<see cref="CloudStorage.Dir"/>).
/// </summary>
public class AppSettings
{
    private static string FilePath => Path.Combine(Platform.DataDir, "settings.json");
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static AppSettings _current;

    public string Language { get; set; } = "system";   // system | de | en
    public string Theme { get; set; } = "system";      // system | light | dark
    public string CompanyName { get; set; } = "";
    public string Technician { get; set; } = "";
    public string CompanyContact { get; set; } = "";
    public string LogoFile { get; set; } = "";
    public bool Notifications { get; set; } = true;
    public string ActiveProjectId { get; set; } = "";
    public string IperfServer { get; set; } = "";
    // Netzwerkscanner: MAC-Adressen beim Router erfragen (Kennwort wird nicht gespeichert)
    public bool ScanQueryRouter { get; set; } = true;
    public string ScanRouter { get; set; } = "";
    public string ScanRouterUser { get; set; } = "";
    public string ScanSnmpCommunity { get; set; } = "";
    public string ScanRouterKind { get; set; } = "Auto";
    public bool ScanDeviceProbes { get; set; } = true;
    public bool ScanOptionsExpanded { get; set; } = true;
    /// <summary>Version, deren „Neues“ zuletzt gezeigt wurde (nach einem Update öffnet sich „Neues“ einmal).</summary>
    public string LastSeenVersion { get; set; }

    /// <summary>Net-Stuff-Ordner im Cloud-Laufwerk. null = noch nicht entschieden (automatisch suchen), "" = nur auf diesem Gerät.</summary>
    public string CloudFolder { get; set; }
    /// <summary>Anzeigename des Cloud-Laufwerks („OneDrive (Firma)“, „iCloud Drive“ …).</summary>
    public string CloudName { get; set; } = "";
    /// <summary>Mac/iOS (Sandbox): gespeicherte Zugriffsfreigabe für den gewählten Ordner.</summary>
    public string CloudBookmark { get; set; } = "";

    public static AppSettings Current
    {
        get
        {
            if (_current == null)
            {
                _current = LoadLocal();
                _current.ReloadShared();   // ermittelt dabei den Speicherort (CloudStorage.Dir liest _current)
            }
            return _current;
        }
    }

    private static AppSettings LoadLocal()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    [JsonIgnore]
    public SharedSettings Shared => new()
    {
        CompanyName = CompanyName, Technician = Technician, CompanyContact = CompanyContact,
        LogoFile = LogoFile, IperfServer = IperfServer,
    };

    /// <summary>Gemeinsame Einstellungen aus dem Cloud-Ordner übernehmen (falls dort vorhanden).</summary>
    public void ReloadShared()
    {
        try
        {
            var text = CloudStorage.ReadAllText(Path.Combine(CloudStorage.Dir, CloudStorage.SharedSettingsFile));
            if (text == null || JsonSerializer.Deserialize<SharedSettings>(text) is not { } sh) return;
            CompanyName = sh.CompanyName ?? "";
            Technician = sh.Technician ?? "";
            CompanyContact = sh.CompanyContact ?? "";
            LogoFile = sh.LogoFile ?? "";
            IperfServer = sh.IperfServer ?? "";
        }
        catch { }
    }

    /// <summary>Speichert die Geräteeinstellungen und die gemeinsamen im Cloud-Ordner.</summary>
    public void Save()
    {
        SaveLocal();
        try { CloudStorage.WriteAllText(Path.Combine(CloudStorage.Dir, CloudStorage.SharedSettingsFile), JsonSerializer.Serialize(Shared, Indented)); } catch { }
    }

    /// <summary>Nur die Geräteeinstellungen (settings.json im lokalen Datenordner).</summary>
    public void SaveLocal()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Indented)); } catch { }
    }

    /// <summary>Vollständiger Pfad zum Logo (liegt im gemeinsamen Ordner, damit es auf allen Geräten in den Berichten erscheint).</summary>
    [JsonIgnore]
    public string LogoPath
    {
        get
        {
            if (string.IsNullOrEmpty(LogoFile)) return "";
            if (!Path.IsPathRooted(LogoFile)) return Path.Combine(CloudStorage.Dir, LogoFile);
            // ältere Versionen: Pfad auf einem anderen Gerät – dann die Kopie im gemeinsamen Ordner nehmen
            if (File.Exists(LogoFile)) return LogoFile;
            var shared = Path.Combine(CloudStorage.Dir, Path.GetFileName(LogoFile));
            return File.Exists(shared) ? shared : LogoFile;
        }
    }

    /// <summary>Logo in den gemeinsamen Ordner kopieren und eintragen.</summary>
    public void SetLogo(string sourceFile)
    {
        var name = "logo" + Path.GetExtension(sourceFile).ToLowerInvariant();
        var target = Path.Combine(CloudStorage.Dir, name);
        if (!CloudStorage.SamePath(sourceFile, target)) File.Copy(sourceFile, target, true);
        LogoFile = name;
        Save();
    }

    /// <summary>Effektive Sprache ("de" oder "en").</summary>
    [JsonIgnore]
    public string EffectiveLanguage =>
        Language is "de" or "en" ? Language
        : System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en";
}

/// <summary>Einfacher JSON-Speicher für Listen – im gemeinsamen Ordner (Cloud), siehe <see cref="CloudStorage"/>.</summary>
public static class JsonStore
{
    public static List<T> LoadList<T>(string file)
    {
        try
        {
            var text = CloudStorage.ReadAllText(Path.Combine(CloudStorage.Dir, file));
            if (text != null) return JsonSerializer.Deserialize<List<T>>(text) ?? new();
        }
        catch { }
        return new();
    }

    public static void SaveList<T>(string file, IEnumerable<T> items)
    {
        try { CloudStorage.WriteAllText(Path.Combine(CloudStorage.Dir, file), JsonSerializer.Serialize(items.ToList(), new JsonSerializerOptions { WriteIndented = true })); } catch { }
    }
}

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
    public bool ScanRouterAllowHttp { get; set; }
    public bool ScanDeviceProbes { get; set; } = true;
    public bool ScanOptionsExpanded { get; set; } = true;
    /// <summary>Version, deren „Neues“ zuletzt gezeigt wurde (nach einem Update öffnet sich „Neues“ einmal).</summary>
    public string LastSeenVersion { get; set; }

    /// <summary>Übersicht: öffentliche IP und Provider beim Öffnen automatisch abfragen (ipify.org, ip-api.com). Standard: nur auf Knopfdruck.</summary>
    public bool AutoPublicInfo { get; set; }

    /// <summary>Überwachung beim Start von Net-Stuff automatisch beginnen.</summary>
    public bool MonitorAutoStart { get; set; }
    /// <summary>Windows: Fenster schließen lässt eine laufende Überwachung im Infobereich weiterlaufen.</summary>
    public bool MonitorTray { get; set; }

    /// <summary>Windows-Sprachsteuerung: Kennung des gewählten Mikrofons (leer = Windows-Standard) und sein Name für Hinweise.</summary>
    public string SpeechMicrophone { get; set; } = "";
    public string SpeechMicrophoneName { get; set; } = "";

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
        for (int i = 0; ; i++)
        {
            try
            {
                if (!File.Exists(FilePath)) return new AppSettings();
                if (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) is { } s) return s;
                break;
            }
            catch (JsonException) { JsonStore.SetAside(FilePath); break; }
            catch (IOException) when (i < 3) { Thread.Sleep(100); }
            catch { break; }
        }
        return JsonStore.ReadBackup<AppSettings>("settings.json") ?? new AppSettings();
    }

    [JsonIgnore]
    public SharedSettings Shared => new()
    {
        CompanyName = CompanyName, Technician = Technician, CompanyContact = CompanyContact,
        LogoFile = LogoFile, IperfServer = IperfServer,
    };

    private static string SharedPath => Path.Combine(CloudStorage.Dir, CloudStorage.SharedSettingsFile);
    private bool _sharedUnsure;   // gemeinsame Datei war beim letzten Laden nicht lesbar – vor dem Speichern erst nachsehen

    /// <summary>Gemeinsame Einstellungen aus dem Cloud-Ordner übernehmen (falls dort vorhanden).</summary>
    public void ReloadShared()
    {
        if (!TryReadShared(out var sh)) { _sharedUnsure = true; return; }
        _sharedUnsure = false;
        if (sh == null) return;
        CompanyName = sh.CompanyName ?? "";
        Technician = sh.Technician ?? "";
        CompanyContact = sh.CompanyContact ?? "";
        LogoFile = sh.LogoFile ?? "";
        IperfServer = sh.IperfServer ?? "";
    }

    /// <summary>false = gerade nicht lesbar; null = nicht vorhanden oder beschädigt (dann gesichert, es gelten die Werte dieses Geräts).</summary>
    private static bool TryReadShared(out SharedSettings shared)
    {
        shared = null;
        try
        {
            var text = CloudStorage.ReadAllText(SharedPath);
            if (text != null) shared = JsonSerializer.Deserialize<SharedSettings>(text);
            return true;
        }
        catch (JsonException) { return JsonStore.SetAside(SharedPath); }
        catch { return false; }
    }

    /// <summary>Speichert die Geräteeinstellungen und die gemeinsamen im Cloud-Ordner.</summary>
    public void Save()
    {
        SaveLocal();
        if (_sharedUnsure)
        {
            if (!TryReadShared(out var sh)) return;   // unbekannter Stand in der Cloud: nicht überschreiben
            if (sh != null)
            {
                // leere Felder dieses Geräts nicht über vorhandene Angaben schreiben
                static string Fill(string mine, string other) => string.IsNullOrEmpty(mine) ? other ?? "" : mine;
                CompanyName = Fill(CompanyName, sh.CompanyName);
                Technician = Fill(Technician, sh.Technician);
                CompanyContact = Fill(CompanyContact, sh.CompanyContact);
                LogoFile = Fill(LogoFile, sh.LogoFile);
                IperfServer = Fill(IperfServer, sh.IperfServer);
            }
            _sharedUnsure = false;
        }
        try { CloudStorage.WriteAllText(SharedPath, JsonSerializer.Serialize(Shared, Indented)); } catch { }
    }

    /// <summary>Nur die Geräteeinstellungen (settings.json im lokalen Datenordner).</summary>
    public void SaveLocal()
    {
        try
        {
            var json = JsonSerializer.Serialize(this, Indented);
            JsonStore.WriteAtomic(FilePath, json);
            JsonStore.WriteBackup("settings.json", json);
        }
        catch { }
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

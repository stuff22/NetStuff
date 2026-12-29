using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using NetStuff.Infrastructure;

namespace NetStuff.Services.Ssh;

public enum SshAuth { Password, Key }

/// <summary>Gespeicherter SSH-Host. Passwort, privater Schlüssel und Passphrase sind mit dem Tresor verschlüsselt.</summary>
public class SshHost
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Gruppe, Untergruppen mit „/“ (z. B. „Kunde A/Standort Wien“).</summary>
    public string Group { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    public SshAuth Auth { get; set; } = SshAuth.Password;
    /// <summary>Verschlüsselt (SshVault), leer = beim Verbinden fragen.</summary>
    public string Password { get; set; } = "";
    /// <summary>Privater Schlüssel (OpenSSH/PEM/PuTTY-Text), verschlüsselt.</summary>
    public string PrivateKey { get; set; } = "";
    public string KeyPassphrase { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Befehl nach dem Anmelden (z. B. „cd /var/www“), optional.</summary>
    public string StartCommand { get; set; } = "";
    public DateTime Modified { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsed { get; set; }

    [JsonIgnore] public string Display => string.IsNullOrWhiteSpace(Name) ? Address : Name;
    [JsonIgnore] public string Address => (string.IsNullOrEmpty(User) ? "" : User + "@") + Host + (Port is 22 or 0 ? "" : ":" + Port);
    [JsonIgnore] public bool HasSecret => Auth == SshAuth.Password ? !string.IsNullOrEmpty(Password) : !string.IsNullOrEmpty(PrivateKey);
    [JsonIgnore] public string AuthText => Auth == SshAuth.Key ? L.T("Schlüssel") : HasSecret ? L.T("Passwort (gespeichert)") : L.T("Passwort (fragen)");
    public override string ToString() => Display;

    public SshHost Clone() => (SshHost)MemberwiseClone();
}

/// <summary>Bekannter Host-Schlüssel (wie ~/.ssh/known_hosts) – schützt vor untergeschobenen Servern.</summary>
public class SshKnownHost
{
    public string Host { get; set; }
    public int Port { get; set; }
    public string KeyType { get; set; }
    public string Fingerprint { get; set; }   // SHA256, Base64 wie bei OpenSSH
    public DateTime Added { get; set; } = DateTime.UtcNow;
}

/// <summary>Hosts und bekannte Host-Schlüssel – im gemeinsamen Cloud-Ordner, also auf allen Geräten gleich.</summary>
public static class SshStore
{
    internal const string HostsFile = "ssh-hosts.json";
    internal const string KnownHostsFile = "ssh-known-hosts.json";

    public static ObservableCollection<SshHost> Hosts { get; } = new(Clean(JsonStore.LoadList<SshHost>(HostsFile)));

    public static event EventHandler Changed;

    private static List<SshHost> Clean(List<SshHost> hosts) =>
        hosts.Where(h => !string.IsNullOrEmpty(h.Id))
            // nach dem Zusammenführen zweier Geräte kann ein Host doppelt vorkommen – der zuletzt geänderte gilt
            .GroupBy(h => h.Id).Select(g => g.OrderByDescending(h => h.Modified).First())
            .OrderBy(h => h.Group, StringComparer.CurrentCultureIgnoreCase).ThenBy(h => h.Display, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>Neu laden (Änderungen anderer Geräte, Wechsel des Speicherorts) – im UI-Thread aufrufen.</summary>
    public static void Reload()
    {
        if (!JsonStore.TryLoadList<SshHost>(HostsFile, out var loaded)) return;   // gerade nicht lesbar: Stand behalten
        var list = Clean(loaded);
        Hosts.Clear();
        foreach (var h in list) Hosts.Add(h);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Gespeicherter Host mit genau diesem Namen oder dieser Adresse (für die Schnellverbindung) – sonst null.</summary>
    public static SshHost Find(string text) =>
        Hosts.FirstOrDefault(h => h.Display.Equals(text, StringComparison.OrdinalIgnoreCase)) ?? Hosts.FirstOrDefault(h => h.Address.Equals(text, StringComparison.OrdinalIgnoreCase));

    public static void Save() => JsonStore.SaveList(HostsFile, Hosts);

    public static void AddOrUpdate(SshHost host)
    {
        host.Modified = DateTime.UtcNow;
        int i = Hosts.ToList().FindIndex(h => h.Id == host.Id);
        if (i >= 0) Hosts[i] = host; else Hosts.Add(host);
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void Remove(SshHost host)
    {
        var h = Hosts.FirstOrDefault(x => x.Id == host.Id);
        if (h != null) Hosts.Remove(h);
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void MarkUsed(SshHost host)
    {
        var h = Hosts.FirstOrDefault(x => x.Id == host.Id);
        if (h == null) return;
        h.LastUsed = DateTime.UtcNow;
        Save();
    }

    /// <summary>Alle Gruppen (auch übergeordnete von „A/B“), sortiert.</summary>
    public static List<string> Groups()
    {
        var set = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var h in Hosts)
        {
            var g = (h.Group ?? "").Trim('/', ' ');
            while (!string.IsNullOrEmpty(g))
            {
                set.Add(g);
                int i = g.LastIndexOf('/');
                g = i > 0 ? g[..i] : "";
            }
        }
        return set.ToList();
    }

    /* ------------------------------------------------------------------ bekannte Host-Schlüssel */

    public enum HostKeyStatus { Known, New, Changed }

    public static (HostKeyStatus Status, SshKnownHost Previous) CheckHostKey(string host, int port, string keyType, string fingerprint)
    {
        var known = JsonStore.LoadList<SshKnownHost>(KnownHostsFile);
        var same = known.Where(k => string.Equals(k.Host, host, StringComparison.OrdinalIgnoreCase) && k.Port == port).ToList();
        if (same.Any(k => k.Fingerprint == fingerprint)) return (HostKeyStatus.Known, null);
        // anderer Schlüsseltyp (z. B. erst RSA, jetzt Ed25519) ist kein Angriff, aber neu
        var conflict = same.FirstOrDefault(k => k.KeyType == keyType);
        return conflict != null ? (HostKeyStatus.Changed, conflict) : (HostKeyStatus.New, null);
    }

    public static void TrustHostKey(string host, int port, string keyType, string fingerprint)
    {
        var known = JsonStore.LoadList<SshKnownHost>(KnownHostsFile);
        known.RemoveAll(k => string.Equals(k.Host, host, StringComparison.OrdinalIgnoreCase) && k.Port == port && k.KeyType == keyType);
        known.Add(new SshKnownHost { Host = host, Port = port, KeyType = keyType, Fingerprint = fingerprint });
        JsonStore.SaveList(KnownHostsFile, known);
    }
}

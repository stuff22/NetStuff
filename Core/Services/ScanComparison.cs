using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>Ein Gerät, wie es beim letzten Scan gesehen wurde.</summary>
public class SeenDevice
{
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Type { get; set; } = "";
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public List<int> Ports { get; set; } = new();
    /// <summary>Gesetzt, wenn das Gerät beim letzten Scan fehlte (z. B. schlafendes Handy): dann zuletzt gesehen.</summary>
    public DateTime? LastSeen { get; set; }
}

/// <summary>Gespeicherter Scan eines Netzes.</summary>
public class SeenNetwork
{
    public DateTime Time { get; set; }
    public bool PortsChecked { get; set; }
    public List<SeenDevice> Devices { get; set; } = new();
}

/// <summary>Unterschiede zum letzten Scan. <see cref="Previous"/> = null: erster Scan dieses Netzes.</summary>
public sealed record ScanDiff(DateTime? Previous, int Added, int Returned, int Changed, List<ScanHost> Missing)
{
    /// <summary>Bekannte Geräte, die diesmal nicht da waren – werden weiter gemerkt, damit sie bei der Rückkehr nicht als neu gelten.</summary>
    internal List<SeenDevice> Absent { get; init; } = new();

    public string Summary => Previous is not { } p ? L.T("Erster Scan dieses Netzes – der nächste zeigt Änderungen")
        : Added + Returned + Changed + Missing.Count == 0 ? L.F("Keine Änderungen seit {0}", p.ToString("dd.MM.yyyy HH:mm"))
        : L.F("Seit {0}: {1} neu, {2} fehlend, {3} wieder da, {4} geändert", p.ToString("dd.MM.yyyy HH:mm"), Added, Missing.Count, Returned, Changed);
}

/// <summary>
/// Vergleicht einen Netzwerkscan mit dem vorigen desselben Netzes. Gespeichert wird nur auf diesem Gerät (nicht in der Cloud), je Netz der letzte Scan und die davor gesehenen Geräte.
/// Viele Kundennetze heißen 192.168.1.0/24 – unterschieden werden sie an der MAC-Adresse des Gateways.
/// </summary>
public static class ScanComparison
{
    private const int MaxNetworks = 100, MaxAbsent = 500, KeepDays = 180;
    private static string Dir => Path.Combine(Platform.DataDir, "scans");

    /// <summary>
    /// Vergleichen, <see cref="ScanHost.Change"/> setzen und den neuen Stand speichern – nur nach einem vollständigen Scan aufrufen.
    /// </summary>
    public static ScanDiff CompareAndSave(IReadOnlyList<IPAddress> range, IReadOnlyList<ScanHost> hosts, bool portsChecked)
    {
        if (range.Count < 2) return null;   // einzelne Adresse: kein Netz
        // Nichts gefunden heißt fast immer: kein Netz (WLAN getrennt). Den letzten Stand nicht damit überschreiben.
        if (!hosts.Any(h => !h.IsSelf)) return null;
        var gateway = hosts.FirstOrDefault(h => h.IsGateway)?.Mac ?? "";
        var file = Path.Combine(Dir, Key(range, gateway) + ".json");
        var old = Load(file);
        var diff = Compare(old, hosts, portsChecked, sameNetwork: gateway != "");
        Save(file, new SeenNetwork { Time = DateTime.Now, PortsChecked = portsChecked, Devices = hosts.Select(ToSeen).Concat(diff.Absent).ToList() });
        return diff;
    }

    /// <param name="sameNetwork">false: Gateway unbekannt – dann nur vergleichen, wenn mindestens ein Gerät wiedererkannt wird</param>
    internal static ScanDiff Compare(SeenNetwork old, IReadOnlyList<ScanHost> hosts, bool portsChecked, bool sameNetwork)
    {
        foreach (var h in hosts) h.Change = "";
        if (old == null || (!sameNetwork && !hosts.Any(h => !h.IsSelf && old.Devices.Any(d => SameIdentity(d, h)))))
            return new ScanDiff(null, 0, 0, 0, new());

        var open = old.Devices.OrderBy(d => d.LastSeen != null).ToList();   // zuletzt anwesende zuerst
        var match = new Dictionary<ScanHost, SeenDevice>();
        // Von eindeutig zu ungenau: MAC und IP, nur MAC (neue IP), nur IP (wenn eine Seite keine MAC kennt)
        void Pass(Func<SeenDevice, ScanHost, bool> same)
        {
            foreach (var h in hosts)
            {
                if (match.ContainsKey(h)) continue;
                var d = open.FirstOrDefault(x => same(x, h));
                if (d == null) continue;
                match[h] = d;
                open.Remove(d);
            }
        }
        Pass((d, h) => SameMac(d, h) && d.Ip == h.Ip);
        Pass(SameMac);
        Pass((d, h) => d.Ip == h.Ip && (d.LastSeen == null ? d.Mac == "" || h.Mac == "" : h.Mac == ""));   // abwesend ohne MAC, jetzt eine MAC: könnte ein fremdes Gerät sein

        int added = 0, returned = 0, changed = 0;
        foreach (var h in hosts)
        {
            if (!match.TryGetValue(h, out var d)) { h.Change = L.T("neu"); added++; continue; }
            var notes = new List<string>();
            if (d.Ip != h.Ip) notes.Add(L.F("vorher {0}", d.Ip));
            if (d.Hostname != "" && h.Hostname != "" && !d.Hostname.Equals(h.Hostname, StringComparison.OrdinalIgnoreCase)) notes.Add(L.F("hieß {0}", d.Hostname));
            if (portsChecked && old.PortsChecked && (d.LastSeen == null || d.Ports.Count > 0) && h.OpenPorts.Except(d.Ports).ToList() is { Count: > 0 } ports) notes.Add(L.F("Port neu offen: {0}", string.Join(", ", ports)));
            if (d.LastSeen is { } seen) { notes.Insert(0, L.F("wieder da ({0})", seen.ToString("dd.MM."))); returned++; }
            else if (notes.Count > 0) changed++;
            h.Change = string.Join(" · ", notes);
        }
        // Nur melden, was seit dem letzten Scan verschwunden ist – nicht jedes Mal alle je gesehenen Geräte
        var missing = open.Where(d => d.LastSeen == null && IPAddress.TryParse(d.Ip, out _)).Select(d => new ScanHost
        {
            Address = IPAddress.Parse(d.Ip), Mac = d.Mac, Hostname = d.Hostname, Vendor = d.Vendor, Type = d.Type, Model = d.Model, Serial = d.Serial, Change = L.T("fehlt"),
        }).ToList();
        foreach (var d in open) d.LastSeen ??= old.Time;
        return new ScanDiff(old.Time, added, returned, changed, missing)
        {
            Absent = open.Where(d => d.LastSeen > DateTime.Now.AddDays(-KeepDays)).OrderByDescending(d => d.LastSeen).Take(MaxAbsent).ToList(),
        };
    }

    private static bool SameMac(SeenDevice d, ScanHost h) => d.Mac != "" && d.Mac.Equals(h.Mac, StringComparison.OrdinalIgnoreCase);

    private static bool SameIdentity(SeenDevice d, ScanHost h) =>
        SameMac(d, h) || (d.Serial != "" && d.Serial == h.Serial) || (d.Hostname != "" && d.Ip == h.Ip && d.Hostname.Equals(h.Hostname, StringComparison.OrdinalIgnoreCase));

    private static SeenDevice ToSeen(ScanHost h) => new()
    {
        Ip = h.Ip, Mac = h.Mac, Hostname = h.Hostname, Vendor = h.Vendor, Type = h.Type, Model = h.Model, Serial = h.Serial, Ports = h.OpenPorts.ToList(),
    };

    private static string Key(IReadOnlyList<IPAddress> range, string gatewayMac) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{range[0]}-{range[^1]}-{range.Count}-{gatewayMac.ToUpperInvariant()}")))[..16].ToLowerInvariant();

    private static SeenNetwork Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<SeenNetwork>(File.ReadAllText(file)) : null; }
        catch { return null; }   // beschädigt: wie ein erster Scan
    }

    private static void Save(string file, SeenNetwork network)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(network));
            File.Move(temp, file, true);
            foreach (var f in new DirectoryInfo(Dir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxNetworks)) f.Delete();
        }
        catch { }   // Vergleich ist Zusatznutzen – der Scan selbst darf daran nicht scheitern
    }
}

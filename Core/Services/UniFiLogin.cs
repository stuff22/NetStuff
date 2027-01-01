using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>
/// Gespeicherte Anmeldung an einer UniFi-Konsole. Sie liegt nur im geschützten Speicher des Geräts (Windows: DPAPI), nie in
/// settings.json oder im Cloud-Ordner, und ist an das Zertifikat der Konsole gebunden: Antwortet unter derselben Adresse
/// ein anderes Gerät (fremdes WLAN mit gleichem Adressbereich), wird der Schlüssel nicht gesendet.
/// </summary>
/// <param name="Address">IP-Adresse oder Name der Konsole</param>
/// <param name="User">Benutzer des lokalen Kontos; leer = <paramref name="Secret"/> ist ein API-Schlüssel</param>
/// <param name="CertSha256">Fingerabdruck des Zertifikats bei der erfolgreichen Anmeldung</param>
public sealed record UniFiLogin(string Address, string User, string Secret, string CertSha256)
{
    private const string SecretName = "unifi";
    private static Ssh.ISecretStore Store => Ssh.SshVault.DeviceStore;

    /// <summary>Gibt es auf diesem System einen geschützten Speicher?</summary>
    public static bool CanStore => Store != null;

    /// <summary>Gespeicherte Anmeldung oder null (keine vorhanden oder nicht lesbar, z. B. anderes Windows-Konto).</summary>
    public static UniFiLogin Load()
    {
        try
        {
            return Store?.Load(SecretName) is { } data && JsonSerializer.Deserialize<UniFiLogin>(data) is { Address.Length: > 0, Secret.Length: > 0, CertSha256.Length: > 0 } l ? l : null;
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void Save()
    {
        if (Store == null) throw new InvalidOperationException(L.T("Auf diesem System gibt es keinen geschützten Speicher für die Anmeldung."));
        Store.Save(SecretName, JsonSerializer.SerializeToUtf8Bytes(this));
    }

    public static void Delete() => Store?.Delete(SecretName);

    /// <summary>
    /// Meldet sich an und liefert bei Erfolg die Anmeldung samt Zertifikat-Fingerabdruck (noch nicht gespeichert), sonst null.
    /// Bleibt <paramref name="secret"/> leer, gilt das gespeicherte Geheimnis – aber nur für dieselbe Konsole mit demselben Zertifikat.
    /// </summary>
    /// <param name="webBase">Basis-URL (nur für den Selbsttest)</param>
    public static async Task<(UniFiLogin Login, string Message)> TestAsync(string address, string user, string secret, CancellationToken ct, string webBase = null)
    {
        address = (address ?? "").Trim();
        user = (user ?? "").Trim();
        secret = (secret ?? "").Trim();
        if (address == "") address = NetUtil.ActiveIPv4().Select(l => l.Gateway).FirstOrDefault(g => g != null)?.ToString() ?? "";
        if (address == "") return (null, L.T("Kein Gateway gefunden – bitte die Adresse der UniFi-Konsole eintragen."));

        var pin = "";
        if (secret == "")
        {
            var saved = Load();
            if (saved == null || !saved.Address.Equals(address, StringComparison.OrdinalIgnoreCase) || saved.User != user)
                return (null, user == "" ? L.T("Bitte den API-Schlüssel eintragen.") : L.T("Bitte das Kennwort eintragen."));
            (secret, pin) = (saved.Secret, saved.CertSha256);
        }

        var ip = await ResolveAsync(address, ct);
        if (ip == null) return (null, L.F("UniFi-Konsole „{0}“ nicht gefunden.", address));
        var r = await RouterHosts.QueryAsync(ip, user, secret, "", ct, kind: RouterKind.UniFi, webBase: webBase, certPin: pin);
        return r.LoggedIn && r.CertSha256 != "" ? (new UniFiLogin(address, user, secret, r.CertSha256), r.Summary) : (null, r.Summary);
    }

    /// <summary>Trägt die Anmeldung in die Scan-Einstellungen ein. false = Name der Konsole ist gerade nicht auflösbar.</summary>
    public async Task<bool> ApplyAsync(NetScanSettings s, CancellationToken ct)
    {
        var ip = await ResolveAsync(Address, ct);
        if (ip == null) return false;
        s.QueryRouter = true;
        s.RouterKind = RouterKind.UniFi;
        s.Router = ip.ToString();
        s.RouterUser = User;
        s.RouterPassword = Secret;
        s.RouterCertSha256 = CertSha256;
        return true;
    }

    private static async Task<IPAddress> ResolveAsync(string address, CancellationToken ct)
    {
        if (IPAddress.TryParse(address, out var ip)) return ip;
        try { return (await Dns.GetHostAddressesAsync(address, AddressFamily.InterNetwork, ct)).FirstOrDefault(); }
        catch (Exception ex) when (ex is SocketException or ArgumentException) { return null; }
    }
}

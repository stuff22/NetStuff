using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NetStuff.Infrastructure;

namespace NetStuff.Services.Ssh;

/// <summary>Gerätegebundener Geheimnisspeicher (Windows: DPAPI; macOS/iOS: Schlüsselbund). Optional.</summary>
public interface ISecretStore
{
    byte[] Load(string name);
    void Save(string name, byte[] data);
    void Delete(string name);
}

/// <summary>
/// Tresor für SSH-Passwörter und private Schlüssel. Er liegt verschlüsselt im Cloud-Ordner und ist damit auf allen
/// Geräten derselbe; entsperrt wird er mit einem Master-Passwort, das nirgends gespeichert wird.
/// Schlüssel: PBKDF2-SHA256 (600 000 Runden) → 64 Byte (AES-256 + HMAC-SHA256). Jedes Geheimnis: AES-256-CBC mit
/// zufälligem IV, danach HMAC über Version, IV und Chiffrat (Encrypt-then-MAC) – überall in .NET verfügbar, auch auf iOS.
/// Auf Wunsch merkt sich ein Gerät den abgeleiteten Schlüssel geschützt im Betriebssystem (<see cref="ISecretStore"/>).
/// </summary>
public static class SshVault
{
    private const string FileName = "ssh-vault.json";
    private const string Prefix = "v1:";
    private const string CheckText = "net-stuff-vault-check";
    private const string DeviceSecretName = "ssh-vault-key";
    public const int Iterations = 600_000;

    private sealed class VaultFile
    {
        public int Version { get; set; } = 1;
        public string Id { get; set; }
        public string Salt { get; set; }
        public int Iterations { get; set; }
        public string Check { get; set; }
    }

    private static byte[] _key;   // 32 Byte AES + 32 Byte HMAC; nur im Arbeitsspeicher

    /// <summary>Geräteseitiger Speicher für „auf diesem Gerät merken“ (null = nicht verfügbar).</summary>
    public static ISecretStore DeviceStore { get; set; }

    public static event EventHandler StateChanged;

    private static string FilePath => Path.Combine(CloudStorage.Dir, FileName);

    public static bool Exists => CloudStorage.Exists(FilePath);
    public static bool IsUnlocked => _key != null;
    public static bool CanRemember => DeviceStore != null;

    private static VaultFile Load()
    {
        var text = CloudStorage.ReadAllText(FilePath);
        return text == null ? null : JsonSerializer.Deserialize<VaultFile>(text);
    }

    /// <summary>Neuen Tresor anlegen (erstes gespeichertes Passwort).</summary>
    public static void Create(string password, bool remember)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 8) throw new ArgumentException(L.T("Das Master-Passwort muss mindestens 8 Zeichen haben."));
        if (Exists) throw new InvalidOperationException(L.T("Es gibt bereits einen Tresor."));
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Derive(password, salt, Iterations);
        var file = new VaultFile
        {
            Id = Guid.NewGuid().ToString("N"),
            Salt = Convert.ToBase64String(salt),
            Iterations = Iterations,
            Check = Encrypt(CheckText, key),
        };
        CloudStorage.WriteAllText(FilePath, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
        SetKey(key, file.Id, remember);
    }

    /// <summary>Mit dem Master-Passwort entsperren; false = falsches Passwort.</summary>
    public static bool Unlock(string password, bool remember)
    {
        var file = Load() ?? throw new InvalidOperationException(L.T("Es gibt noch keinen Tresor."));
        var key = Derive(password ?? "", Convert.FromBase64String(file.Salt), file.Iterations);
        if (TryDecrypt(file.Check, key) != CheckText) return false;
        SetKey(key, file.Id, remember);
        return true;
    }

    /// <summary>Mit dem auf diesem Gerät gemerkten Schlüssel entsperren (ohne Passwort).</summary>
    public static bool TryUnlockFromDevice()
    {
        if (IsUnlocked) return true;
        if (DeviceStore == null || !Exists) return false;
        try
        {
            var file = Load();
            var stored = DeviceStore.Load(DeviceSecretName);
            if (file == null || stored == null || stored.Length < 65) return false;
            // gemerkt: 32 Byte Tresor-Id (Hash) + 64 Byte Schlüssel – passt nur zu genau diesem Tresor
            var idHash = SHA256.HashData(Encoding.UTF8.GetBytes(file.Id));
            if (!CryptographicOperations.FixedTimeEquals(stored.AsSpan(0, 32), idHash)) return false;
            var key = stored[32..];
            if (TryDecrypt(file.Check, key) != CheckText) return false;
            _key = key;
            StateChanged?.Invoke(null, EventArgs.Empty);
            return true;
        }
        catch { return false; }
    }

    private static void SetKey(byte[] key, string id, bool remember)
    {
        _key = key;
        try
        {
            if (remember && DeviceStore != null)
                DeviceStore.Save(DeviceSecretName, SHA256.HashData(Encoding.UTF8.GetBytes(id)).Concat(key).ToArray());
            else DeviceStore?.Delete(DeviceSecretName);
        }
        catch { }
        StateChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Sperren und den gemerkten Schlüssel auf diesem Gerät löschen.</summary>
    public static void Lock(bool forget = false)
    {
        if (_key != null) CryptographicOperations.ZeroMemory(_key);
        _key = null;
        if (forget) try { DeviceStore?.Delete(DeviceSecretName); } catch { }
        StateChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Master-Passwort ändern: alle Geheimnisse neu verschlüsseln.</summary>
    public static void ChangePassword(string oldPassword, string newPassword, IList<SshHost> hosts, bool remember)
    {
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 8) throw new ArgumentException(L.T("Das Master-Passwort muss mindestens 8 Zeichen haben."));
        var file = Load() ?? throw new InvalidOperationException(L.T("Es gibt noch keinen Tresor."));
        var oldKey = Derive(oldPassword ?? "", Convert.FromBase64String(file.Salt), file.Iterations);
        if (TryDecrypt(file.Check, oldKey) != CheckText) throw new CryptographicException(L.T("Das bisherige Master-Passwort ist falsch."));
        var salt = RandomNumberGenerator.GetBytes(16);
        var newKey = Derive(newPassword, salt, Iterations);
        string Re(string enc) => string.IsNullOrEmpty(enc) ? enc : Encrypt(TryDecrypt(enc, oldKey) ?? throw new CryptographicException("Geheimnis nicht lesbar"), newKey);
        foreach (var h in hosts)
        {
            h.Password = Re(h.Password);
            h.PrivateKey = Re(h.PrivateKey);
            h.KeyPassphrase = Re(h.KeyPassphrase);
        }
        file.Salt = Convert.ToBase64String(salt);
        file.Iterations = Iterations;
        file.Check = Encrypt(CheckText, newKey);
        file.Id = Guid.NewGuid().ToString("N");
        CloudStorage.WriteAllText(FilePath, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
        SetKey(newKey, file.Id, remember);
    }

    /* ------------------------------------------------------------------ Ver-/Entschlüsseln */

    public static string Protect(string plain) =>
        string.IsNullOrEmpty(plain) ? "" : Encrypt(plain, _key ?? throw new InvalidOperationException(L.T("Der Tresor ist gesperrt.")));

    public static string Unprotect(string encrypted)
    {
        if (string.IsNullOrEmpty(encrypted)) return "";
        if (_key == null) throw new InvalidOperationException(L.T("Der Tresor ist gesperrt."));
        return TryDecrypt(encrypted, _key) ?? throw new CryptographicException(L.T("Gespeichertes Geheimnis ist beschädigt oder gehört zu einem anderen Tresor."));
    }

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 64);

    internal static string Encrypt(string plain, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key[..32];
        aes.GenerateIV();
        var cipher = aes.EncryptCbc(Encoding.UTF8.GetBytes(plain), aes.IV);
        var data = new byte[16 + cipher.Length + 32];
        aes.IV.CopyTo(data, 0);
        cipher.CopyTo(data, 16);
        var mac = Mac(key, data.AsSpan(0, 16 + cipher.Length));
        mac.CopyTo(data, 16 + cipher.Length);
        return Prefix + Convert.ToBase64String(data);
    }

    internal static string TryDecrypt(string encrypted, byte[] key)
    {
        try
        {
            if (encrypted == null || !encrypted.StartsWith(Prefix)) return null;
            var data = Convert.FromBase64String(encrypted[Prefix.Length..]);
            if (data.Length < 16 + 16 + 32) return null;
            int len = data.Length - 32;
            var expected = Mac(key, data.AsSpan(0, len));
            if (!CryptographicOperations.FixedTimeEquals(expected, data.AsSpan(len))) return null;
            using var aes = Aes.Create();
            aes.Key = key[..32];
            return Encoding.UTF8.GetString(aes.DecryptCbc(data.AsSpan(16, len - 16), data.AsSpan(0, 16)));
        }
        catch { return null; }
    }

    private static byte[] Mac(byte[] key, ReadOnlySpan<byte> data)
    {
        // Version mit hineinrechnen, damit ein Format v2 nie als v1 durchgeht
        var buf = new byte[data.Length + Prefix.Length];
        Encoding.ASCII.GetBytes(Prefix).CopyTo(buf, 0);
        data.CopyTo(buf.AsSpan(Prefix.Length));
        return HMACSHA256.HashData(key.AsSpan(32, 32), buf);
    }
}

using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using NetStuff.Services;

namespace NetStuff.Platforms.Windows;

/// <summary>Registriert die Windows-Umsetzungen der Plattformdienste.</summary>
public static class WindowsPlatform
{
    public static void Register()
    {
        Platform.Notifier = new ToastNotifier();
        Platform.Arp = new SendArpResolver();
        Platform.Lldp = new PktmonLldpSource();
        Platform.Wlan = new WindowsWlanScanner();
        Platform.Speech = new WindowsSpeechRecognizer();
        Services.Ssh.SshVault.DeviceStore = new DpapiSecretStore();
    }
}

/// <summary>
/// „Auf diesem Gerät merken“ für den SSH-Tresor: Windows-Datenschutz (DPAPI, an das Windows-Konto gebunden),
/// Datei im lokalen Datenordner – wird nie in die Cloud kopiert.
/// </summary>
public sealed class DpapiSecretStore : Services.Ssh.ISecretStore
{
    private static readonly byte[] Entropy = System.Text.Encoding.UTF8.GetBytes("Net-Stuff SSH-Tresor");

    private static string PathOf(string name) => System.IO.Path.Combine(Platform.DataDir, "secrets", name + ".bin");

    public byte[] Load(string name)
    {
        var p = PathOf(name);
        if (!System.IO.File.Exists(p)) return null;
        return System.Security.Cryptography.ProtectedData.Unprotect(System.IO.File.ReadAllBytes(p), Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser);
    }

    public void Save(string name, byte[] data)
    {
        var p = PathOf(name);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
        System.IO.File.WriteAllBytes(p, System.Security.Cryptography.ProtectedData.Protect(data, Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));
    }

    public void Delete(string name)
    {
        try { System.IO.File.Delete(PathOf(name)); } catch { }
    }
}

/// <summary>Windows-Benachrichtigungen (Toasts).</summary>
public sealed class ToastNotifier : INotifier
{
    public void Show(string title, string message)
    {
        new CommunityToolkit.WinUI.Notifications.ToastContentBuilder()
            .AddText(title)
            .AddText(message)
            .Show();
    }
}

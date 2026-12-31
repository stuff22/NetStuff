using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>Ein aktiver VPN-/Tunnel-Adapter des Geräts.</summary>
public sealed record TunnelInfo(string Name, string Description, string Kind, bool HasDefaultRoute);

/// <summary>Ein Abschnitt der Datenschutz-Prüfung (eine Karte in der Oberfläche).</summary>
public sealed class PrivacySection
{
    public PrivacySection(string title) => Title = title;
    public string Title { get; }
    public List<CheckItem> Items { get; } = new();
}

/// <summary>Ergebnis der Datenschutz-Prüfung.</summary>
public sealed class PrivacyResult
{
    public bool TunnelActive { get; set; }
    public List<TunnelInfo> Tunnels { get; } = new();
    public string Summary { get; set; } = "";
    public Level Level { get; set; } = Level.Info;
    public List<PrivacySection> Sections { get; } = new();
}

/// <summary>
/// VPN- und Datenschutz-Status dieses Geräts: aktive Tunnel (lokal, ohne Netzabfrage), nach außen sichtbare
/// IP/Provider/Standort, DNS-Auflösung und einfache Lecktests. Fragt externe Dienste nur auf Wunsch ab
/// (ipify.org, ip-api.com, Googles öffentlicher Resolver für den DNS-Lecktest).
/// </summary>
public static class PrivacyStatus
{
    // IPv6-Übergangstechniken sind keine VPNs, auch wenn Windows sie als Tunnel führt.
    private static readonly string[] NotVpn = { "isatap", "teredo", "6to4", "ip-https", "ip_https" };

    // Marke/Protokoll am Adapternamen erkennen (Reihenfolge: speziell vor allgemein).
    private static readonly (string[] Keys, string Kind)[] Brands =
    {
        (new[] { "mullvad" }, "Mullvad"),
        (new[] { "proton" }, "Proton VPN"),
        (new[] { "nordlynx", "nordvpn" }, "NordVPN"),
        (new[] { "expressvpn" }, "ExpressVPN"),
        (new[] { "surfshark" }, "Surfshark"),
        (new[] { "cyberghost" }, "CyberGhost"),
        (new[] { "private internet access" }, "Private Internet Access"),
        (new[] { "tailscale" }, "Tailscale"),
        (new[] { "zerotier" }, "ZeroTier"),
        (new[] { "cloudflare warp", "cloudflarewarp" }, "Cloudflare WARP"),
        (new[] { "anyconnect", "cisco secure client" }, "Cisco AnyConnect"),
        (new[] { "forticlient", "fortissl", "fortinet" }, "FortiClient"),
        (new[] { "globalprotect", "pangp" }, "GlobalProtect"),
        (new[] { "netextender", "sonicwall" }, "SonicWall"),
        (new[] { "pulse", "ivanti" }, "Ivanti / Pulse Secure"),
        (new[] { "sophos" }, "Sophos"),
        (new[] { "softether" }, "SoftEther"),
        (new[] { "zscaler" }, "Zscaler"),
        (new[] { "wireguard", "wintun" }, "WireGuard"),
        (new[] { "openvpn", "tap-windows", "tap-win", "ovpn", "tunnelblick" }, "OpenVPN"),
        (new[] { "wan miniport", "pptp", "l2tp", "ikev2", "sstp", "agile vpn" }, "Windows-VPN (PPTP/L2TP/IKEv2/SSTP)"),
        (new[] { "utun", "ppp", "tun", "tap" }, "VPN/Tunnel"),
    };

    /// <summary>Aktive Tunnel-/VPN-Adapter – nur lokal, ohne Netzwerkabfrage.</summary>
    public static List<TunnelInfo> ActiveTunnels()
    {
        var list = new List<TunnelInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var text = (nic.Name + " " + nic.Description).ToLowerInvariant();
            if (NotVpn.Any(text.Contains)) continue;

            var kind = MatchKind(text);
            var byType = nic.NetworkInterfaceType is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp;
            if (kind == null && !byType) continue;

            // Adapter muss eine eigene IP tragen (sonst nur vorhanden, aber nicht verbunden).
            bool hasAddr = false, hasRoute = false;
            try
            {
                var p = nic.GetIPProperties();
                hasAddr = p.UnicastAddresses.Any(u =>
                    u.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
                    && !u.Address.ToString().StartsWith("169.254.") && !u.Address.ToString().StartsWith("fe80"));
                hasRoute = p.GatewayAddresses.Any(g => g.Address.ToString() is not ("0.0.0.0" or "::"));
            }
            catch { }
            if (!hasAddr) continue;

            list.Add(new TunnelInfo(nic.Name, nic.Description,
                kind ?? (nic.NetworkInterfaceType == NetworkInterfaceType.Ppp ? "PPP / VPN" : "Tunnel"), hasRoute));
        }
        return list;
    }

    private static string MatchKind(string text)
    {
        foreach (var (keys, kind) in Brands)
            if (keys.Any(text.Contains)) return kind;
        return null;
    }

    /// <summary>
    /// Vollständige Prüfung inkl. externer Abfragen (nur auf Wunsch aufrufen):
    /// nach außen sichtbare IP/Provider/Standort, DNS-Auflösung und Lecktests.
    /// </summary>
    public static async Task<PrivacyResult> CheckAsync(CancellationToken ct = default)
    {
        var r = new PrivacyResult();
        r.Tunnels.AddRange(ActiveTunnels());
        r.TunnelActive = r.Tunnels.Count > 0;

        // 1) VPN-Verbindung ------------------------------------------------
        var vpn = new PrivacySection("VPN-Verbindung");
        if (r.TunnelActive)
        {
            foreach (var t in r.Tunnels)
                vpn.Items.Add(new CheckItem(t.Kind,
                    t.Description + (t.HasDefaultRoute ? "" : L.T("  (ohne Standardroute – evtl. nur Teil-Tunnel)")), Level.Ok));
        }
        else
        {
            vpn.Items.Add(new CheckItem("VPN",
                "Kein VPN-Tunnel aktiv – Ihr Internetverkehr läuft unverschleiert über Ihren Anbieter.", Level.Info));
        }
        r.Sections.Add(vpn);

        // 2) Nach außen sichtbar ------------------------------------------
        var exit = new PrivacySection("Nach außen sichtbar");
        string v4 = await SafeGetAsync("https://api.ipify.org", ct);
        string v6 = await SafeGetAsync("https://api6.ipify.org", ct);
        GeoInfo exitGeo = null;
        try { exitGeo = await GeoIpService.SelfAsync(ct); } catch { }

        exit.Items.Add(new CheckItem("Öffentliche IPv4", v4 ?? "nicht ermittelbar", v4 != null ? Level.Ok : Level.Warn));
        exit.Items.Add(new CheckItem("Öffentliche IPv6", v6 ?? "keine IPv6-Konnektivität", v6 != null ? Level.Ok : Level.Info));
        if (exitGeo?.Ok == true)
        {
            exit.Items.Add(new CheckItem("Provider", exitGeo.Isp));
            exit.Items.Add(new CheckItem("Standort (ungefähr)", exitGeo.Location));
            if (!string.IsNullOrEmpty(exitGeo.As)) exit.Items.Add(new CheckItem("AS", exitGeo.As));
        }
        r.Sections.Add(exit);

        // 3) DNS-Auflösung -------------------------------------------------
        var dns = new PrivacySection("DNS-Auflösung");
        var configured = ConfiguredDnsServers();
        if (configured.Count > 0)
            dns.Items.Add(new CheckItem("Eingestellte DNS-Server", string.Join(", ", configured)));

        GeoInfo resolverGeo = null;
        string resolverIp = await ResolverExitIpAsync(ct);
        if (resolverIp != null && IPAddress.TryParse(resolverIp, out var rip))
        {
            try { (await GeoIpService.LookupAsync(new[] { rip }, ct)).TryGetValue(resolverIp, out resolverGeo); } catch { }
            var where = resolverGeo?.Ok == true ? $"{resolverIp} ({resolverGeo.Isp}, {resolverGeo.Country})" : resolverIp;
            dns.Items.Add(new CheckItem("DNS-Anfragen verlassen das Gerät über", where));
        }
        else
        {
            dns.Items.Add(new CheckItem("DNS-Austrittspunkt", "nicht ermittelbar (Google-Resolver-Test nicht erreichbar)", Level.Info));
        }
        r.Sections.Add(dns);

        // 4) Lecktests -----------------------------------------------------
        var leaks = new PrivacySection("Lecktests");
        var worst = Level.Info;
        void Add(string name, string value, Level lvl) { leaks.Items.Add(new CheckItem(name, value, lvl)); if (lvl > worst) worst = lvl; }

        // DNS-Leck: Resolver-Land weicht vom VPN-Ausgang ab → DNS umgeht den Tunnel.
        if (r.TunnelActive && exitGeo?.Ok == true && resolverGeo?.Ok == true)
        {
            if (!string.Equals(resolverGeo.CountryCode, exitGeo.CountryCode, StringComparison.OrdinalIgnoreCase))
                Add("DNS-Leck", L.F("Ihre DNS-Anfragen treten in {0} aus, Ihr VPN aber in {1} – der DNS-Verkehr umgeht den Tunnel.", resolverGeo.Country, exitGeo.Country), Level.Warn);
            else
                Add("DNS-Leck", "kein Leck – DNS läuft über dasselbe Land wie das VPN.", Level.Ok);
        }
        else if (r.TunnelActive)
        {
            Add("DNS-Leck", "nicht sicher feststellbar (Standort von Ausgang oder Resolver unbekannt).", Level.Info);
        }

        // IPv6-Leck: trotz VPN eine öffentliche IPv6 mit anderem Provider sichtbar.
        if (r.TunnelActive)
        {
            if (v6 == null)
            {
                Add("IPv6-Leck", "kein Leck – keine öffentliche IPv6-Adresse.", Level.Ok);
            }
            else
            {
                GeoInfo v6Geo = null;
                if (IPAddress.TryParse(v6, out var ip6))
                    try { (await GeoIpService.LookupAsync(new[] { ip6 }, ct)).TryGetValue(v6, out v6Geo); } catch { }
                bool differs = v6Geo?.Ok == true && exitGeo?.Ok == true
                    && !string.Equals(v6Geo.CountryCode, exitGeo.CountryCode, StringComparison.OrdinalIgnoreCase);
                if (differs)
                    Add("IPv6-Leck", L.F("Ihre echte IPv6-Adresse ({0}, {1}) ist sichtbar und läuft nicht durch den Tunnel.", v6Geo.Isp, v6Geo.Country), Level.Warn);
                else
                    Add("IPv6-Leck", "IPv6 ist erreichbar; läuft offenbar durch den Tunnel (gleicher Standort wie der Ausgang).", Level.Info);
            }
        }

        // WebRTC: in einer Desktop-App nicht prüfbar – ehrlicher Hinweis statt Scheintest.
        Add("WebRTC", "WebRTC-Lecks entstehen nur im Browser. Prüfen Sie das bei aktivem VPN unter browserleaks.com/webrtc.", Level.Info);

        r.Sections.Add(leaks);

        // Gesamturteil ----------------------------------------------------
        r.Level = worst;
        r.Summary = !r.TunnelActive
            ? L.T("Kein VPN aktiv – Ihr Anbieter sieht Ihren Verkehr.")
            : worst >= Level.Warn
                ? L.F("VPN aktiv ({0}), aber ein Leck gefunden.", string.Join(", ", r.Tunnels.Select(t => t.Kind).Distinct()))
                : L.F("VPN aktiv ({0}), keine Lecks gefunden.", string.Join(", ", r.Tunnels.Select(t => t.Kind).Distinct()));
        return r;
    }

    /// <summary>Eingestellte DNS-Server der aktiven Adapter (ohne link-local).</summary>
    private static List<string> ConfiguredDnsServers()
    {
        var set = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                     .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            try
            {
                foreach (var d in nic.GetIPProperties().DnsAddresses)
                {
                    var s = d.ToString();
                    if (s.StartsWith("fe80") || s.StartsWith("fec0")) continue;
                    if (!set.Contains(s)) set.Add(s);
                }
            }
            catch { }
        }
        return set;
    }

    /// <summary>
    /// Austritts-IP des DNS-Resolvers: Googles autoritativer Server gibt in der TXT-Antwort von
    /// o-o.myaddr.l.google.com die IP zurück, von der die Anfrage bei ihm ankam – über den System-Resolver gefragt.
    /// </summary>
    private static async Task<string> ResolverExitIpAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(6000);
            var client = DnsHelper.Create();
            var txt = await DnsHelper.TxtAsync(client, "o-o.myaddr.l.google.com", cts.Token);
            return txt.Select(t => t.Trim()).FirstOrDefault(IsIp);
        }
        catch { return null; }
    }

    private static bool IsIp(string s) => IPAddress.TryParse(s, out _);

    private static async Task<string> SafeGetAsync(string url, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(6000);
            return (await NetUtil.Http.GetStringAsync(url, cts.Token)).Trim();
        }
        catch { return null; }
    }
}

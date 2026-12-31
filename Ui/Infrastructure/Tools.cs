using NetStuff.Ui.Views;

namespace NetStuff.Ui.Infrastructure;

/// <summary>Ein Eintrag der Navigation. <see cref="Create"/> = null: in der Mac-Version noch nicht umgesetzt.</summary>
public record ToolInfo(string Key, string Title, string Group, Func<ToolView> Create);

/// <summary>Werkzeugliste – Schlüssel wie in der WPF-App (für --page).</summary>
public static class Tools
{
    public static readonly ToolInfo[] All =
    {
        new("dashboard", "Übersicht", "Start", () => new DashboardView()),
        new("projects", "Projekte & Berichte", "Start", () => new ProjectsView()),
        new("history", "Verlauf & Favoriten", "Start", () => new HistoryView()),

        new("ping", "Ping", "Erreichbarkeit", () => new PingView()),
        new("trace", "Traceroute & Karte", "Erreichbarkeit", () => new TracerouteView()),
        new("mtu", "Path-MTU", "Erreichbarkeit", () => new PathMtuView()),
        new("portscan", "Port-Scanner", "Erreichbarkeit", () => new PortScanView()),
        new("speed", "Speedtest & iPerf3", "Erreichbarkeit", () => new SpeedView()),
        new("monitor", "Überwachung", "Erreichbarkeit", () => new MonitorView()),
        new("ssh", "SSH-Client", "Erreichbarkeit", () => new SshView()),

        new("netscan", "Netzwerkscanner", "Lokales Netz", () => new NetScanView()),
        new("wlan", "WLAN-Scanner", "Lokales Netz", () => new WlanView()),
        new("survey", "WLAN-Ausleuchtung", "Lokales Netz", () => new SurveyView()),
        new("lldp", "LLDP / CDP", "Lokales Netz", () => new LldpView()),
        new("dhcp", "DHCP-Test", "Lokales Netz", () => new DhcpView()),
        new("snmp", "SNMP-Browser", "Lokales Netz", () => new SnmpView()),
        new("wol", "Wake-on-LAN", "Lokales Netz", () => new WolView()),
        new("subnet", "Subnetzrechner", "Lokales Netz", () => new SubnetView()),

        new("dns", "DNS-Checker", "DNS & Domains", () => new DnsView()),
        new("domaincheck", "Domain-Check", "DNS & Domains", () => new DomainCheckView()),
        new("resolver", "Resolver-Vergleich", "DNS & Domains", () => new ResolverView()),
        new("whois", "Whois / RDAP", "DNS & Domains", () => new WhoisView()),
        new("mail", "Mail-Check", "DNS & Domains", () => new MailView()),
        new("mailheader", "E-Mail-Header", "DNS & Domains", () => new MailHeaderView()),
        new("blacklist", "Blacklist-Check", "DNS & Domains", () => new BlacklistView()),

        new("ssl", "SSL/TLS-Checker", "Web", () => new SslView()),
        new("http", "HTTP-Header", "Web", () => new HttpHeaderView()),
        new("cms", "CMS-Checker", "Web", () => new CmsView()),
        new("sitecopy", "Website-Kopierer", "Web", () => new SiteCopyView()),

        new("diskusage", "Speicher-Checker", "System", () => new DiskUsageView()),
        new("exif", "Exif-Checker", "System", () => new ExifView()),
        new("syscheck", "System-Check", "System", () => new SystemCheckView()),
        new("privacy", "VPN & Datenschutz", "System", () => new PrivacyView()),

        new("settings", "Einstellungen", "App", () => new SettingsView()),
        new("news", "Neues", "App", () => new NewsView()),
    };

    /// <summary>
    /// Auf iPhone/iPad nicht möglich: iOS gibt keine WLAN-Liste frei, erlaubt keinen Paketmitschnitt und blockiert
    /// Broadcasts (DHCP-DISCOVER an 255.255.255.255 → „Host nicht erreichbar“) ohne Sonderfreigabe von Apple. Website-Kopierer und Speicher-Checker gibt es nur am Computer.
    /// </summary>
    private static readonly HashSet<string> NotOnIos = new() { "wlan", "survey", "lldp", "dhcp", "sitecopy", "diskusage" };

    /// <summary>
    /// Mac App Store (Sandbox): LLDP/CDP und DHCP-Test brauchen einen Paketmitschnitt mit Root-Rechten
    /// (der System-DHCP-Client belegt Port 68) – Apple erlaubt keine Rechteanhebung (Guideline 2.4.5).
    /// </summary>
    private static readonly HashSet<string> NotInMacSandbox = new() { "lldp", "dhcp" };

    public static bool IsAvailable(ToolInfo t) =>
        !(OperatingSystem.IsIOS() && NotOnIos.Contains(t.Key))
        && !(OperatingSystem.IsMacOS() && Platform.IsSandboxed && NotInMacSandbox.Contains(t.Key));

    /// <summary>Werkzeuge, die auf dieser Plattform angezeigt werden.</summary>
    public static IEnumerable<ToolInfo> Visible => All.Where(IsAvailable);

    public static ToolInfo Find(string key) => All.FirstOrDefault(t => t.Key == key && IsAvailable(t));
}

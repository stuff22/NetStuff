using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>
/// Externe Dienste, die Net-Stuff anspricht – für „Über Net-Stuff“ in den Einstellungen.
/// Bei neuen Diensten hier ergänzen (keine eigenen Server, kein Tracking, keine Update-Prüfung).
/// </summary>
public static class ExternalServices
{
    private static readonly (string Name, string Use)[] Fixed =
    {
        ("ip-api.com", "Standorte von Routern und Mailservern (Traceroute, E-Mail-Header) – sendet deren IP-Adressen; Provider und ungefährer Standort des eigenen Anschlusses (Übersicht, auf Knopfdruck)"),
        ("ipify.org", "eigene öffentliche IP-Adresse (Übersicht und „VPN & Datenschutz“, auf Knopfdruck)"),
        ("o-o.myaddr.l.google.com (Googles DNS-Resolver)", "DNS-Lecktest: über welche IP Ihre DNS-Anfragen das Gerät verlassen („VPN & Datenschutz“, auf Knopfdruck)"),
        ("speed.cloudflare.com", "Speedtest"),
        ("OpenStreetMap", "Kartenkacheln (Traceroute) und Kartenlink (Exif-Checker)"),
        ("rdap.org", "Whois / RDAP"),
        ("Whois-Server (IANA, DENIC, Verisign, ARIN …)", "Whois"),
        ("wireshark.org, standards-oui.ieee.org", "Herstellerliste für MAC-Adressen (Netzwerkscanner)"),
        ("Cloudflare, Google, Quad9, OpenDNS, AdGuard, DNS4EU, Control D", "DNS-Abfragen (DNS-Checker, Resolver-Vergleich), auch DNS über HTTPS"),
        ("Spamhaus, SpamCop, Barracuda, PSBL, UCEPROTECT, Mailspike, s5h, DroneBL", "Blacklist-Prüfung (Mail-Check)"),
        ("rund 40 DNS-Blacklists (Spamhaus, SpamCop, Barracuda, UCEPROTECT, Mailspike, NiX Spam, SURBL, URIBL, Nordspam …)", "Blacklist-Check – sendet die geprüften IP-Adressen und Domains als DNS-Abfrage"),
        ("Team Cymru (DNS)", "Provider/AS einer IP-Adresse (Blacklist-Check)"),
        ("time.windows.com, time.apple.com, pool.ntp.org", "Uhrzeitvergleich (System-Check)"),
        ("Ihr Mailserver bzw. Ihr Webhook (Teams, Slack, Discord, ntfy …)", "nur wenn Sie Meldungen der Überwachung einschalten: Name, Adresse und Fehlertext des betroffenen Ziels sowie der Name dieses Geräts"),
        ("speedtest.wtnet.de, ping.online.net, iperf3.moji.fr, iperf.par2.as49434.net", "öffentliche iPerf3-Server, nur wenn ausgewählt"),
    };

    /// <summary>Mehrzeiliger Text: ein Dienst je Zeile, dazu der Hinweis auf selbst eingegebene Ziele.</summary>
    public static string Text =>
        L.T("Verwendete Dienste (nur, wenn das jeweilige Werkzeug benutzt wird):") + "\n"
        + string.Concat(Fixed.Select(s => "• " + L.T(s.Name) + " – " + L.T(s.Use) + "\n"))
        + L.T("Dazu die Ziele, die Sie selbst eingeben (Hosts, Websites, SSH-Server, Geräte im eigenen Netz). Cloud-Speicher nutzt nur den Ordner Ihres eigenen Cloud-Laufwerks (iCloud Drive, OneDrive …). Keine eigenen Server, kein Tracking, keine Update-Prüfung.");
}

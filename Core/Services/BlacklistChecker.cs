using System.Net;
using System.Net.Sockets;
using DnsClient;
using DnsClient.Protocol;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

public enum DnsblKind { Ip, Domain }

/// <summary>
/// Eine DNS-Blacklist. <see cref="Interpret"/> bewertet den Rückgabecode (127.x.x.x): null = nicht gelistet
/// (z. B. Whitelist-Antwort), sonst Stufe und Bedeutung. Weigert sich die Liste (öffentlicher Resolver, Kontingent),
/// liefert <see cref="IsRefusal"/> true.
/// </summary>
public sealed record Dnsbl(string Name, string Zone, DnsblKind Kind, string Delist, bool IPv6 = false, bool Major = false, string PositiveTest = "127.0.0.2")
{
    public Func<IPAddress, (Level Level, string Meaning)?> Interpret { get; init; } = _ => (Level.Bad, null);
    public Func<IPAddress, bool> IsRefusal { get; init; } = a => a.ToString().StartsWith("127.255.255.");
}

/// <summary>Ergebnis einer Liste für ein Ziel.</summary>
public sealed record DnsblResult(Dnsbl List, string Target, DnsblStatus Status, Level Level, string Code, string Meaning, string Reason);

public enum DnsblStatus { Clean, Listed, Refused, Timeout, Unusable }

/// <summary>
/// Vollständiger Blacklist-Check: IP-Adressen (IPv4/IPv6) gegen rund 35 DNSBLs, Domains gegen die Domain-Listen
/// (Spamhaus DBL, SURBL, URIBL, Nordspam). Bei einer Domain werden alle Web- und Mailserver-IPs ermittelt.
/// Vor der Abfrage prüft jede Liste ihre offiziellen Testeinträge (RFC 5782): abgeschaltete Listen, die plötzlich
/// „alles gelistet“ melden, und Listen, die den Resolver sperren (Spamhaus/URIBL bei öffentlichen Resolvern), werden
/// erkannt und als „nicht prüfbar“ gemeldet statt falsch bewertet.
/// </summary>
public static class BlacklistChecker
{
    private static string Last(IPAddress a) => a.ToString();
    private static int Octet(IPAddress a) => a.GetAddressBytes()[3];

    /// <summary>Spamhaus ZEN: Rückgabecodes laut spamhaus.org/faq.</summary>
    private static (Level, string)? Zen(IPAddress a) => Octet(a) switch
    {
        2 => (Level.Bad, "SBL – bekannte Spam-Quelle"),
        3 => (Level.Bad, "SBL CSS – Snowshoe-Spam"),
        4 or 5 or 6 or 7 => (Level.Bad, "XBL – infizierter Rechner / Bot / offener Proxy"),
        9 => (Level.Bad, "DROP – gekapertes Netz"),
        10 or 11 => (Level.Warn, "PBL – Endkunden-/dynamische IP, soll nicht direkt Mail versenden (nur relevant für Mailserver)"),
        _ => (Level.Bad, null),
    };

    private static (Level, string)? Dbl(IPAddress a) => Octet(a) switch
    {
        2 => (Level.Bad, "Spam-Domain"),
        4 => (Level.Bad, "Phishing-Domain"),
        5 => (Level.Bad, "Malware-Domain"),
        6 => (Level.Bad, "Botnetz-Steuerserver"),
        102 or 103 or 104 or 105 or 106 => (Level.Warn, "missbrauchte, eigentlich legitime Domain (z. B. gehackte Website)"),
        255 => null,   // IP statt Domain abgefragt
        _ => (Level.Bad, null),
    };

    private static (Level, string)? Uribl(IPAddress a)
    {
        int v = Octet(a);
        if ((v & 2) != 0) return (Level.Bad, "URIBL black – in Spam beworbene Domain");
        if ((v & 8) != 0) return (Level.Warn, "URIBL red – kürzlich in Spam aufgetaucht");
        if ((v & 4) != 0) return (Level.Warn, "URIBL grey – Massenmail-Absender (Grauzone)");
        return null;
    }

    private static (Level, string)? Surbl(IPAddress a)
    {
        int v = Octet(a);
        var parts = new List<string>();
        if ((v & 8) != 0) parts.Add("Phishing");
        if ((v & 16) != 0) parts.Add("Malware");
        if ((v & 64) != 0) parts.Add("Spam/Missbrauch");
        if ((v & 128) != 0) parts.Add("gehackte Website");
        return parts.Count == 0 ? null : (Level.Bad, "SURBL: " + string.Join(", ", parts));
    }

    private static (Level, string)? SpamRats(IPAddress a) => Octet(a) switch
    {
        36 => (Level.Warn, "RATS-Dyna – dynamische IP"),
        37 => (Level.Warn, "RATS-NoPtr – kein Reverse-DNS"),
        38 => (Level.Bad, "RATS-Spam – Spam versendet"),
        _ => (Level.Bad, null),
    };

    private static (Level, string)? HostKarma(IPAddress a) => Octet(a) switch
    {
        1 => null,   // Whitelist
        2 => (Level.Bad, "Hostkarma black"),
        3 => (Level.Info, "Hostkarma yellow – gemischt (Spam und Ham)"),
        4 => (Level.Warn, "Hostkarma brown – überwiegend Spam"),
        _ => null,   // 5 = NOBL
    };

    private static (Level, string)? Spfbl(IPAddress a) => Octet(a) switch
    {
        2 => (Level.Bad, "schlechte Reputation"),
        3 => (Level.Warn, "verdächtig"),
        4 => (Level.Warn, "Endkunden-IP ohne gültigen Mailserver-Eintrag"),
        _ => (Level.Bad, null),
    };

    public static readonly Dnsbl[] Lists =
    {
        // ------------------------------------------------ wichtige IP-Listen (von vielen Providern genutzt)
        new("Spamhaus ZEN", "zen.spamhaus.org", DnsblKind.Ip, "https://check.spamhaus.org/", IPv6: true, Major: true) { Interpret = a => Zen(a) },
        new("SpamCop", "bl.spamcop.net", DnsblKind.Ip, "https://www.spamcop.net/bl.shtml", Major: true),
        new("Barracuda", "b.barracudacentral.org", DnsblKind.Ip, "https://www.barracudacentral.org/rbl/removal-request", Major: true),
        new("UCEPROTECT Level 1", "dnsbl-1.uceprotect.net", DnsblKind.Ip, "https://www.uceprotect.net/en/rblcheck.php", Major: true),
        new("Mailspike", "bl.mailspike.net", DnsblKind.Ip, "https://mailspike.io/ip_verify", IPv6: true, Major: true),
        new("PSBL", "psbl.surriel.com", DnsblKind.Ip, "https://psbl.org/", Major: true),
        new("NiX Spam (heise)", "ix.dnsbl.manitu.net", DnsblKind.Ip, "https://www.nixspam.net/", Major: true),
        // ------------------------------------------------ weitere IP-Listen
        new("UCEPROTECT Level 2 (Netzbereich)", "dnsbl-2.uceprotect.net", DnsblKind.Ip, "https://www.uceprotect.net/en/rblcheck.php") { Interpret = _ => (Level.Warn, "Netzbereich des Providers fällt auf – betrifft die einzelne IP nur indirekt") },
        new("UCEPROTECT Level 3 (Provider/AS)", "dnsbl-3.uceprotect.net", DnsblKind.Ip, "https://www.uceprotect.net/en/rblcheck.php") { Interpret = _ => (Level.Info, "ganzes Provider-Netz (AS) gelistet – wird kaum zum Blockieren genutzt") },
        new("DroneBL", "dnsbl.dronebl.org", DnsblKind.Ip, "https://dronebl.org/lookup", IPv6: true) { Interpret = _ => (Level.Bad, "Bot, offener Proxy oder Angreifer") },
        new("s5h", "all.s5h.net", DnsblKind.Ip, "https://www.usenix.org.uk/content/rbl.html"),
        new("SpamRATS Dyna", "dyna.spamrats.com", DnsblKind.Ip, "https://www.spamrats.com/lookup.php") { Interpret = a => SpamRats(a) },
        new("SpamRATS NoPtr", "noptr.spamrats.com", DnsblKind.Ip, "https://www.spamrats.com/lookup.php") { Interpret = a => SpamRats(a) },
        new("SpamRATS Spam", "spam.spamrats.com", DnsblKind.Ip, "https://www.spamrats.com/lookup.php") { Interpret = a => SpamRats(a) },
        new("Backscatterer", "ips.backscatterer.org", DnsblKind.Ip, "https://www.backscatterer.org/?target=test") { Interpret = _ => (Level.Warn, "verschickt Rückläufer (Backscatter) an gefälschte Absender") },
        new("blocklist.de", "bl.blocklist.de", DnsblKind.Ip, "https://www.blocklist.de/en/delist.html") { Interpret = _ => (Level.Bad, "Angriffe gemeldet (SSH, Mail, Web …)") },
        new("GBUdb Truncate", "truncate.gbudb.net", DnsblKind.Ip, "https://www.gbudb.com/truncate/"),
        new("SPFBL", "dnsbl.spfbl.net", DnsblKind.Ip, "https://spfbl.net/en/dnsbl/", IPv6: true) { Interpret = a => Spfbl(a) },
        new("Hostkarma", "hostkarma.junkemailfilter.com", DnsblKind.Ip, "https://wiki.junkemailfilter.com/index.php/Spam_DNS_Lists") { Interpret = a => HostKarma(a) },
        new("0spam", "bl.0spam.org", DnsblKind.Ip, "https://0spam.org/"),
        new("Nordspam", "bl.nordspam.com", DnsblKind.Ip, "https://www.nordspam.com/"),
        new("Anonmails", "spam.dnsbl.anonmails.de", DnsblKind.Ip, "https://anonmails.de/dnsbl.php"),
        new("JustSpam", "dnsbl.justspam.org", DnsblKind.Ip, "https://www.justspam.org/"),
        new("InterServer", "rbl.interserver.net", DnsblKind.Ip, "https://rbl.interserver.net/"),
        new("DrMX", "bl.drmx.org", DnsblKind.Ip, "https://drmx.org/"),
        new("ZapBL", "dnsbl.zapbl.net", DnsblKind.Ip, "https://zapbl.net/"),
        new("Fabel Spamsources", "spamsources.fabel.dk", DnsblKind.Ip, "https://www.spamsources.fabel.dk/"),
        new("Suomispam", "bl.suomispam.net", DnsblKind.Ip, "https://suomispam.net/"),
        new("WPBL", "db.wpbl.info", DnsblKind.Ip, "https://www.wpbl.info/"),
        new("BIT virbl", "virbl.dnsbl.bit.nl", DnsblKind.Ip, "https://virbl.bit.nl/") { Interpret = _ => (Level.Bad, "versendet Viren") },
        new("INPS", "dnsbl.inps.de", DnsblKind.Ip, "https://dnsbl.inps.de/"),
        new("Spam Eating Monkey", "bl.spameatingmonkey.net", DnsblKind.Ip, "https://spameatingmonkey.com/"),
        new("Mailspike Z (keine Reputation)", "z.mailspike.net", DnsblKind.Ip, "https://mailspike.io/ip_verify") { Interpret = _ => (Level.Info, "noch keine Reputation – neue oder selten genutzte Mail-IP") },
        // ------------------------------------------------ Domain-Listen
        new("Spamhaus DBL", "dbl.spamhaus.org", DnsblKind.Domain, "https://check.spamhaus.org/", Major: true, PositiveTest: "dbltest.com") { Interpret = a => Dbl(a) },
        new("SURBL", "multi.surbl.org", DnsblKind.Domain, "https://surbl.org/surbl-analysis", Major: true, PositiveTest: "test.surbl.org")
            { Interpret = a => Surbl(a), IsRefusal = a => a.ToString() == "127.0.0.1" || a.ToString().StartsWith("127.255.255.") },
        new("URIBL", "multi.uribl.com", DnsblKind.Domain, "https://admin.uribl.com/", Major: true, PositiveTest: "test.uribl.com")
            { Interpret = a => Uribl(a), IsRefusal = a => a.ToString() == "127.0.0.1" || a.ToString().StartsWith("127.255.255.") },
        new("Nordspam DBL", "dbl.nordspam.com", DnsblKind.Domain, "https://www.nordspam.com/", PositiveTest: null),
    };

    public static int IpListCount => Lists.Count(l => l.Kind == DnsblKind.Ip);
    public static int DomainListCount => Lists.Count(l => l.Kind == DnsblKind.Domain);

    /* ------------------------------------------------------------------ Eingabe */

    /// <summary>Ziel aus der Eingabe: IP, Domain/Host oder E-Mail-Adresse (Domain-Teil). null = ungültig.</summary>
    public static string ParseTarget(string input)
    {
        var s = (input ?? "").Trim();
        int at = s.LastIndexOf('@');
        if (at >= 0) s = s[(at + 1)..];
        if (IPAddress.TryParse(s.Trim('[', ']'), out var ip)) return ip.ToString();
        var host = NetUtil.CleanHost(s).ToLowerInvariant().TrimEnd('.');
        return host.Contains('.') ? host : null;
    }

    /* ------------------------------------------------------------------ Prüfung */

    private sealed record Target(IPAddress Ip, string Role);

    public static async Task<CheckSection> CheckAsync(string input, ICheckSink sink, CancellationToken ct = default)
    {
        var target = ParseTarget(input) ?? throw new ArgumentException(L.T("Bitte eine IP-Adresse, Domain oder E-Mail-Adresse eingeben."));
        var (client, resolverNote) = CreateClient();
        var all = new List<CheckItem>();
        void Add(CheckSection s) { sink.Add(s); all.AddRange(s.Items); }

        // ---------------------------------------------------------- Ziele ermitteln
        sink.Status("Ermittle IP-Adressen …");
        var targets = new List<Target>();
        string domain = null;
        var info = new List<CheckItem>();
        if (IPAddress.TryParse(target, out var single))
        {
            targets.Add(new Target(single, L.T("eingegebene IP")));
        }
        else
        {
            domain = target;
            foreach (var ip in await ResolveAsync(client, domain, ct)) targets.Add(new Target(ip, L.F("Website {0}", domain)));
            var mx = (await client.QueryAsync(domain, QueryType.MX, cancellationToken: ct)).Answers.MxRecords()
                .OrderBy(m => m.Preference).Select(m => m.Exchange.Value.TrimEnd('.')).Distinct().Take(6).ToList();
            foreach (var m in mx)
                foreach (var ip in await ResolveAsync(client, m, ct))
                    targets.Add(new Target(ip, L.F("Mailserver {0}", m)));
            if (mx.Count == 0) info.Add(new CheckItem("Mailserver (MX)", L.T("keine MX-Einträge – die Domain empfängt keine E-Mails"), Level.Info));
            else info.Add(new CheckItem("Mailserver (MX)", string.Join(", ", mx)));
            if (targets.Count == 0) info.Add(new CheckItem("IP-Adressen", L.T("keine A/AAAA-Einträge gefunden"), Level.Warn));
        }
        // gleiche IP mit mehreren Rollen zusammenfassen
        var byIp = targets.GroupBy(t => t.Ip.ToString()).Select(g => new Target(g.First().Ip, string.Join(" · ", g.Select(t => t.Role).Distinct()))).Take(12).ToList();
        info.Add(new CheckItem("Geprüft", L.F("{0} IP-Adresse(n) gegen {1} IP-Listen", byIp.Count, IpListCount)
            + (domain != null ? L.F(" · Domain {0} gegen {1} Domain-Listen", domain, DomainListCount) : "")));
        info.Add(new CheckItem("DNS-Resolver", resolverNote.Text, resolverNote.Level));
        Add(new CheckSection("Ziele", info));

        // ---------------------------------------------------------- Listen prüfen (Testeinträge)
        sink.Status("Prüfe die Blacklists selbst (Testeinträge) …");
        var health = await HealthAsync(client, ct);

        // ---------------------------------------------------------- IPs
        var results = new List<DnsblResult>();
        int n = 0;
        foreach (var t in byIp)
        {
            ct.ThrowIfCancellationRequested();
            sink.Status(L.F("Prüfe {0} ({1}/{2}) …", t.Ip, ++n, byIp.Count));
            var lists = Lists.Where(l => l.Kind == DnsblKind.Ip && (t.Ip.AddressFamily == AddressFamily.InterNetwork || l.IPv6)).ToList();
            var ipResults = await QueryAllAsync(client, lists, Reverse(t.Ip), t.Ip.ToString(), health, ct);
            results.AddRange(ipResults);
            var items = new List<CheckItem>();
            var (ptr, fcrdns) = await ReverseDnsAsync(client, t.Ip, ct);
            items.Add(new CheckItem("Reverse-DNS (PTR)", ptr == null ? L.T("fehlt – Mailserver ohne PTR werden oft abgelehnt") : ptr + (fcrdns ? " ✓" : L.T(" – zeigt nicht zurück auf diese IP")),
                ptr == null ? Level.Warn : fcrdns ? Level.Ok : Level.Warn));
            if (await AsnAsync(client, t.Ip, ct) is { } asn) items.Add(new CheckItem("Netz / Provider", asn));
            items.AddRange(ResultItems(ipResults, lists.Count));
            Add(new CheckSection(L.F("{0} – {1}", t.Ip, t.Role), items));
        }

        // ---------------------------------------------------------- Domain
        if (domain != null)
        {
            sink.Status(L.F("Prüfe Domain {0} …", domain));
            var lists = Lists.Where(l => l.Kind == DnsblKind.Domain).ToList();
            var registered = RegisteredDomain(domain);
            var dResults = await QueryAllAsync(client, lists, registered, registered, health, ct);
            results.AddRange(dResults);
            Add(new CheckSection(L.F("Domain {0}", registered), ResultItems(dResults, lists.Count)));
        }

        // ---------------------------------------------------------- nicht nutzbare Listen
        var unusable = health.Where(h => h.Value != null).ToList();
        if (unusable.Count > 0)
            Add(new CheckSection("Nicht prüfbare Listen", unusable.Select(h => new CheckItem(h.Key.Name, h.Value, Level.Info))
                .Append(new CheckItem("", L.T("Spamhaus, URIBL und SURBL sperren Anfragen über öffentliche bzw. sehr große Resolver (Google, Cloudflare, viele Provider). Barracuda verlangt eine kostenlose Registrierung des Resolvers. Abhilfe: im Firmennetz mit eigenem Resolver prüfen."), Level.Info))));

        // ---------------------------------------------------------- Ergebnis
        var listed = results.Where(r => r.Status == DnsblStatus.Listed).ToList();
        int bad = listed.Count(r => r.Level == Level.Bad), warn = listed.Count(r => r.Level == Level.Warn);
        int majorBad = listed.Count(r => r.Level == Level.Bad && r.List.Major);
        int checkedCount = results.Count(r => r.Status is DnsblStatus.Clean or DnsblStatus.Listed);
        var verdict = bad > 0
            ? L.F("GELISTET: {0} Treffer auf {1} Liste(n)", bad, listed.Where(r => r.Level == Level.Bad).Select(r => r.List.Name).Distinct().Count())
              + (majorBad > 0 ? L.T(" – darunter wichtige Listen, E-Mails werden wahrscheinlich abgelehnt") : L.T(" – nur kleinere Listen, Auswirkung meist gering"))
            : warn > 0 ? L.F("Keine Sperrliste, aber {0} Hinweis(e)", warn)
            : L.T("Sauber – auf keiner Blacklist gefunden");
        return new CheckSection(L.F("Ergebnis für {0}", target), new[]
        {
            new CheckItem("Gesamtbewertung", verdict, bad > 0 ? Level.Bad : warn > 0 ? Level.Warn : Level.Ok),
            new CheckItem("Abfragen", L.F("{0} ausgewertet · {1} gelistet · {2} nicht prüfbar", checkedCount, listed.Count, results.Count - checkedCount)),
        });
    }

    /// <summary>Ergebniszeilen: Treffer einzeln (mit Code, Grund, Link), saubere Listen zusammengefasst.</summary>
    private static List<CheckItem> ResultItems(List<DnsblResult> results, int total)
    {
        var items = new List<CheckItem>();
        foreach (var r in results.Where(r => r.Status == DnsblStatus.Listed).OrderBy(r => r.Level == Level.Bad ? 0 : 1).ThenByDescending(r => r.List.Major))
        {
            var text = L.T("gelistet") + $" ({r.Code})"
                + (string.IsNullOrEmpty(r.Meaning) ? "" : " – " + r.Meaning)
                + (string.IsNullOrEmpty(r.Reason) ? "" : "\n" + r.Reason)
                + "\n" + L.F("Entfernen: {0}", r.List.Delist);
            items.Add(new CheckItem(r.List.Name + (r.List.Major ? " ★" : ""), text, r.Level));
        }
        var clean = results.Where(r => r.Status == DnsblStatus.Clean).ToList();
        var notChecked = results.Count(r => r.Status is DnsblStatus.Refused or DnsblStatus.Timeout or DnsblStatus.Unusable);
        // erst bei der eigentlichen Abfrage abgelehnt bzw. ohne Antwort (die übrigen stehen unter „Nicht prüfbare Listen“)
        var lateFail = results.Where(r => r.Status is DnsblStatus.Refused or DnsblStatus.Timeout).ToList();
        items.Add(new CheckItem("Nicht gelistet", L.F("auf {0} von {1} Listen sauber", clean.Count, total)
            + (clean.Any(c => c.List.Major) ? " · " + string.Join(", ", clean.Where(c => c.List.Major).Select(c => c.List.Name)) : "")
            + (notChecked > 0 ? L.F(" · {0} nicht prüfbar", notChecked) : ""),
            results.Any(r => r.Status == DnsblStatus.Listed && r.Level == Level.Bad) ? Level.Info : Level.Ok));
        if (lateFail.Count > 0)
            items.Add(new CheckItem("Nicht prüfbar", string.Join(", ", lateFail.Select(r => r.List.Name + (r.Status == DnsblStatus.Refused ? L.T(" (Anfrage abgelehnt)") : L.T(" (keine Antwort)")))),
                lateFail.Any(r => r.List.Major) ? Level.Warn : Level.Info));
        return items;
    }

    private static async Task<List<DnsblResult>> QueryAllAsync(LookupClient client, List<Dnsbl> lists, string query, string target,
        Dictionary<Dnsbl, string> health, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(16);
        var tasks = lists.Select(async l =>
        {
            if (health.TryGetValue(l, out var problem) && problem != null) return new DnsblResult(l, target, DnsblStatus.Unusable, Level.Info, null, problem, null);
            await gate.WaitAsync(ct);
            try { return await QueryAsync(client, l, query, target, ct); }
            finally { gate.Release(); }
        });
        return (await Task.WhenAll(tasks)).ToList();
    }

    private static async Task<DnsblResult> QueryAsync(LookupClient client, Dnsbl l, string query, string target, CancellationToken ct)
    {
        var (status, addresses) = await LookupAllAsync(client, $"{query}.{l.Zone}", ct);
        if (status != DnsblStatus.Listed) return new DnsblResult(l, target, status, Level.Info, null, null, null);
        if (addresses.FirstOrDefault(l.IsRefusal) is { } refused)
            return new DnsblResult(l, target, DnsblStatus.Refused, Level.Info, refused.ToString(), L.T("Anfrage abgelehnt (Resolver gesperrt)"), null);
        // Mehrere Codes möglich (Spamhaus ZEN: z. B. SBL + XBL + PBL gleichzeitig) – alle auswerten, der schwerste zählt
        var hits = addresses.Select(a => (Address: a, Meaning: l.Interpret(a))).Where(h => h.Meaning != null).ToList();
        if (hits.Count == 0) return new DnsblResult(l, target, DnsblStatus.Clean, Level.Ok, string.Join(", ", addresses.Select(a => a.ToString())), null, null);
        var worst = hits.Max(h => h.Meaning.Value.Level);
        var meaningText = string.Join(" · ", hits.Select(h => h.Meaning.Value.Meaning).Where(m => !string.IsNullOrEmpty(m)).Distinct().Select(L.T));
        var meaning = ((Level, string)?)(worst, meaningText);
        var address = string.Join(", ", hits.Select(h => h.Address.ToString()));
        string reason = null;
        try
        {
            var txt = await client.QueryAsync($"{query}.{l.Zone}", QueryType.TXT, cancellationToken: ct);
            reason = string.Join(" ", txt.Answers.TxtRecords().SelectMany(t => t.Text)).Trim();
            if (reason.Length > 300) reason = reason[..300] + " …";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        return new DnsblResult(l, target, DnsblStatus.Listed, meaning.Value.Item1, address, meaning.Value.Item2, reason);
    }

    private static async Task<(DnsblStatus, List<IPAddress>)> LookupAllAsync(LookupClient client, string name, CancellationToken ct)
    {
        try
        {
            var r = await client.QueryAsync(name, QueryType.A, cancellationToken: ct);
            if (r.HasError && r.Header.ResponseCode != DnsHeaderResponseCode.NotExistentDomain)
                return (r.Header.ResponseCode == DnsHeaderResponseCode.Refused ? DnsblStatus.Refused : DnsblStatus.Timeout, null);
            var all = r.Answers.ARecords().Select(x => x.Address).ToList();
            return all.Count == 0 ? (DnsblStatus.Clean, null) : (DnsblStatus.Listed, all);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return (DnsblStatus.Timeout, null); }
    }

    /// <summary>A-Abfrage: Listed = Antwort mit 127.x (Adresse), Clean = NXDOMAIN/leer, Timeout = keine Antwort.</summary>
    private static async Task<(DnsblStatus, IPAddress)> LookupAsync(LookupClient client, string name, CancellationToken ct)
    {
        try
        {
            var r = await client.QueryAsync(name, QueryType.A, cancellationToken: ct);
            if (r.HasError && r.Header.ResponseCode != DnsHeaderResponseCode.NotExistentDomain)
                return (r.Header.ResponseCode == DnsHeaderResponseCode.Refused ? DnsblStatus.Refused : DnsblStatus.Timeout, null);
            var a = r.Answers.ARecords().FirstOrDefault()?.Address;
            return a == null ? (DnsblStatus.Clean, null) : (DnsblStatus.Listed, a);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return (DnsblStatus.Timeout, null); }
    }

    /// <summary>
    /// Jede Liste mit ihren Testeinträgen prüfen: 127.0.0.1 bzw. example.com darf nicht gelistet sein (sonst meldet die
    /// Liste alles – abgeschaltet), 127.0.0.2 bzw. der Test-Domainname muss gelistet sein (sonst antwortet sie diesem
    /// Resolver nicht). Wert = Grund, warum die Liste nicht genutzt wird; null = in Ordnung.
    /// </summary>
    private static async Task<Dictionary<Dnsbl, string>> HealthAsync(LookupClient client, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(12);
        var tasks = Lists.Select(async l =>
        {
            await gate.WaitAsync(ct);
            try
            {
                string neg = l.Kind == DnsblKind.Ip ? "1.0.0.127" : "example.com";
                var (ns, na) = await LookupAsync(client, $"{neg}.{l.Zone}", ct);
                if (ns == DnsblStatus.Listed && !l.IsRefusal(na) && l.Interpret(na) != null)
                    return (l, L.T("meldet auch den Negativtest als gelistet – Liste vermutlich eingestellt, Ergebnisse unbrauchbar"));
                if (ns == DnsblStatus.Listed && l.IsRefusal(na))
                    return (l, L.F("lehnt Anfragen über diesen DNS-Resolver ab ({0})", na));
                if (l.PositiveTest == null) return (l, (string)null);
                string pos = l.Kind == DnsblKind.Ip ? Reverse(IPAddress.Parse(l.PositiveTest)) : l.PositiveTest;
                var (ps, pa) = await LookupAsync(client, $"{pos}.{l.Zone}", ct);
                if (ps == DnsblStatus.Listed && l.IsRefusal(pa)) return (l, L.F("lehnt Anfragen über diesen DNS-Resolver ab ({0})", pa));
                if (ps == DnsblStatus.Timeout || ns == DnsblStatus.Timeout) return (l, L.T("antwortet nicht (Zeitüberschreitung)"));
                if (ps != DnsblStatus.Listed) return (l, L.T("beantwortet den offiziellen Testeintrag nicht – Resolver gesperrt, Registrierung nötig oder Liste eingestellt"));
                return (l, (string)null);
            }
            finally { gate.Release(); }
        });
        return (await Task.WhenAll(tasks)).ToDictionary(x => x.l, x => x.Item2);
    }

    /* ------------------------------------------------------------------ Hilfen */

    /// <summary>Öffentliche Resolver – Spamhaus, URIBL und SURBL beantworten Anfragen von dort nicht.</summary>
    private static readonly HashSet<string> PublicResolvers = new()
    {
        "1.1.1.1", "1.0.0.1", "8.8.8.8", "8.8.4.4", "9.9.9.9", "149.112.112.112", "208.67.222.222", "208.67.220.220",
        "94.140.14.14", "94.140.15.15", "76.76.2.0", "76.76.10.0", "2606:4700:4700::1111", "2606:4700:4700::1001",
        "2001:4860:4860::8888", "2001:4860:4860::8844", "2620:fe::fe", "2620:fe::9",
    };

    /// <summary>
    /// Resolver für die Abfragen: bevorzugt die nicht öffentlichen DNS-Server des Systems (Router, Provider, Firmen-DNS),
    /// weil die großen Blacklists öffentliche Resolver sperren. Nur wenn es keine gibt, die öffentlichen.
    /// </summary>
    private static (LookupClient, (string Text, Level Level)) CreateClient()
    {
        var system = DnsHelper.SystemNameServers().ToList();
        var own = system.Where(n => !PublicResolvers.Contains(n.Address)).ToList();
        LookupClientOptions Options(IEnumerable<NameServer> servers) => new(servers.ToArray())
            { UseCache = false, Timeout = TimeSpan.FromSeconds(5), Retries = 1, ThrowDnsErrors = false, RequestDnsSecRecords = false };
        if (own.Count > 0)
            return (new LookupClient(Options(own)), (string.Join(", ", own.Select(n => n.Address))
                + (own.Count < system.Count ? L.T(" (öffentliche Resolver des Systems werden für diese Prüfung übergangen)") : ""), Level.Info));
        return (new LookupClient(Options(system)), (string.Join(", ", system.Select(n => n.Address))
            + L.T(" – nur öffentliche Resolver: Spamhaus, URIBL und SURBL beantworten diese nicht. Für ein vollständiges Ergebnis den DNS-Server des Routers oder Providers eintragen."), Level.Warn));
    }

    /// <summary>IPv4: Oktette umgekehrt; IPv6: Nibbles umgekehrt (RFC 5782).</summary>
    public static string Reverse(IPAddress ip)
    {
        if (ip.AddressFamily == AddressFamily.InterNetwork) return string.Join(".", ip.GetAddressBytes().Reverse());
        var hex = string.Concat(ip.GetAddressBytes().Select(b => b.ToString("x2")));
        return string.Join(".", hex.Reverse());
    }

    /// <summary>Registrierte Domain für die Domain-Listen (mail.kunde.co.at → kunde.co.at; einfache Heuristik für zweistufige Endungen).</summary>
    public static string RegisteredDomain(string host)
    {
        var parts = host.Split('.');
        if (parts.Length <= 2) return host;
        var sld = parts[^2];
        bool twoLevel = sld is "co" or "or" or "ac" or "gv" or "com" or "net" or "org" or "gov" or "edu" && parts[^1].Length == 2;
        return string.Join(".", parts.TakeLast(twoLevel ? 3 : 2));
    }

    private static async Task<List<IPAddress>> ResolveAsync(LookupClient client, string host, CancellationToken ct)
    {
        var list = new List<IPAddress>();
        foreach (var type in new[] { QueryType.A, QueryType.AAAA })
        {
            try
            {
                var r = await client.QueryAsync(host, type, cancellationToken: ct);
                list.AddRange(r.Answers.ARecords().Select(a => a.Address));
                list.AddRange(r.Answers.AaaaRecords().Select(a => a.Address));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }
        return list.Distinct().ToList();
    }

    /// <summary>PTR und Gegenprobe (zeigt der Name wieder auf die IP? – „FCrDNS“, wichtig für Mailserver).</summary>
    private static async Task<(string Ptr, bool Confirmed)> ReverseDnsAsync(LookupClient client, IPAddress ip, CancellationToken ct)
    {
        try
        {
            var r = await client.QueryReverseAsync(ip, ct);
            var ptr = r.Answers.PtrRecords().FirstOrDefault()?.PtrDomainName.Value.TrimEnd('.');
            if (ptr == null) return (null, false);
            var back = await ResolveAsync(client, ptr, ct);
            return (ptr, back.Any(b => b.Equals(ip)));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return (null, false); }
    }

    /// <summary>Provider/AS über Team Cymru (DNS-Abfrage, kein eigener Dienst): „AS3320 · DTAG … · DE · 91.0.0.0/10“.</summary>
    private static async Task<string> AsnAsync(LookupClient client, IPAddress ip, CancellationToken ct)
    {
        try
        {
            var zone = ip.AddressFamily == AddressFamily.InterNetwork ? "origin.asn.cymru.com" : "origin6.asn.cymru.com";
            var o = (await client.QueryAsync($"{Reverse(ip)}.{zone}", QueryType.TXT, cancellationToken: ct)).Answers.TxtRecords().FirstOrDefault()?.Text.FirstOrDefault();
            if (o == null) return null;
            var p = o.Split('|').Select(x => x.Trim()).ToArray();   // ASN | Präfix | Land | RIR | Datum
            var asn = p[0].Split(' ')[0];
            var d = (await client.QueryAsync($"AS{asn}.asn.cymru.com", QueryType.TXT, cancellationToken: ct)).Answers.TxtRecords().FirstOrDefault()?.Text.FirstOrDefault();
            var name = d?.Split('|').Select(x => x.Trim()).LastOrDefault();
            return $"AS{asn}" + (string.IsNullOrEmpty(name) ? "" : " · " + name) + (p.Length > 1 ? " · " + p[1] : "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }
}

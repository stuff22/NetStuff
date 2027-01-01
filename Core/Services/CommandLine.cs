using NetStuff.Infrastructure;
using NetStuff.Services.Ssh;

namespace NetStuff.Services;

public enum CommandAction { Tool, Stop, Report }

/// <summary>Ein ausführbarer Vorschlag der Befehlszeile.</summary>
/// <param name="Title">Was passiert (übersetzt), z. B. „Ping: Fritzbox“</param>
/// <param name="Detail">Zusatz, z. B. „192.168.178.1 · Starten“</param>
/// <param name="Run">true = sofort starten, false = Werkzeug nur öffnen</param>
public sealed record AppCommand(string Title, string Detail, CommandAction Action, string Tool = null, string Target = null, bool Run = false);

/// <summary>Ein Ziel, das man beim Namen nennen kann (Favorit, SSH-Host, überwachtes Gerät). Tool = zugehöriges Werkzeug.</summary>
public sealed record NamedTarget(string Name, string Address, string Tool);

/// <summary>
/// Versteht kurze Befehle wie „ping fritzbox“, „zertifikat it-stuff.at“ oder „netzwerk scannen“ (Deutsch und Englisch) und liefert
/// Vorschläge, den besten zuerst. Reine Textauswertung ohne Oberfläche – dieselbe Grundlage ist für die Sprachsteuerung gedacht.
/// </summary>
public static class CommandLine
{
    private enum Takes { Nothing, Host, Url, Text }

    /// <param name="Run">Startet das Werkzeug ohne Ziel sinnvoll?</param>
    /// <param name="RunTarget">Mit Ziel sofort starten? Sonst wird das Ziel nur eingetragen.</param>
    private sealed record Spec(string Tool, Takes Takes, bool Run, bool RunTarget, params string[] Words);

    private static readonly Spec[] Specs =
    {
        new("dashboard", Takes.Nothing, false, false, "übersicht", "overview", "netzwerkkarte", "adapter"),
        new("projects", Takes.Nothing, false, false, "projekte", "projekt", "berichte", "projects", "reports"),
        new("history", Takes.Nothing, false, false, "verlauf", "favoriten", "history", "favorites"),
        new("ping", Takes.Host, false, true, "ping", "anpingen", "erreichbar", "reachable"),
        new("trace", Takes.Host, false, true, "traceroute", "tracert", "trace", "route"),
        new("mtu", Takes.Host, false, true, "path mtu", "mtu"),
        new("portscan", Takes.Host, false, true, "portscan", "port scan", "port scanner", "ports"),
        new("speed", Takes.Nothing, true, false, "speedtest", "speed test", "speed", "bandbreite", "internetgeschwindigkeit", "bandwidth"),
        new("monitor", Takes.Host, false, false, "überwachung", "überwachen", "überwache", "monitoring", "monitor"),
        new("ssh", Takes.Host, false, true, "ssh", "verbinden", "verbinde", "connect"),
        new("netscan", Takes.Text, true, true, "netzwerkscanner", "netzwerkscan", "netzwerk", "network scanner", "network scan", "network", "scan"),
        new("wlan", Takes.Nothing, true, false, "wlan", "wifi", "wi fi"),
        new("survey", Takes.Nothing, false, false, "wlan ausleuchtung", "ausleuchtung", "wi fi survey", "site survey", "survey"),
        new("lldp", Takes.Nothing, false, false, "lldp", "cdp", "switchport"),
        new("dhcp", Takes.Nothing, true, false, "dhcp"),
        new("snmp", Takes.Host, false, false, "snmp"),
        new("wol", Takes.Nothing, false, false, "wake on lan", "wol", "aufwecken", "wake"),
        new("subnet", Takes.Text, false, false, "subnetzrechner", "subnetz", "subnet calculator", "subnet", "cidr"),
        new("dns", Takes.Host, false, true, "dns checker", "dns"),
        new("domaincheck", Takes.Host, false, true, "domain check", "domaincheck", "domain"),
        new("resolver", Takes.Host, false, true, "resolver vergleich", "resolver"),
        new("whois", Takes.Host, false, true, "whois", "rdap", "inhaber"),
        new("mail", Takes.Host, false, true, "mail check", "mailcheck", "mail", "spf", "dkim", "dmarc"),
        new("mailheader", Takes.Nothing, false, false, "e mail header", "email header", "mail header", "mailheader"),
        new("blacklist", Takes.Host, false, true, "blacklist check", "blacklist", "dnsbl", "rbl", "spamhaus"),
        new("ssl", Takes.Host, false, true, "ssl", "tls", "zertifikat", "certificate"),
        new("http", Takes.Url, false, true, "http header", "security header", "http", "header"),
        new("cms", Takes.Url, false, true, "cms checker", "cms", "wordpress"),
        new("sitecopy", Takes.Url, false, false, "website kopierer", "website kopieren", "website copier", "copy website"),
        new("diskusage", Takes.Nothing, false, false, "speicher checker", "speicherplatz", "speicher", "festplatte", "disk usage", "disk"),
        new("exif", Takes.Nothing, false, false, "exif", "foto", "photo"),
        new("syscheck", Takes.Nothing, true, false, "system check", "systemcheck", "system"),
        new("privacy", Takes.Nothing, true, false, "vpn", "datenschutz", "lecktest", "dns leck", "privacy", "leak test"),
        new("news", Takes.Nothing, false, false, "neues", "changelog", "what's new"),
        new("settings", Takes.Nothing, false, false, "einstellungen", "settings"),
    };

    /// <summary>Wörter ohne eigene Bedeutung – „Starte bitte einen Ping auf …“ ist dasselbe wie „ping …“.</summary>
    private static readonly HashSet<string> Fillers = new(new[]
    {
        "bitte", "mal", "starte", "starten", "start", "prüfe", "prüfen", "check", "teste", "testen", "test", "scanne", "scannen", "run",
        "öffne", "öffnen", "open", "zeige", "zeig", "show", "auf", "für", "von", "zu", "mit", "nach", "das", "den", "die", "der", "dem", "einen", "ein", "eine",
        "to", "for", "of", "on", "the", "a", "please", "with", "ist", "is",
    }.Select(Fold));

    private static readonly HashSet<string> OpenWords = new(new[] { "öffne", "öffnen", "open", "zeige", "zeig", "show" }.Select(Fold));
    private static readonly HashSet<string> StopWords = new(new[] { "stopp", "stop", "abbrechen", "cancel" });
    private static readonly HashSet<string> ReportWords = new(new[] { "bericht", "zum bericht", "zum bericht hinzufügen", "add to report", "report" }.Select(Fold));
    /// <summary>Werkzeuge, deren Favoriten eine Host-Adresse enthalten (kein Bereich, kein Ordner).</summary>
    private static readonly HashSet<string> HostTools = Specs.Where(s => s.Takes is Takes.Host or Takes.Url).Select(s => s.Tool).ToHashSet();

    /// <summary>Stichwörter, die nur in einer Sprache vorkommen – der Erkenner spricht sonst englische Wörter deutsch aus und umgekehrt.</summary>
    private static readonly HashSet<string> EnglishOnly = new(new[] { "overview", "projects", "reports", "history", "favorites", "reachable", "bandwidth", "connect",
        "network scanner", "network scan", "network", "wi fi survey", "site survey", "survey", "wake", "subnet calculator", "certificate", "website copier", "copy website",
        "disk usage", "disk", "photo", "what's new", "settings", "monitoring", "route", "privacy", "leak test" });
    private static readonly HashSet<string> GermanOnly = new(new[] { "übersicht", "netzwerkkarte", "projekte", "projekt", "berichte", "verlauf", "favoriten", "anpingen",
        "erreichbar", "bandbreite", "internetgeschwindigkeit", "überwachung", "überwachen", "überwache", "verbinden", "verbinde", "netzwerkscanner", "netzwerkscan", "netzwerk",
        "wlan ausleuchtung", "ausleuchtung", "aufwecken", "subnetzrechner", "subnetz", "resolver vergleich", "inhaber", "zertifikat", "website kopierer", "website kopieren",
        "speicher checker", "speicherplatz", "speicher", "festplatte", "foto", "neues", "einstellungen", "datenschutz", "lecktest", "dns leck" });

    /// <summary>Wortschatz für die Sprachsteuerung: Werkzeuge mit Stichwörtern, benannte Ziele und zuletzt verwendete Adressen.</summary>
    /// <param name="recent">Zuletzt verwendete Ziele – so wird auch „it-stuff.at“ erkannt, ohne dass es ein Favorit ist</param>
    public static SpeechVocabulary Vocabulary(IReadOnlyDictionary<string, string> tools, IReadOnlyList<NamedTarget> targets, IEnumerable<string> recent = null)
    {
        var other = L.IsGerman ? EnglishOnly : GermanOnly;
        return new SpeechVocabulary(L.IsGerman,
            Specs.Where(s => tools.ContainsKey(s.Tool)).SelectMany(s => s.Words.Where(w => !other.Contains(w)).Append(L.T(tools[s.Tool]))),
            targets.Select(Label).Concat(targets.Select(t => t.Address)).Concat(recent ?? []));
    }

    /// <summary>Alle Ziele mit Namen: Favoriten, SSH-Hosts und überwachte Geräte (UI-Thread).</summary>
    public static List<NamedTarget> LoadTargets()
    {
        var list = new List<NamedTarget>();
        list.AddRange(HistoryStore.Favorites.Where(f => !string.IsNullOrWhiteSpace(f.Target)).Select(f => new NamedTarget(f.Name ?? "", f.Target, f.Tool)));
        list.AddRange(SshStore.Hosts.Where(h => !string.IsNullOrWhiteSpace(h.Host)).Select(h => new NamedTarget(h.Display, h.Address, "ssh")));
        list.AddRange(MonitorService.Targets.Where(t => !string.IsNullOrWhiteSpace(t.Target)).Select(t => new NamedTarget(t.Name ?? "", t.Target, "monitor")));
        return list;
    }

    /// <param name="tools">Auf diesem Gerät verfügbare Werkzeuge: Schlüssel → Titel (deutsch)</param>
    /// <param name="recent">Zuletzt ausgeführt (Werkzeug, Ziel) – Vorschläge bei leerer Eingabe</param>
    public static List<AppCommand> Suggest(string input, IReadOnlyDictionary<string, string> tools, IReadOnlyList<NamedTarget> targets,
        IEnumerable<(string Tool, string Target)> recent = null, int max = 8)
    {
        var result = new List<AppCommand>();
        void Tool(string tool, string target, bool run, string name = null)
        {
            if (!tools.TryGetValue(tool, out var title)) return;
            title = L.T(title);
            target ??= "";
            name = string.IsNullOrWhiteSpace(name) ? target : name;
            var action = L.T(run ? "Starten" : "Öffnen");
            result.Add(new AppCommand(target == "" ? title : $"{title}: {name}", name != target ? $"{target} · {action}" : action, CommandAction.Tool, tool, target, run));
        }

        var words = Split(input);
        if (words.Count == 0)
        {
            foreach (var (tool, target) in recent ?? []) Tool(tool, target, HostTools.Contains(tool) && target != "");
            return Finish(result, max);
        }

        var folded = words.Select(Fold).ToList();
        var whole = string.Join(" ", folded);
        if (StopWords.Contains(whole)) result.Add(new AppCommand(L.T("Stopp"), L.T("Laufenden Test anhalten"), CommandAction.Stop));
        if (ReportWords.Contains(whole)) result.Add(new AppCommand(L.T("Zum Bericht"), L.T("Ergebnis ins aktive Projekt übernehmen"), CommandAction.Report));

        var (spec, from, count) = FindTool(folded, tools);
        if (spec != null)
        {
            var rest = words.Where((_, i) => i < from || i >= from + count).ToList();
            bool openOnly = rest.Any(w => OpenWords.Contains(Fold(w)));
            // Ein Wort allein kann auch ein Name sein („ping test“) – Füllwörter zählen nur neben anderen Wörtern oder ohne passendes Ziel
            var name = rest.Where(w => !Fillers.Contains(Fold(w))).ToList();
            if (name.Count == 0 && spec.Takes != Takes.Nothing && Matches(string.Join(" ", rest), targets).Any()) name = rest;

            if (spec.Takes != Takes.Nothing && name.Count > 0)
            {
                bool run = spec.RunTarget && !openOnly;
                var addresses = name.Where(LooksLikeAddress).ToList();
                if (spec.Takes == Takes.Text) { if (addresses.Count > 0) Tool(spec.Tool, addresses[0], run); }
                else if (addresses.Count > 0)
                    Tool(spec.Tool, spec.Tool == "ping" ? string.Join(", ", addresses.Select(a => a.Trim(',', ';'))) : Adapt(spec, addresses[0]), run);
                else
                {
                    foreach (var t in Matches(string.Join(" ", name), targets)) Tool(spec.Tool, Adapt(spec, t.Address), run, Label(t));
                    // Namen im lokalen Netz sind oft ein einzelnes Wort („ping nas“)
                    if (name.Count == 1) Tool(spec.Tool, name[0], run);
                }
            }
            if (spec.Run && !openOnly) Tool(spec.Tool, "", true);
            Tool(spec.Tool, "", false);
        }

        // Nur ein Name oder eine Adresse, ohne Werkzeug
        foreach (var t in Matches(string.Join(" ", words), targets))
        {
            bool runsOwn = t.Tool != null && Specs.FirstOrDefault(s => s.Tool == t.Tool) is { RunTarget: true };
            if (runsOwn) Tool(t.Tool, t.Address, true, Label(t));
            if (t.Tool != "ping" && (t.Tool == null || HostTools.Contains(t.Tool))) Tool("ping", NetUtil.CleanHost(StripUser(t.Address)), true, Label(t));
        }
        if (spec == null && words.Count == 1 && LooksLikeAddress(words[0]))
        {
            var a = words[0];
            var order = a.Contains("://") ? new[] { "http", "ssl", "cms", "ping", "dns" }
                : System.Net.IPAddress.TryParse(a, out _) ? new[] { "ping", "portscan", "trace", "ssh", "whois", "blacklist" }
                : a.Contains('/') ? new[] { "netscan", "subnet" }
                : a.Contains('@') ? new[] { "ssh", "mail" }
                : new[] { "ping", "domaincheck", "dns", "ssl", "http", "mail", "trace", "whois" };
            foreach (var key in order)
                if (Specs.First(s => s.Tool == key) is var s) Tool(key, s.Tool == "mail" && a.Contains('@') ? a[(a.LastIndexOf('@') + 1)..] : Adapt(s, a), s.RunTarget);
        }

        // Noch nicht fertig getippt: Werkzeuge, deren Name oder Stichwort so beginnt
        if (whole.Length >= 2)
            foreach (var s in Specs.Where(s => tools.ContainsKey(s.Tool)))
                if (s.Words.Select(Fold).Append(Fold(L.T(tools[s.Tool]))).Any(w => w.StartsWith(whole) || w.Contains(" " + whole)))
                    Tool(s.Tool, "", false);
        return Finish(result, max);
    }

    private static List<AppCommand> Finish(List<AppCommand> list, int max) =>
        list.DistinctBy(c => (c.Action, c.Tool, (c.Target ?? "").ToLowerInvariant(), c.Run)).Take(max).ToList();

    /// <summary>Längstes bekanntes Stichwort in der Eingabe („wlan ausleuchtung“ vor „wlan“); bei Gleichstand das erste.</summary>
    private static (Spec Spec, int From, int Count) FindTool(List<string> words, IReadOnlyDictionary<string, string> tools)
    {
        (Spec Spec, int From, int Count) best = (null, 0, 0);
        foreach (var s in Specs.Where(s => tools.ContainsKey(s.Tool)))
            foreach (var phrase in s.Words.Append(L.T(tools[s.Tool])))
            {
                var p = Fold(phrase).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; p.Length > 0 && i + p.Length <= words.Count; i++)
                    if (words.Skip(i).Take(p.Length).SequenceEqual(p))
                    {
                        if (p.Length > best.Count || (p.Length == best.Count && i < best.From)) best = (s, i, p.Length);
                        break;
                    }
            }
        return best;
    }

    /// <summary>Passende Ziele: genauer Name vor Namensanfang vor Teil des Namens oder der Adresse.</summary>
    private static IEnumerable<NamedTarget> Matches(string text, IReadOnlyList<NamedTarget> targets)
    {
        var q = Fold(text);
        if (q.Length < 2) return [];
        int Score(NamedTarget t)
        {
            var n = Fold(t.Name);
            return n == q || Fold(t.Address) == q ? 0 : n.StartsWith(q) ? 1 : (" " + n).Contains(" " + q) ? 2 : n.Contains(q) || Fold(t.Address).Contains(q) ? 3 : -1;
        }
        return targets.Select(t => (T: t, S: Score(t))).Where(x => x.S >= 0).OrderBy(x => x.S).Select(x => x.T).Take(5);
    }

    /// <summary>Favoriten heißen von selbst „Ping: 10.0.0.1“ – ohne den Werkzeugnamen anzeigen.</summary>
    private static string Label(NamedTarget t) =>
        t.Name.EndsWith(": " + t.Address, StringComparison.OrdinalIgnoreCase) || t.Name == "" ? t.Address : t.Name;

    private static string Adapt(Spec s, string address) =>
        s.Tool == "ssh" ? address.Contains("://") ? NetUtil.CleanHost(address) : address
        : s.Tool == "ping" && address.Contains(',') ? address
        : s.Takes == Takes.Host ? NetUtil.CleanHost(StripUser(address))
        : address;

    private static string StripUser(string address) =>
        address.Contains("://") ? address : address[(address.LastIndexOf('@') + 1)..];

    private static bool LooksLikeAddress(string word) =>
        word.Contains("://") || System.Net.IPAddress.TryParse(word.Trim(',', ';'), out _)
        || System.Text.RegularExpressions.Regex.IsMatch(word, @"^[^\s.]+(\.[^\s.]+)+[,;]?$");

    /// <summary>Wörter der Eingabe; Satzzeichen am Ende entfallen (Diktat setzt gern einen Punkt).</summary>
    private static List<string> Split(string input) =>
        (input ?? "").Trim().TrimEnd('.', '!', '?').Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>Vergleichsform: klein, Umlaute ausgeschrieben, Bindestriche und Sonderzeichen als Leerzeichen.</summary>
    private static string Fold(string s)
    {
        s = (s ?? "").ToLowerInvariant().Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss");
        return string.Join(" ", s.Split(new[] { ' ', '-', '/', '&', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries));
    }
}

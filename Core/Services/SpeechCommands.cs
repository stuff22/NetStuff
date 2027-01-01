using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>
/// Sprachsteuerung: Wortschatz und Befehlsgrammatik für die Spracherkennung sowie die Übersetzung des Gehörten in einen
/// Text für die Befehlszeile („ping zehn punkt null punkt null punkt eins“ → „ping 10.0.0.1“).
/// Freies Diktat taugt für kurze Fachbefehle nicht („ping fritzbox“ wird zu „King Fritz Box“) – daher eine feste Grammatik
/// aus Werkzeugen, bekannten Namen, IP-Adressen und Domains.
/// </summary>
public sealed class SpeechVocabulary
{
    private readonly Dictionary<string, string> _written = new();   // Sprechform (klein) → Schreibweise
    private readonly List<string> _tools;
    private readonly List<string> _names = new();

    public bool German { get; }
    public string Culture => German ? "de-DE" : "en-US";

    /// <summary>Endungen, die am Ende einer Domain erkannt werden; Wert = weitere Sprechformen.</summary>
    private static readonly (string Tld, string Spoken)[] Tlds =
    {
        ("at", "A T"), ("de", "D E"), ("ch", "C H"), ("com", "com"), ("net", "net"), ("org", "org"), ("eu", "E U"), ("info", "info"),
        ("io", "I O"), ("biz", "biz"), ("it", "I T"), ("li", "L I"), ("local", "local"), ("lan", "lan"),
    };

    /// <summary>Fachwörter, die der Erkenner nach Schrift falsch ausspricht – Sprechform → Schreibweise.</summary>
    private static readonly (string Spoken, string Written)[] Aliases =
    {
        ("W LAN", "wlan"), ("weh lahn", "wlan"), ("weh länn", "wlan"), ("wehk onn länn", "wake on lan"), ("wäjk onn lahn", "wake on lan"), ("hu is", "whois"), ("who is", "whois"), ("wi fi", "wifi"), ("wai fai", "wifi"),
    };

    /// <summary>Übliche Testziele, auch wenn sie noch nie verwendet wurden (nur Wörter für den Erkenner, es wird nichts abgefragt).</summary>
    private static readonly string[] CommonSites = { "google.com", "google.at", "google.de", "microsoft.com", "cloudflare.com", "orf.at", "heise.de" };

    private static readonly string[] Units = { "null", "eins", "zwei", "drei", "vier", "fünf", "sechs", "sieben", "acht", "neun", "zehn", "elf", "zwölf",
        "dreizehn", "vierzehn", "fünfzehn", "sechzehn", "siebzehn", "achtzehn", "neunzehn" };
    private static readonly string[] Tens = { "", "", "zwanzig", "dreißig", "vierzig", "fünfzig", "sechzig", "siebzig", "achtzig", "neunzig" };
    private static readonly string[] UnitsEn = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
        "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen" };
    private static readonly string[] TensEn = { "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };

    private static readonly string[] Lead = { "starte", "starte bitte", "bitte", "öffne", "zeige", "prüfe", "teste", "scanne", "überwache" };
    private static readonly string[] LeadEn = { "start", "please", "please start", "open", "show", "show me", "check", "test", "run", "scan" };
    private static readonly string[] Link = { "auf", "für", "von", "zu", "mit", "nach", "zum", "zur", "vom", "den", "die", "das", "der", "einen", "ein", "eine",
        "auf die", "auf den", "auf das", "für die", "für den", "für das", "von der", "mit der", "mit dem", "zu der", "zu dem" };
    private static readonly string[] LinkEn = { "to", "for", "of", "on", "the", "a", "with", "to the", "for the", "of the", "on the", "with the" };
    private static readonly string[] Tail = { "starten", "öffnen", "prüfen", "testen", "scannen", "anzeigen", "bitte" };
    private static readonly string[] TailEn = { "start", "open", "check", "test", "please" };

    /// <summary>Zahlwort → Zahl (0–999, beide Sprachen und übliche Varianten).</summary>
    private static readonly Dictionary<string, int> Numbers = BuildNumbers();

    /// <param name="tools">Werkzeugnamen und Stichwörter</param>
    /// <param name="names">Bekannte Namen und Adressen (Favoriten, SSH-Hosts, überwachte Geräte, zuletzt verwendete Ziele)</param>
    public SpeechVocabulary(bool german, IEnumerable<string> tools, IEnumerable<string> names)
    {
        German = german;
        _tools = tools.Select(Spoken).Where(t => t.Length > 1).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var tool in _tools.ToList())
        {
            if (Spelled(tool) is { } letters && _written.TryAdd(letters.ToLowerInvariant(), tool)) _tools.Add(letters);
            foreach (var (spoken, written) in Aliases)
                if (Regex.IsMatch(tool, $@"\b{written}\b", RegexOptions.IgnoreCase) && Regex.Replace(tool, $@"\b{written}\b", spoken, RegexOptions.IgnoreCase) is var alias
                    && !alias.Equals(tool, StringComparison.OrdinalIgnoreCase) && _written.TryAdd(alias.ToLowerInvariant(), tool)) _tools.Add(alias);
        }
        foreach (var name in names.Concat(CommonSites).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()))
            foreach (var form in SpokenForms(name))
                if (form.Length > 1 && _names.Count < 600 && _written.TryAdd(form.ToLowerInvariant(), name)) _names.Add(form);
    }

    /// <summary>Alle Begriffe als Liste – für Erkenner, die statt einer Grammatik nur Hinweise annehmen (Apple: contextualStrings, höchstens 100).</summary>
    public IReadOnlyList<string> Hints => _written.Values.Distinct().Take(60).Concat(_tools).Take(100).ToList();

    private string Dot => German ? "punkt" : "dot";

    /// <summary>„SRV-DC01“ → „SRV DC 01“: Sonderzeichen weg, Buchstaben und Ziffern getrennt.</summary>
    private static string Spoken(string s)
    {
        s = Regex.Replace(s ?? "", @"[^\p{L}\p{N}]+", " ");
        s = Regex.Replace(s, @"(?<=\p{L})(?=\p{N})|(?<=\p{N})(?=\p{L})", " ");
        return s.Trim();
    }

    /// <summary>„DNS prüfen“ → „D N S prüfen“, „SRV DC 01“ → „S R V D C 0 1“; null = nichts zu buchstabieren.</summary>
    private static string Spelled(string s)
    {
        var t = Regex.Replace(s, @"\b(?:[b-df-hj-np-tv-xz]{2,5}|\p{Lu}{2,4}|0\d+)\b", m => string.Join(" ", m.Value.ToUpperInvariant().ToCharArray()),
            RegexOptions.None);
        return t == s ? null : t;
    }

    private IEnumerable<string> SpokenForms(string name)
    {
        // IP-Adressen erkennt die Grammatik von selbst, Bereiche und Pfade spricht niemand aus
        if (System.Net.IPAddress.TryParse(name, out _) || name.Contains(',') || Regex.IsMatch(name, @"^[\d./:]+$")) yield break;
        var host = Regex.Match(name, @"^(?:[a-z]+://)?(?:[^@/\s]+@)?([\w-]+(?:\.[\w-]+)*\.[a-z]{2,})(?::\d+)?(?:/.*)?$", RegexOptions.IgnoreCase);
        if (!host.Success)
        {
            var spoken = Spoken(name);
            yield return spoken;
            if (Spelled(spoken) is { } letters) yield return letters;
            yield break;
        }
        var labels = host.Groups[1].Value.Split('.');
        if (labels.Length > 2 && labels[0].Equals("www", StringComparison.OrdinalIgnoreCase)) labels = labels[1..];
        var minus = German ? " minus " : " dash ";
        var tld = Tlds.FirstOrDefault(t => t.Tld.Equals(labels[^1], StringComparison.OrdinalIgnoreCase)).Spoken ?? labels[^1];
        foreach (var hyphen in labels.Any(l => l.Contains('-')) ? new[] { " ", minus } : [" "])
        {
            var body = string.Join($" {Dot} ", labels[..^1].Select(l => string.Join(hyphen, l.Split('-').Select(Spoken))));
            yield return $"{body} {Dot} {tld}";
            if (!tld.Equals(labels[^1], StringComparison.OrdinalIgnoreCase)) yield return $"{body} {Dot} {labels[^1]}";
        }
        // ohne Endung: „ping it stuff“
        if (labels.Length == 2 && labels[0].Length > 3) yield return Spoken(labels[0]);
    }

    /* ------------------------------------------------------------------ Grammatik */

    /// <summary>Befehlsgrammatik (W3C SRGS 1.0), z. B. für die Windows-Spracherkennung.</summary>
    /// <param name="freeDomains">
    /// false: Werkzeuge, bekannte Namen, IP-Adressen (treffsicher). true: nur Werkzeug + beliebige Domain über das Diktat des Erkenners –
    /// ungenauer und deshalb als zweiter Versuch gedacht, wenn die erste Grammatik nichts versteht.
    /// </param>
    public string ToSrgs(bool freeDomains = false)
    {
        var sb = new StringBuilder();
        static string Item(string s) => $"<item>{SecurityElement.Escape(s)}</item>";
        void List(string id, IEnumerable<string> items) =>
            sb.Append($"<rule id=\"{id}\"><one-of>{string.Concat(items.Distinct(StringComparer.OrdinalIgnoreCase).Select(Item))}</one-of></rule>\n");
        static string Ref(string id, bool optional = false) => $"<item{(optional ? " repeat=\"0-1\"" : "")}><ruleref uri=\"#{id}\"/></item>";

        sb.Append($"<grammar version=\"1.0\" xml:lang=\"{Culture}\" root=\"command\" xmlns=\"http://www.w3.org/2001/06/grammar\">\n");
        string lead = Ref("lead", true), link = Ref("link", true), tail = Ref("tail", true), tool = Ref("tool"), target = Ref("target");
        List("lead", German ? Lead : LeadEn);
        List("link", German ? Link : LinkEn);
        List("tail", German ? Tail : TailEn);
        List("tool", _tools);
        if (freeDomains)
        {
            sb.Append($"<rule id=\"command\" scope=\"public\"><item repeat=\"0-1\">{lead}{link}{tool}{link}</item>")
              .Append($"<item><ruleref uri=\"grammar:dictation\" type=\"application/srgs+xml\"/></item>{Item(Dot)}{Ref("tld")}{tail}</rule>\n");
            List("tld", Tlds.SelectMany(t => new[] { t.Spoken, t.Tld }).Concat(new[] { "gv", "co", "or", "ac" }.Select(s => $"{s[0]} {s[1]} {Dot} A T".ToUpperInvariant().Replace(Dot.ToUpperInvariant(), Dot))));
            return sb.Append("</grammar>").ToString();
        }
        sb.Append("<rule id=\"command\" scope=\"public\"><one-of>")
          .Append($"<item>{lead}{link}{tool}{tail}</item>")
          .Append($"<item>{lead}{link}{tool}{link}{target}{tail}</item>")
          .Append($"<item>{lead}{link}{target}{link}{tool}</item>")
          .Append($"<item>{target}</item>")
          .Append(string.Concat((German ? new[] { "stopp", "abbrechen", "zum bericht", "bericht" } : ["stop", "cancel", "add to report", "report"]).Select(Item)))
          .Append("</one-of></rule>\n");
        sb.Append($"<rule id=\"target\"><one-of>{(_names.Count > 0 ? Ref("name") : "")}{Ref("ip")}</one-of></rule>\n");
        if (_names.Count > 0) List("name", _names);

        var dot = Item(Dot);
        var words = Numbers.Where(n => n.Value <= 255 && IsGermanNumber(n.Key) == German).Select(n => n.Key).ToList();
        var octet = Ref("octet");
        sb.Append($"<rule id=\"ip\">{octet}{dot}{octet}{dot}{octet}{dot}{octet}</rule>\n");
        sb.Append($"<rule id=\"octet\"><one-of>{Ref("number")}<item repeat=\"2-3\"><ruleref uri=\"#digit\"/></item></one-of></rule>\n");
        List("number", words);
        List("digit", words.Where(w => Numbers[w] < 10));
        return sb.Append("</grammar>").ToString();
    }

    /* ------------------------------------------------------------------ Gehörtes → Befehl */

    /// <summary>Macht aus dem Gehörten den Text für die Befehlszeile: bekannte Namen in ihrer Schreibweise, Adressen in Ziffern.</summary>
    public string ToCommand(string heard)
    {
        var words = (heard ?? "").Trim().TrimEnd('.', '!', '?').Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ToList();
        // Bekannte Namen und Fachwörter, an jeder Stelle die längste Form. „it stuff punkt com“ ist nicht der bekannte Name „it stuff“,
        // daher darf kein Trenner angrenzen.
        var result = new List<string>();
        var open = new List<string>();
        for (int i = 0; i < words.Count;)
        {
            int len = Math.Min(words.Count - i, 14);
            string written = null;
            bool afterSeparator = i > 0 && (Dots.Contains(words[i - 1]) || Hyphens.Contains(words[i - 1]));
            for (; len > 0 && !afterSeparator; len--)
                if ((i + len == words.Count || !(Dots.Contains(words[i + len]) || Hyphens.Contains(words[i + len])))
                    && _written.TryGetValue(string.Join(" ", words.Skip(i).Take(len)).ToLowerInvariant(), out written)) break;
            if (written == null) { open.Add(words[i++]); continue; }
            result.Add(Addresses(open));
            open.Clear();
            result.Add(written);
            i += len;
        }
        result.Add(Addresses(open));
        return string.Join(" ", result.Where(s => s != ""));
    }

    private static readonly HashSet<string> Dots = new(StringComparer.OrdinalIgnoreCase) { "punkt", "dot", "point", "." };
    private static readonly HashSet<string> Hyphens = new(StringComparer.OrdinalIgnoreCase) { "minus", "bindestrich", "strich", "dash", "hyphen", "-" };

    /// <summary>„zehn punkt null punkt null punkt eins“ → „10.0.0.1“, „i t minus stuff punkt a t“ → „it-stuff.at“. Ohne „punkt“ bleibt alles, wie es ist.</summary>
    internal static string Addresses(IEnumerable<string> input)
    {
        // Manche Erkenner schreiben den Punkt schon ans Wort („192.“, „Google. Com“) – wieder trennen
        // („O. R. F.“ ist dagegen buchstabiert, dort trennt der Punkt nichts)
        var words = input.SelectMany(w => Regex.IsMatch(w, @"^\p{L}\.$") ? new[] { w[..1] } : Regex.IsMatch(w, @"^\w[\w-]*\.$") ? [w[..^1], "."] : [w]).ToList();
        if (!words.Any(Dots.Contains)) return string.Join(" ", words);

        // Anfang und Ende der Adresse: um jeden Trenner herum ein Stück; Einzelbuchstaben und Zahlwörter gehören zusammen
        bool Sep(int i) => i >= 0 && i < words.Count && (Dots.Contains(words[i]) || Hyphens.Contains(words[i]));
        bool Small(int i) => i >= 0 && i < words.Count && !Sep(i) && (words[i].Length == 1 || Numbers.ContainsKey(words[i].ToLowerInvariant()) || words[i].Equals("hundred", StringComparison.OrdinalIgnoreCase) || words[i].All(char.IsDigit));
        int first = words.FindIndex(Dots.Contains), last = words.FindLastIndex(Dots.Contains);
        int from = first, to = last;
        while (from > 0)
        {
            if (Sep(from)) { from--; if (Small(from)) while (Small(from - 1)) from--; }
            else if (Sep(from - 1)) from--;
            else break;
        }
        while (to < words.Count - 1)
        {
            if (Sep(to)) { to++; if (Small(to)) while (Small(to + 1)) to++; }
            else if (Sep(to + 1)) to++;
            else break;
        }

        // „hundertzweiundneunzig“ klingt fast wie „hundertzweiunddreißig“; vor „168“ ist immer das private Netz gemeint
        for (int i = from; i + 2 <= to; i++)
            if (words[i].EndsWith("hundertzweiunddreißig", StringComparison.OrdinalIgnoreCase) && Dots.Contains(words[i + 1]) && words[i + 2].EndsWith("hundertachtundsechzig", StringComparison.OrdinalIgnoreCase))
                words[i] = "hundertzweiundneunzig";

        var address = new StringBuilder();
        for (int i = from; i <= to; i++)
        {
            if (Dots.Contains(words[i])) address.Append('.');
            else if (Hyphens.Contains(words[i])) address.Append('-');
            else
            {
                int end = i;
                while (end < to && !Sep(end + 1)) end++;
                address.Append(Label(words.GetRange(i, end - i + 1)));
                i = end;
            }
        }
        return string.Join(" ", words.Take(from).Append(address.ToString()).Concat(words.Skip(to + 1)));
    }

    /// <summary>Ein Stück zwischen zwei Trennern: Ziffern und Buchstaben aneinander, Zahlwörter als Ziffern („one ninety two“ → 192).</summary>
    private static string Label(List<string> parts)
    {
        // „one hundred sixty eight“, „one ninety two“
        if (Numbers.TryGetValue(string.Join(" ", parts).ToLowerInvariant(), out var whole)) return whole.ToString();
        var sb = new StringBuilder();
        int tens = 0;   // offener Zehner („ninety“ + „two“)
        foreach (var p in parts)
        {
            if (!Numbers.TryGetValue(p.ToLowerInvariant(), out var n)) { sb.Append(p.ToLowerInvariant()); tens = 0; continue; }
            if (tens > 0 && n is > 0 and < 10) { sb.Remove(sb.Length - 1, 1).Append(n); tens = 0; continue; }
            sb.Append(n);
            tens = n is >= 20 and < 100 && n % 10 == 0 ? n : 0;
        }
        return sb.ToString();
    }

    private static bool IsGermanNumber(string word) => GermanNumbers.Contains(word);
    private static HashSet<string> GermanNumbers;

    private static Dictionary<string, int> BuildNumbers()
    {
        var de = new Dictionary<string, int>();
        for (int n = 0; n <= 255; n++)
        {
            string Below100(int k) => k < 20 ? Units[k] : (k % 10 == 0 ? "" : (k % 10 == 1 ? "ein" : Units[k % 10]) + "und") + Tens[k / 10];
            var rest = n % 100 == 0 ? "" : Below100(n % 100);
            if (n < 100) de.TryAdd(n == 0 ? "null" : rest, n);
            else
            {
                de.TryAdd((n / 100 == 1 ? "ein" : Units[n / 100]) + "hundert" + rest, n);
                if (n < 200) de.TryAdd("hundert" + rest, n);
            }
        }
        de["zwo"] = 2;
        GermanNumbers = de.Keys.ToHashSet();

        var all = new Dictionary<string, int>(de);
        for (int n = 0; n <= 255; n++)
        {
            string Below100(int k) => k < 20 ? UnitsEn[k] : TensEn[k / 10] + (k % 10 == 0 ? "" : " " + UnitsEn[k % 10]);
            if (n < 100) { all.TryAdd(Below100(n), n); continue; }
            var rest = n % 100;
            all.TryAdd(UnitsEn[n / 100] + " hundred" + (rest == 0 ? "" : " " + Below100(rest)), n);
            if (rest > 9) all.TryAdd(UnitsEn[n / 100] + " " + Below100(rest), n);
        }
        all["oh"] = 0;
        return all;
    }
}

/// <summary>Einmal zuhören und den Text für die Befehlszeile liefern – gemeinsamer Ablauf der Windows- und der Avalonia-Oberfläche.</summary>
public static class SpeechInput
{
    public static bool IsAvailable => Platform.Speech != null;

    /// <summary>Wortschatz aus Werkzeugen, benannten Zielen und den zuletzt verwendeten Adressen (UI-Thread).</summary>
    public static SpeechVocabulary Vocabulary(IReadOnlyDictionary<string, string> tools, IReadOnlyList<NamedTarget> targets) =>
        CommandLine.Vocabulary(tools, targets, HistoryStore.History.Select(h => h.Target).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().Take(200).ToList());

    /// <returns>Text = Befehl oder ""; Message = übersetzter Hinweis für die Oberfläche; beides null = abgebrochen</returns>
    public static async Task<(string Text, string Message)> ListenAsync(SpeechVocabulary vocabulary, Action<string> partial, CancellationToken ct)
    {
        try
        {
            var heard = await Platform.Speech.ListenAsync(vocabulary, p => partial?.Invoke(vocabulary.ToCommand(p)), ct);
            if (ct.IsCancellationRequested) return (null, null);
            var text = vocabulary.ToCommand(heard);
            return text != "" ? (text, L.T(OperatingSystem.IsIOS() ? "Verstanden – zum Starten den Vorschlag antippen." : "Verstanden – Enter startet den markierten Vorschlag."))
                : ("", L.T("Nicht verstanden. Zuerst das Werkzeug, dann das Ziel nennen, zum Beispiel „ping fritzbox“."));
        }
        catch (OperationCanceledException) { return (null, null); }
        catch (SpeechException ex) { return ("", L.T(ex.Message)); }
        catch (Exception ex) { return ("", NetUtil.ErrorText(ex)); }
    }
}

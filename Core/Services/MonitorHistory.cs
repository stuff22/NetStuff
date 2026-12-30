using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>Eine Stunde Überwachung eines Ziels (Zeiten in UTC, damit die Zeitumstellung nichts doppelt zählt).</summary>
public sealed class MonitorHour
{
    public DateTime Hour { get; set; }
    public int Checks { get; set; }
    public int Ok { get; set; }
    public double SumMs { get; set; }
    public double MaxMs { get; set; }
    /// <summary>Anzahl der Messungen in <see cref="SumMs"/>.</summary>
    public int Timed { get; set; }
}

/// <summary>Ein Ausfall. Beginn ist die erste fehlgeschlagene Prüfung, nicht erst der Alarm.</summary>
public sealed class MonitorOutage
{
    public DateTime Start { get; set; }
    /// <summary>Letzte Prüfung während des Ausfalls – gilt als Ende, wenn die Überwachung vorher beendet wurde.</summary>
    public DateTime Last { get; set; }
    public DateTime? End { get; set; }
    /// <summary>Überwachung endete während des Ausfalls; das wahre Ende ist unbekannt.</summary>
    public bool Cut { get; set; }
    public string Reason { get; set; } = "";

    [JsonIgnore] public string Name { get; set; }
    [JsonIgnore] public string StartText => Start.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
    [JsonIgnore] public string EndText => Cut ? L.T("unbekannt (Überwachung beendet)") : End is { } e ? e.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") : L.T("dauert an");
    [JsonIgnore] public TimeSpan Duration => (End ?? Last) - Start;
    [JsonIgnore] public string DurationText => (Cut ? "≥ " : "") + MonitorHistory.Format(Duration);
}

/// <summary>Verlauf eines Ziels.</summary>
public sealed class MonitorRecord
{
    public string Type { get; set; }
    public string Target { get; set; }
    public int Port { get; set; }
    public string Name { get; set; }
    public List<MonitorHour> Hours { get; set; } = new();
    public List<MonitorOutage> Outages { get; set; } = new();
    [JsonIgnore] internal bool Dirty { get; set; }

    /// <summary>Anteil erfolgreicher Prüfungen in %; null = im Zeitraum nicht überwacht.</summary>
    public double? Availability(TimeSpan range, DateTime utcNow)
    {
        var from = MonitorHistory.HourOf(utcNow - range);
        int checks = 0, ok = 0;
        for (int i = Hours.Count - 1; i >= 0 && Hours[i].Hour > from; i--) { checks += Hours[i].Checks; ok += Hours[i].Ok; }
        return checks == 0 ? null : 100.0 * ok / checks;
    }

    /// <summary>Mittlere Antwortzeit je Abschnitt: Wert, null = nur Ausfälle, NaN = nicht überwacht.</summary>
    public List<double?> Series(TimeSpan range, int points, DateTime utcNow)
    {
        var end = MonitorHistory.HourOf(utcNow).AddHours(1);
        var step = range / points;
        var sum = new double[points];
        var timed = new int[points];
        var checks = new int[points];
        foreach (var h in Hours)
        {
            int i = points - 1 - (int)Math.Floor((end - h.Hour - TimeSpan.FromTicks(1)) / step);
            if (i < 0 || i >= points) continue;
            sum[i] += h.SumMs;
            timed[i] += h.Timed;
            checks[i] += h.Checks;
        }
        return Enumerable.Range(0, points).Select(i => timed[i] > 0 ? sum[i] / timed[i] : checks[i] > 0 ? (double?)null : double.NaN).ToList();
    }
}

/// <summary>
/// Dauerhafter Verlauf der Überwachung: Stundenwerte und Ausfälle je Ziel, 90 Tage. Liegt nur auf diesem Gerät (DataDir/monitor),
/// denn jedes Gerät misst von einem anderen Standort. Zeiten ohne laufende Überwachung zählen weder als erreichbar noch als Ausfall.
/// Aufrufe kommen aus dem UI-Thread (wie <see cref="MonitorService"/>).
/// </summary>
public static class MonitorHistory
{
    public const int KeepDays = 90;

    /// <summary>Zeiträume im Diagramm (null = letzte Messungen seit dem Start) mit der Anzahl der Punkte.</summary>
    public static readonly (string Name, TimeSpan? Range, int Points)[] Ranges =
    {
        ("Live", null, 120), ("24 Stunden", TimeSpan.FromHours(24), 24), ("7 Tage", TimeSpan.FromDays(7), 84),
        ("30 Tage", TimeSpan.FromDays(30), 120), ("90 Tage", TimeSpan.FromDays(90), 90),
    };

    private const int KeepEvents = 500;
    private static readonly Dictionary<string, MonitorRecord> Records = new();
    private static DateTime _nextFlush = DateTime.MinValue;

    private static string Dir => Path.Combine(Platform.DataDir, "monitor");
    private static string EventsPath => Path.Combine(Dir, "events.json");

    internal static DateTime HourOf(DateTime utc) => new(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);

    private static string KeyOf(string type, string target, int port) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{type}|{target?.ToLowerInvariant()}|{(type is "TCP" or "TLS" ? port : 0)}")))[..16].ToLowerInvariant();

    /// <summary>Verlauf eines Ziels (wird beim ersten Zugriff geladen). Umbenennen behält ihn, ein anderes Ziel beginnt neu.</summary>
    public static MonitorRecord For(MonitorTarget t)
    {
        var key = KeyOf(t.Type, t.Target, t.Port);
        if (Records.TryGetValue(key, out var r)) return r;
        var path = Path.Combine(Dir, key + ".json");
        try { if (File.Exists(path)) r = JsonSerializer.Deserialize<MonitorRecord>(File.ReadAllText(path)); }
        catch (JsonException) { JsonStore.SetAside(path); }
        catch (IOException) { }
        r ??= new MonitorRecord();
        (r.Type, r.Target, r.Port, r.Name) = (t.Type, t.Target, t.Port, t.Name);
        r.Hours ??= new();
        r.Outages ??= new();
        // Net-Stuff wurde während eines Ausfalls beendet oder ist abgestürzt
        foreach (var o in r.Outages.Where(o => o.End == null && !o.Cut)) { o.Cut = true; r.Dirty = true; }
        return Records[key] = r;
    }

    public static void Add(MonitorTarget t, bool ok, double? ms, DateTime utcNow)
    {
        var r = For(t);
        r.Name = t.Name;
        var hour = HourOf(utcNow);
        var h = r.Hours.LastOrDefault();
        if (h == null || h.Hour < hour)
        {
            r.Hours.Add(h = new MonitorHour { Hour = hour });
            var oldest = utcNow.AddDays(-KeepDays);
            r.Hours.RemoveAll(x => x.Hour < oldest);
            r.Outages.RemoveAll(x => x.Last < oldest);
        }
        // Uhr zurückgestellt: in der letzten bekannten Stunde weiterzählen
        h.Checks++;
        if (ok) h.Ok++;
        if (ok && ms is { } v) { h.SumMs += v; h.Timed++; h.MaxMs = Math.Max(h.MaxMs, v); }
        if (!ok && Open(r) is { } o) o.Last = utcNow;
        r.Dirty = true;
    }

    private static MonitorOutage Open(MonitorRecord r) => r.Outages.LastOrDefault() is { End: null, Cut: false } o ? o : null;

    /// <param name="since">erste fehlgeschlagene Prüfung</param>
    public static void Down(MonitorTarget t, DateTime since, string reason, DateTime utcNow)
    {
        var r = For(t);
        if (Open(r) != null) return;
        r.Outages.Add(new MonitorOutage { Start = since, Last = utcNow, Reason = reason ?? "" });
        r.Dirty = true;
    }

    /// <returns>Dauer des beendeten Ausfalls oder null</returns>
    public static TimeSpan? Up(MonitorTarget t, DateTime utcNow)
    {
        var r = For(t);
        if (Open(r) is not { } o) return null;
        o.End = o.Last = utcNow;
        r.Dirty = true;
        return o.Duration;
    }

    /// <summary>Überwachung gestoppt: laufende Ausfälle mit unbekanntem Ende abschließen.</summary>
    public static void Stopped()
    {
        foreach (var r in Records.Values)
            if (Open(r) is { } o) { o.Cut = true; r.Dirty = true; }
    }

    /// <summary>Ausfälle der angegebenen Ziele, neueste zuerst.</summary>
    public static List<MonitorOutage> Outages(IEnumerable<MonitorTarget> targets) =>
        targets.SelectMany(t => For(t).Outages.Select(o => { o.Name = t.Name; return o; })).OrderByDescending(o => o.Start).ToList();

    /* ------------------------------------------------------------------ Speichern */

    /// <summary>Alle paar Minuten schreiben, nicht nach jeder Prüfung.</summary>
    /// <summary>Bei Ereignissen nicht erst in ein paar Minuten schreiben.</summary>
    internal static void Soon() => _nextFlush = DateTime.MinValue;

    public static void FlushIfDue(IEnumerable<MonitorEvent> events)
    {
        if (DateTime.UtcNow < _nextFlush) return;
        Flush(events);
    }

    public static void Flush(IEnumerable<MonitorEvent> events)
    {
        _nextFlush = DateTime.UtcNow.AddMinutes(3);
        foreach (var (key, r) in Records)
        {
            if (!r.Dirty) continue;
            try
            {
                JsonStore.WriteAtomic(Path.Combine(Dir, key + ".json"), JsonSerializer.Serialize(r));
                r.Dirty = false;
            }
            catch { }   // beim nächsten Mal erneut
        }
        try { JsonStore.WriteAtomic(EventsPath, JsonSerializer.Serialize(events.Take(KeepEvents))); } catch { }
    }

    public static List<MonitorEvent> LoadEvents()
    {
        try
        {
            // Verläufe entfernter Ziele aufräumen, sobald sie ohnehin abgelaufen wären
            if (Directory.Exists(Dir))
                foreach (var f in Directory.EnumerateFiles(Dir, "*.json").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-KeepDays)).ToList())
                    if (Path.GetFileNameWithoutExtension(f) is { Length: 16 } n && n.All(char.IsAsciiHexDigit)) File.Delete(f);
            return File.Exists(EventsPath) ? JsonSerializer.Deserialize<List<MonitorEvent>>(File.ReadAllText(EventsPath)) ?? new() : new();
        }
        catch (JsonException) { JsonStore.SetAside(EventsPath); }
        catch { }
        return new();
    }

    /// <summary>Nur für Tests: Speicher vergessen, damit neu von der Platte gelesen wird.</summary>
    internal static void Reset() => Records.Clear();

    /* ------------------------------------------------------------------ Ausgabe */

    public static string Percent(double? value) => value is not { } v ? "–" : v is < 100 and > 99.99 ? "99,99 %".Replace(',', CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator[0]) : $"{Math.Floor(v * 100) / 100:0.##} %";

    public static string Format(TimeSpan d) =>
        d.TotalDays >= 1 ? L.F("{0} T {1} Std", (int)d.TotalDays, d.Hours)
        : d.TotalHours >= 1 ? L.F("{0} Std {1} Min", (int)d.TotalHours, d.Minutes)
        : d.TotalMinutes >= 1 ? L.F("{0} Min {1} s", (int)d.TotalMinutes, d.Seconds)
        : L.F("{0} s", Math.Max(0, (int)d.TotalSeconds));

    /// <summary>Ausfälle und Stundenwerte als CSV (Semikolon, für Excel).</summary>
    public static string ToCsv(IReadOnlyCollection<MonitorTarget> targets)
    {
        var sb = new StringBuilder();
        // Zellen, die mit = + - @ beginnen, würde Excel als Formel ausführen – Namen und Antworten können von fremden Systemen stammen
        static string Q(string s)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ");
            if (s.Length > 0 && "=+-@".Contains(s[0])) s = "'" + s;
            return s.IndexOfAny([';', '"']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
        void Row(params string[] cells) => sb.AppendLine(string.Join(";", cells.Select(Q)));

        Row(L.T("Ausfälle"));
        Row("Name", L.T("Ziel"), L.T("Beginn"), L.T("Ende"), L.T("Dauer"), L.T("Ursache"));
        foreach (var t in targets)
            foreach (var o in For(t).Outages) Row(t.Name, t.Display, o.StartText, o.EndText, o.DurationText, o.Reason);
        sb.AppendLine();
        Row(L.T("Stundenwerte"));
        Row("Name", L.T("Ziel"), L.T("Stunde"), L.T("Prüfungen"), L.T("Erfolgreich"), L.T("Verfügbarkeit"), L.T("Mittel (ms)"), L.T("Maximum (ms)"));
        foreach (var t in targets)
            foreach (var h in For(t).Hours)
                Row(t.Name, t.Display, h.Hour.ToLocalTime().ToString("dd.MM.yyyy HH:mm"), h.Checks.ToString(), h.Ok.ToString(), Percent(100.0 * h.Ok / Math.Max(1, h.Checks)),
                    h.Timed > 0 ? $"{h.SumMs / h.Timed:0.#}" : "", h.Timed > 0 ? $"{h.MaxMs:0.#}" : "");
        return sb.ToString();
    }
}

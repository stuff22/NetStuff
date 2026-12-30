using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

public class MonitorTarget : Bindable
{
    private string _status = L.T("Unbekannt"), _lastValue = "", _lastCheck = "", _since = "";
    private Level _level = Level.Info;

    public string Name { get; set; }
    public string Type { get; set; } = "Ping";      // Ping | TCP | HTTP | DNS | TLS
    public string Target { get; set; }
    public int Port { get; set; }
    public int IntervalSec { get; set; } = 30;
    public int Threshold { get; set; } = 3;
    public bool Enabled { get; set; } = true;

    [JsonIgnore] public string Status { get => _status; set { Set(ref _status, value); } }
    [JsonIgnore] public Level Level { get => _level; set => Set(ref _level, value); }
    [JsonIgnore] public string LastValue { get => _lastValue; set => Set(ref _lastValue, value); }
    [JsonIgnore] public string LastCheck { get => _lastCheck; set => Set(ref _lastCheck, value); }
    [JsonIgnore] public string Since { get => _since; set => Set(ref _since, value); }
    [JsonIgnore] public int Checks { get; set; }
    [JsonIgnore] public int Successes { get; set; }
    [JsonIgnore] public int Fails { get; set; }
    /// <summary>Warnung wurde schon gemeldet (ein einzelner Fehlversuch dazwischen soll sie nicht wiederholen).</summary>
    [JsonIgnore] internal bool Warned { get; set; }
    [JsonIgnore] public DateTime NextRun { get; set; }
    [JsonIgnore] public bool Running { get; set; }
    [JsonIgnore] public List<double?> History { get; } = new();
    [JsonIgnore] internal DateTime FirstFail { get; set; }
    /// <summary>Verfügbarkeit der letzten 24 Stunden bzw. 30 Tage aus dem dauerhaften Verlauf.</summary>
    [JsonIgnore] public string Availability => MonitorHistory.Percent(MonitorHistory.For(this).Availability(TimeSpan.FromHours(24), DateTime.UtcNow));
    [JsonIgnore] public string AvailabilityMonth => MonitorHistory.Percent(MonitorHistory.For(this).Availability(TimeSpan.FromDays(30), DateTime.UtcNow));
    [JsonIgnore] public string Display => Type switch
    {
        "TCP" => $"{Target}:{Port}",
        "TLS" => Port is 0 or 443 ? Target : $"{Target}:{Port}",
        _ => Target,
    };

    public void Touch() { Raise(nameof(Availability)); Raise(nameof(AvailabilityMonth)); }
}

public class MonitorEvent
{
    public DateTime Time { get; init; } = DateTime.Now;
    [JsonIgnore] public string TimeText => Time.ToString("dd.MM. HH:mm:ss");
    public string Name { get; init; }
    public string Message { get; init; }
    public Level Level { get; init; }
}

/// <summary>Überwacht Hosts/Dienste im Hintergrund und meldet Ausfälle per Systembenachrichtigung.</summary>
public static class MonitorService
{
    public static ObservableCollection<MonitorTarget> Targets { get; } = new(JsonStore.LoadList<MonitorTarget>("monitors.json"));
    public static ObservableCollection<MonitorEvent> Events { get; } = new(MonitorHistory.LoadEvents());
    public static bool IsRunning { get; private set; }
    public static event EventHandler Updated;

    private static CancellationTokenSource _cts;
    private static readonly HttpClient Http = CreateHttp(null);

    /// <param name="onCertificate">null = Zertifikate streng prüfen (Normalfall); sonst alles annehmen und Fehler melden</param>
    private static HttpClient CreateHttp(Action<X509Certificate2, SslPolicyErrors> onCertificate)
    {
        var ssl = new SslClientAuthenticationOptions();
        if (onCertificate != null)
            ssl.RemoteCertificateValidationCallback = (_, c, _, errors) =>
            {
                if (errors != SslPolicyErrors.None) onCertificate(c == null ? null : new X509Certificate2(c), errors);
                return true;
            };
        var h = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),   // sonst fiele ein Ablauf während der Verbindung nie auf
            SslOptions = ssl,
        })
        { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Net-Stuff-Monitor/1.0");
        return h;
    }

    static MonitorService() => MonitorAlerts.Notice += (text, level) => { AddEvent(L.T("Meldungen"), text, level); Updated?.Invoke(null, EventArgs.Empty); };

    /// <summary>Verlauf sofort sichern (vor dem Beenden).</summary>
    public static void Flush() => MonitorHistory.Flush(Events);

    public static void Save() => JsonStore.SaveList("monitors.json", Targets);

    public static async void Start()
    {
        if (IsRunning) return;
        IsRunning = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        AddEvent("Überwachung", L.T("Überwachung gestartet"), Level.Info);
        // Sonst fiele erst beim ersten Ausfall auf, dass keine Meldung hinausgehen kann (z. B. Kennwort nach Neustart nicht gespeichert)
        if (MonitorAlerts.Problem(MonitorAlerts.Settings) is { } problem) AddEvent(L.T("Meldungen"), L.T(problem), Level.Warn);
        foreach (var t in Targets) t.NextRun = DateTime.Now;
        while (!ct.IsCancellationRequested)
        {
            foreach (var t in Targets.Where(t => t.Enabled && !t.Running && t.NextRun <= DateTime.Now).ToList())
                _ = CheckAsync(t, ct);
            MonitorHistory.FlushIfDue(Events);
            try { await Task.Delay(1000, ct); } catch { break; }
        }
        IsRunning = false;
        AddEvent("Überwachung", L.T("Überwachung gestoppt"), Level.Info);
        // Der Zustand ist ab jetzt unbekannt; beim nächsten Start wird ein Ausfall neu erkannt und gemeldet
        MonitorHistory.Stopped();
        foreach (var t in Targets) { t.Fails = 0; t.Level = Level.Info; t.Status = L.T("Unbekannt"); }
        Flush();
        Updated?.Invoke(null, EventArgs.Empty);
    }

    public static void Stop() => _cts?.Cancel();

    /// <summary>Beim Programmstart: Überwachung beginnen, wenn so eingestellt.</summary>
    public static void AutoStart()
    {
        if (AppSettings.Current.MonitorAutoStart && Targets.Count > 0) Start();
    }

    /// <summary>Gesamtzustand für das Symbol im Infobereich: schlechtester Zustand aller Ziele, Info = läuft nicht oder noch kein Ergebnis.</summary>
    public static Level Overall =>
        !IsRunning ? Level.Info
        : Targets.Any(t => t.Level == Level.Bad) ? Level.Bad
        : Targets.Any(t => t.Level == Level.Warn) ? Level.Warn
        : Targets.Any(t => t.Level == Level.Ok) ? Level.Ok : Level.Info;

    public static string Summary => IsRunning
        ? L.F("Läuft · {0} Ziele · {1} gestört", Targets.Count, Targets.Count(t => t.Level == Level.Bad))
        : L.F("Gestoppt · {0} Ziele", Targets.Count);

    private static async Task CheckAsync(MonitorTarget t, CancellationToken ct)
    {
        t.Running = true;
        t.NextRun = DateTime.Now.AddSeconds(Math.Max(5, t.IntervalSec));
        (bool ok, double? ms, string value, bool warn) r;
        try { r = await RunCheck(t, ct); }
        catch (Exception ex) { r = (false, null, NetUtil.ErrorText(ex), false); }
        if (ct.IsCancellationRequested) { t.Running = false; return; }

        Record(t, r.ok, r.ms, r.value, r.warn, DateTime.Now);
        t.Running = false;
        Updated?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Ergebnis einer Prüfung verbuchen: Status, Verlauf, Benachrichtigung und Meldungen.</summary>
    internal static void Record(MonitorTarget t, bool ok, double? ms, string value, bool warn, DateTime now)
    {
        var utc = now.ToUniversalTime();
        MonitorHistory.Add(t, ok, ms, utc);
        t.Checks++;
        t.LastCheck = now.ToString("HH:mm:ss");
        t.LastValue = L.T(value);
        t.History.Add(ok ? ms : null);
        if (t.History.Count > 500) t.History.RemoveRange(0, 100);

        if (ok)
        {
            t.Successes++;
            var wasDown = t.Level == Level.Bad;
            t.Fails = 0;
            var newLevel = warn ? Level.Warn : Level.Ok;
            if (t.Level != newLevel || warn != t.Warned)
            {
                t.Since = now.ToString("dd.MM. HH:mm");
                if (wasDown)
                {
                    var lasted = MonitorHistory.Up(t, utc);
                    AddEvent(t.Name, lasted is { } d ? L.F("wieder erreichbar nach {0} ({1})", MonitorHistory.Format(d), t.LastValue) : L.F("wieder erreichbar ({0})", t.LastValue), Level.Ok);
                    MonitorAlerts.Enqueue(new(now, AlertKind.Up, t.Name, t.Display, (lasted is { } x ? L.F("Ausfall dauerte {0}", MonitorHistory.Format(x)) + " · " : "") + t.LastValue));
                    Notifier.Show(L.F("✓ {0} wieder erreichbar", t.Name), t.Display + " · " + t.LastValue);
                }
                else if (warn && !t.Warned)
                {
                    MonitorAlerts.Enqueue(new(now, AlertKind.Warning, t.Name, t.Display, t.LastValue));
                    AddEvent(t.Name, L.F("Warnung: {0}", t.LastValue), Level.Warn);
                    Notifier.Show(L.F("⚠ {0}", t.Name), t.LastValue);
                }
            }
            t.Level = newLevel;
            t.Warned = warn;
            t.Status = L.T(warn ? "Warnung" : "Online");
        }
        else
        {
            if (t.Fails++ == 0) t.FirstFail = utc;
            if (t.Fails >= Math.Max(1, t.Threshold) && t.Level != Level.Bad)
            {
                t.Level = Level.Bad;
                t.Status = L.T("Offline");
                t.Since = t.FirstFail.ToLocalTime().ToString("dd.MM. HH:mm");
                MonitorHistory.Down(t, t.FirstFail, t.LastValue, utc);
                MonitorAlerts.Enqueue(new(now, AlertKind.Down, t.Name, t.Display, t.LastValue));
                AddEvent(t.Name, L.F("AUSFALL: {0}", t.LastValue), Level.Bad);
                Notifier.Show(L.F("✗ {0} ist nicht erreichbar", t.Name), t.Display + " · " + t.LastValue);
            }
            else if (t.Level != Level.Bad)
            {
                t.Status = L.F("Fehler {0}/{1}", t.Fails, t.Threshold);
                t.Level = Level.Warn;
            }
        }
        t.Touch();
    }

    /// <summary>
    /// HTTP-Abruf. Ist das Zertifikat ungültig, wird der Dienst trotzdem abgefragt (er ist ja erreichbar), aber mit Warnung.
    /// Im eigenen Netz sind selbst signierte Zertifikate normal – dort warnt nur ein abgelaufenes.
    /// </summary>
    private static async Task<(bool, double?, string, bool)> CheckHttpAsync(string url, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string problem = null;
        bool warn = false;
        int code;
        try
        {
            using var res = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            code = (int)res.StatusCode;
        }
        catch (HttpRequestException ex) when (ex.InnerException is System.Security.Authentication.AuthenticationException)
        {
            X509Certificate2 cert = null;
            var errors = SslPolicyErrors.None;
            using var lenient = CreateHttp((c, e) => { if (errors == SslPolicyErrors.None) { cert = c; errors = e; } });
            sw.Restart();
            using var res = await lenient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            code = (int)res.StatusCode;
            sw.Stop();
            if (cert != null && cert.NotAfter < DateTime.Now) (problem, warn) = ($"Zertifikat abgelaufen seit {cert.NotAfter:dd.MM.yyyy}", true);
            else if (errors != SslPolicyErrors.None)
            {
                problem = errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ? "Zertifikat passt nicht zum Namen" : "Zertifikat nicht vertrauenswürdig";
                warn = !await IsLocalAsync(new Uri(url).Host, ct);
            }
        }
        var v = $"HTTP {code} · {sw.ElapsedMilliseconds} ms" + (problem == null ? "" : " · " + problem);
        return code < 400 ? (true, sw.Elapsed.TotalMilliseconds, v, warn) : (false, null, v, false);
    }

    private static async Task<bool> IsLocalAsync(string host, CancellationToken ct)
    {
        try { return NetUtil.IsPrivate(await NetUtil.ResolveAsync(host, false, ct)); }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }

    internal static async Task<(bool Ok, double? Ms, string Value, bool Warn)> RunCheck(MonitorTarget t, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        switch (t.Type)
        {
            case "TCP":
            {
                var ip = await NetUtil.ResolveAsync(t.Target, false, ct);
                bool ok = await NetUtil.TcpConnectAsync(ip, t.Port, 4000, ct);
                return ok ? (true, sw.Elapsed.TotalMilliseconds, $"Port {t.Port} offen · {sw.ElapsedMilliseconds} ms", false)
                          : (false, null, $"Port {t.Port} nicht erreichbar", false);
            }
            case "HTTP":
            {
                var url = t.Target.Contains("://") ? t.Target : "https://" + t.Target;
                return await CheckHttpAsync(url, ct);
            }
            case "DNS":
            {
                var addrs = await Dns.GetHostAddressesAsync(t.Target, ct);
                return addrs.Length > 0 ? (true, sw.Elapsed.TotalMilliseconds, string.Join(", ", addrs.Take(3).Select(a => a.ToString())), false)
                                        : (false, null, "keine Adresse", false);
            }
            case "TLS":
            {
                int port = t.Port > 0 ? t.Port : 443;
                using var tcp = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(10000);
                await tcp.ConnectAsync(t.Target, port, cts.Token);
                X509Certificate2 cert = null;
                using var ssl = new SslStream(tcp.GetStream(), false, (_, c, _, _) => { if (c != null) cert = new X509Certificate2(c); return true; });
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = t.Target }, cts.Token);
                if (cert == null) return (false, null, "kein Zertifikat", false);
                var days = (cert.NotAfter - DateTime.Now).TotalDays;
                var v = $"Zertifikat gültig bis {cert.NotAfter:dd.MM.yyyy} ({days:0} Tage)";
                if (days < 0) return (false, null, $"Zertifikat abgelaufen seit {cert.NotAfter:dd.MM.yyyy}", false);
                return (true, sw.Elapsed.TotalMilliseconds, v, days < 14);
            }
            default:
            {
                var ip = await NetUtil.ResolveAsync(t.Target, false, ct);
                var rtt = await NetUtil.PingAsync(ip, 2000, ct);
                return rtt.HasValue ? (true, (double)rtt.Value, $"{rtt} ms", false) : (false, null, "keine Antwort", false);
            }
        }
    }

    private static void AddEvent(string name, string message, Level level)
    {
        Events.Insert(0, new MonitorEvent { Name = name, Message = message, Level = level });
        MonitorHistory.Soon();
        while (Events.Count > 500) Events.RemoveAt(Events.Count - 1);
    }
}

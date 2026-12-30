using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>Einstellungen der Meldungen. Nur auf diesem Gerät; Kennwort und Webhook-Adresse liegen geschützt im Betriebssystem, wo es das gibt.</summary>
public sealed class AlertSettings
{
    public bool WebhookOn { get; set; }
    public string WebhookUrl { get; set; } = "";
    public bool MailOn { get; set; }
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public string SmtpUser { get; set; } = "";
    /// <summary>Nie im Klartext auf der Platte.</summary>
    public string SmtpPassword { get; set; } = "";
    public string MailFrom { get; set; } = "";
    public string MailTo { get; set; } = "";
    /// <summary>Auch Warnungen melden (z. B. Zertifikat läuft bald ab).</summary>
    public bool Warnings { get; set; } = true;
}

public enum AlertKind { Down, Up, Warning, Test }

public sealed record AlertMessage(DateTime Time, AlertKind Kind, string Name, string Target, string Detail);

/// <summary>
/// Meldungen der Überwachung per E-Mail und Webhook. Fällt mit dem Ziel auch das Internet aus, warten die Meldungen (bis zu 24 Stunden)
/// und gehen gesammelt hinaus, sobald der Versand wieder klappt – mit der ursprünglichen Uhrzeit.
/// </summary>
public static class MonitorAlerts
{
    private const string SecretName = "monitor-alerts";
    private static readonly TimeSpan GiveUp = TimeSpan.FromHours(24);
    /// <summary>Kurz sammeln: Fällt ein Switch aus, sind viele Ziele auf einmal betroffen – das soll eine Meldung werden.</summary>
    internal static TimeSpan Collect { get; set; } = TimeSpan.FromSeconds(10);
    internal static TimeSpan[] Retry { get; set; } = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(20) };
    private static AlertSettings _settings;

    private sealed record Secrets(string WebhookUrl, string SmtpPassword);
    private static string FilePath => Path.Combine(Platform.DataDir, "monitor-alerts.json");
    private static Ssh.ISecretStore Store => Ssh.SshVault.DeviceStore;

    /// <summary>Kann das Kennwort auf diesem Gerät geschützt gespeichert werden? Sonst gilt es nur bis zum Beenden.</summary>
    public static bool CanKeepPassword => Store != null;

    public static AlertSettings Settings => _settings ??= Load();

    /// <summary>Für das Ereignisprotokoll: Versand endgültig fehlgeschlagen oder nach Fehlern wieder erfolgreich.</summary>
    public static event Action<string, Level> Notice;

    private static AlertSettings Load()
    {
        AlertSettings s = null;
        try { if (File.Exists(FilePath)) s = JsonSerializer.Deserialize<AlertSettings>(File.ReadAllText(FilePath)); }
        catch (JsonException) { JsonStore.SetAside(FilePath); }
        catch { }
        s ??= new AlertSettings();
        try
        {
            if (Store?.Load(SecretName) is { } data && JsonSerializer.Deserialize<Secrets>(data) is { } secrets)
            {
                s.WebhookUrl = secrets.WebhookUrl ?? "";
                s.SmtpPassword = secrets.SmtpPassword ?? "";
            }
        }
        catch { }   // anderes Windows-Konto: neu eingeben
        return s;
    }

    public static void Save(AlertSettings s)
    {
        _settings = s;
        bool isProtected = false;
        try
        {
            Store?.Save(SecretName, JsonSerializer.SerializeToUtf8Bytes(new Secrets(s.WebhookUrl, s.SmtpPassword)));
            isProtected = Store != null;
        }
        catch { }
        var copy = JsonSerializer.Deserialize<AlertSettings>(JsonSerializer.Serialize(s));
        copy.SmtpPassword = "";
        if (isProtected) copy.WebhookUrl = "";
        JsonStore.WriteAtomic(FilePath, JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true }));
    }

    internal static void Reset() => _settings = null;

    /// <summary>Fehlende oder ungültige Angaben als (deutscher) Text; null = in Ordnung.</summary>
    public static string Problem(AlertSettings s)
    {
        if (s.WebhookOn && !(Uri.TryCreate(s.WebhookUrl, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.Host != ""))
            return "Bitte eine vollständige Webhook-Adresse eingeben (https://…).";
        if (!s.MailOn) return null;
        if (string.IsNullOrWhiteSpace(s.SmtpHost)) return "Bitte den Postausgangsserver (SMTP) eingeben.";
        if (!MailboxAddress.TryParse(s.MailFrom, out _)) return "Bitte eine gültige Absenderadresse eingeben.";
        if (!InternetAddressList.TryParse(s.MailTo, out var to) || to.Count == 0 || to.Mailboxes.Any(m => !m.Address.Contains('@'))) return "Bitte mindestens eine gültige Empfängeradresse eingeben.";
        if (!string.IsNullOrWhiteSpace(s.SmtpUser) && string.IsNullOrEmpty(s.SmtpPassword)) return "Bitte das Kennwort für den Mailversand eingeben.";
        return null;
    }

    /* ------------------------------------------------------------------ Warteschlange */

    private sealed class Channel(string name, Func<AlertSettings, bool> on, Func<AlertSettings, IReadOnlyList<AlertMessage>, CancellationToken, Task> send)
    {
        public string Name { get; } = name;
        public Func<AlertSettings, bool> On { get; } = on;
        public Func<AlertSettings, IReadOnlyList<AlertMessage>, CancellationToken, Task> Send { get; } = send;
        public List<AlertMessage> Waiting { get; } = new();
        public bool Working { get; set; }
    }

    private static readonly Channel[] Channels =
    {
        new("Webhook", s => s.WebhookOn, SendWebhookAsync),
        new("E-Mail", s => s.MailOn, SendMailAsync),
    };

    /// <summary>Anzahl der Meldungen, die noch auf den Versand warten.</summary>
    public static int Pending { get { lock (Channels) return Channels.Sum(c => c.Waiting.Count); } }

    public static void Enqueue(AlertMessage m)
    {
        var s = Settings;
        if (m.Kind == AlertKind.Warning && !s.Warnings) return;
        foreach (var c in Channels)
        {
            if (!c.On(s)) continue;
            lock (Channels)
            {
                c.Waiting.Add(m);
                if (c.Working) continue;
                c.Working = true;
            }
            _ = WorkAsync(c);
        }
    }

    private static async Task WorkAsync(Channel c)
    {
        int failures = 0;
        await Task.Delay(Collect);
        while (true)
        {
            List<AlertMessage> batch;
            int dropped;
            lock (Channels) dropped = c.Waiting.RemoveAll(m => DateTime.Now - m.Time > GiveUp);
            if (dropped > 0) Notice?.Invoke(L.F("{0}: {1} Meldungen nach 24 Stunden verworfen", L.T(c.Name), dropped), Level.Bad);
            lock (Channels)
            {
                if (c.Waiting.Count == 0 || !c.On(Settings)) { c.Waiting.Clear(); c.Working = false; return; }
                batch = c.Waiting.ToList();
            }
            try
            {
                await c.Send(Settings, batch, default);
                lock (Channels) c.Waiting.RemoveAll(batch.Contains);
                if (failures > 0) Notice?.Invoke(L.F("{0}: aufgeschobene Meldungen gesendet", L.T(c.Name)), Level.Ok);
                failures = 0;
                await Task.Delay(Collect);
            }
            catch (Exception ex)
            {
                if (failures == 0) Notice?.Invoke(L.F("{0}: Senden fehlgeschlagen – {1}", L.T(c.Name), ErrorText(ex)), Level.Warn);
                // Falsches Kennwort oder abgelehnte Adresse wird durch Wiederholen nicht besser (und kann das Konto sperren)
                if (IsPermanent(ex))
                {
                    lock (Channels) c.Waiting.RemoveAll(batch.Contains);
                    failures = 0;
                    continue;
                }
                failures++;
                await Task.Delay(Retry[Math.Min(failures, Retry.Length) - 1]);
            }
        }
    }

    private static bool IsPermanent(Exception ex) => ex switch
    {
        // Umleitungen und TLS-Fehler nicht: so antwortet auch die Anmeldeseite eines Gäste-WLANs
        AuthenticationException or NotSupportedException or ArgumentException or FormatException => true,
        HttpRequestException { StatusCode: { } c } => (int)c is >= 400 and < 500 && c is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests),
        SmtpCommandException s => (int)s.StatusCode >= 500,
        _ => false,
    };

    public static string ErrorText(Exception ex) => ex switch
    {
        AuthenticationException => L.T("Anmeldung abgelehnt – Benutzername oder Kennwort falsch. Viele Anbieter verlangen ein eigenes App-Kennwort."),
        SslHandshakeException => L.T("Verschlüsselte Verbindung nicht möglich – Port oder Zertifikat des Mailservers prüfen."),
        NotSupportedException => L.T("Der Mailserver bietet keine Verschlüsselung an; das Kennwort wird nicht ungeschützt übertragen."),
        _ => NetUtil.ErrorText(ex),
    };

    /// <summary>Testmeldung sofort über alle eingeschalteten Wege senden. Rückgabe: Ergebnis je Weg (übersetzt).</summary>
    public static async Task<List<(bool Ok, string Text)>> TestAsync(AlertSettings s, CancellationToken ct = default)
    {
        var result = new List<(bool, string)>();
        AlertMessage[] test = [new(DateTime.Now, AlertKind.Test, "Net-Stuff", Environment.MachineName, L.T("Testmeldung – die Überwachung kann Sie so erreichen."))];
        foreach (var c in Channels.Where(c => c.On(s)))
        {
            try { await c.Send(s, test, ct); result.Add((true, L.F("{0}: Testmeldung gesendet", L.T(c.Name)))); }
            catch (Exception ex) { result.Add((false, L.T(c.Name) + ": " + ErrorText(ex))); }
        }
        return result;
    }

    /* ------------------------------------------------------------------ Texte */

    internal static string Subject(IReadOnlyList<AlertMessage> m)
    {
        if (m.Count == 1) return Line(m[0]);
        int down = m.Count(x => x.Kind == AlertKind.Down), up = m.Count(x => x.Kind == AlertKind.Up);
        return down > 0 && up == 0 ? L.F("✗ {0} Ausfälle", down) : down == 0 && up > 0 ? L.F("✓ {0} wieder erreichbar", up) : L.F("{0} Meldungen der Überwachung", m.Count);
    }

    private static string Line(AlertMessage m) => m.Kind switch
    {
        AlertKind.Down => L.F("✗ {0} ist nicht erreichbar", m.Name),
        AlertKind.Up => L.F("✓ {0} wieder erreichbar", m.Name),
        AlertKind.Warning => L.F("⚠ {0}", m.Name),
        _ => L.T("Net-Stuff: Testmeldung"),
    };

    internal static string Body(IReadOnlyList<AlertMessage> messages) =>
        string.Join("\n", messages.OrderBy(m => m.Time).Select(m => $"{m.Time:dd.MM.yyyy HH:mm:ss}  {Line(m)}\n    {string.Join(" · ", new[] { m.Target, m.Detail }.Where(x => !string.IsNullOrEmpty(x)))}"));

    /* ------------------------------------------------------------------ Webhook */

    /// <summary>Der Dienst ergibt sich aus der Adresse; Unbekannte bekommen ein vollständiges JSON (Home Assistant, n8n, eigene Skripte …).</summary>
    internal static HttpContent WebhookContent(Uri url, IReadOnlyList<AlertMessage> messages)
    {
        var host = url.Host.ToLowerInvariant();
        bool Is(string domain) => host == domain || host.EndsWith("." + domain);
        string subject = Subject(messages), body = Body(messages), text = messages.Count == 1 ? body : subject + "\n" + body;
        static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

        if (Is("ntfy.sh") || host.StartsWith("ntfy.")) return new StringContent(Cut(body, 3900), Encoding.UTF8, "text/plain");
        object json =
            // Namen von Geräten dürfen niemanden erwähnen (@everyone)
            Is("discord.com") || Is("discordapp.com") ? new { content = Cut(text, 1900), allowed_mentions = new { parse = Array.Empty<string>() } }
            : Is("hooks.slack.com") ? new { text = Cut(text, 3000).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;") }
            : Is("webhook.office.com") || Is("logic.azure.com") || Is("powerplatform.com") || Is("powerautomate.com") ? new
            {
                type = "message",
                attachments = new[] { new { contentType = "application/vnd.microsoft.card.adaptive", content = new TeamsCard([new(Cut(subject, 500), "Bolder"), new(Cut(body, 8000).Replace("\n", "\n\n"), "Default")]) } },
            }
            : new
            {
                app = "Net-Stuff", host = Environment.MachineName, title = subject, text,
                events = messages.Select(m => new { time = new DateTimeOffset(m.Time).ToString("o"), kind = m.Kind.ToString().ToLowerInvariant(), name = m.Name, target = m.Target, detail = m.Detail }),
            };
        return new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json");
    }

    private sealed record TeamsCard([property: JsonPropertyName("body")] TeamsText[] Body)
    {
        [JsonPropertyName("type")] public string Type => "AdaptiveCard";
        [JsonPropertyName("version")] public string Version => "1.4";
    }

    private sealed record TeamsText([property: JsonPropertyName("text")] string Text, [property: JsonPropertyName("weight")] string Weight)
    {
        [JsonPropertyName("type")] public string Type => "TextBlock";
        [JsonPropertyName("wrap")] public bool Wrap => true;
    }

    private static async Task SendWebhookAsync(AlertSettings s, IReadOnlyList<AlertMessage> messages, CancellationToken ct)
    {
        var url = new Uri(s.WebhookUrl.Trim());
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = WebhookContent(url, messages) };
        req.Headers.UserAgent.ParseAdd("Net-Stuff-Monitor/1.0");
        if (req.Content.Headers.ContentType?.MediaType == "text/plain")
        {
            // ntfy: Titel und Dringlichkeit stehen in Kopfzeilen, Umlaute und Symbole kodiert nach RFC 2047
            req.Headers.TryAddWithoutValidation("Title", "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(Subject(messages))) + "?=");
            if (messages.Any(m => m.Kind == AlertKind.Down)) req.Headers.TryAddWithoutValidation("Priority", "high");
        }
        using var res = await Http.SendAsync(req, ct);
        if ((int)res.StatusCode >= 300) throw new HttpRequestException(null, null, res.StatusCode);
    }

    /* ------------------------------------------------------------------ E-Mail */

    private static async Task SendMailAsync(AlertSettings s, IReadOnlyList<AlertMessage> messages, CancellationToken ct)
    {
        var mail = new MimeMessage { Subject = "[Net-Stuff] " + Subject(messages) };
        mail.From.Add(MailboxAddress.Parse(s.MailFrom));
        mail.To.AddRange(InternetAddressList.Parse(s.MailTo));
        mail.Headers.Add("Auto-Submitted", "auto-generated");   // keine Abwesenheitsantworten
        mail.Body = new TextPart("plain") { Text = Body(messages) + "\n\n-- \n" + L.F("Net-Stuff Überwachung auf {0}", Environment.MachineName) + "\n" };

        using var client = new SmtpClient { Timeout = 20000 };
        await client.ConnectAsync(s.SmtpHost.Trim(), s.SmtpPort, s.SmtpPort == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable, ct);
        if (!string.IsNullOrWhiteSpace(s.SmtpUser))
        {
            if (!client.IsSecure) throw new NotSupportedException();   // Kennwort nie im Klartext
            await client.AuthenticateAsync(s.SmtpUser.Trim(), s.SmtpPassword ?? "", ct);
        }
        await client.SendAsync(new MailKit.SendRequest(mail), ct);
        await client.DisconnectAsync(true, ct);
    }
}

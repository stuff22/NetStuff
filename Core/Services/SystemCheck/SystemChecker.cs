using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>
/// PC-System-Check: Zustand des eigenen Rechners auf einen Blick – System, Hardware, Datenträger, Sicherheit,
/// Updates, Stabilität (Abstürze, Hardwarefehler), Geräte, Akku, Autostart, Netzwerk und Uhrzeit.
/// Windows: ein PowerShell-Lauf (nur lesend, ohne Administratorrechte) liefert die Daten als JSON;
/// macOS: Systembefehle (sw_vers, sysctl, fdesetup …). Bewertet wird hier im Kern.
/// </summary>
public static class SystemChecker
{
    public static async Task<CheckSection> CheckAsync(ICheckSink sink, CancellationToken ct = default)
    {
        var all = new List<CheckItem>();
        void Add(string title, List<CheckItem> items)
        {
            if (items.Count == 0) return;
            sink.Add(new CheckSection(title, items));
            all.AddRange(items);
        }

        if (OperatingSystem.IsWindows())
        {
            sink.Status("Sammle Systemdaten (ca. 15 Sekunden) …");
            var json = await RunWindowsCollectorAsync(ct);
            WindowsSections(json, Add);
        }
        else if (OperatingSystem.IsMacOS())
        {
            sink.Status("Sammle Systemdaten …");
            await MacSections(Add, ct);
        }
        else
        {
            Add("System", new List<CheckItem>
            {
                new("Betriebssystem", System.Runtime.InteropServices.RuntimeInformation.OSDescription),
                new("Prozessorkerne", Environment.ProcessorCount.ToString()),
            });
            Add("Speicher", DriveItems(DriveInfo.GetDrives().Where(d => d.IsReady && d.TotalSize > 0).Take(2)));
        }

        sink.Status("Prüfe Netzwerk und Uhrzeit …");
        Add("Netzwerk", await NetworkItemsAsync(ct));
        Add("Uhrzeit", await TimeItemsAsync(ct));

        int bad = all.Count(i => i.Level == Level.Bad), warn = all.Count(i => i.Level == Level.Warn), ok = all.Count(i => i.Level == Level.Ok);
        var top = all.Where(i => i.Level == Level.Bad).Select(i => i.Name).Distinct().Take(4).ToList();
        return new CheckSection(L.F("Ergebnis für {0}", Environment.MachineName), new[]
        {
            new CheckItem("Gesamtbewertung",
                bad > 0 ? L.F("{0} Probleme, {1} Warnungen", bad, warn) + (top.Count > 0 ? " – " + string.Join(", ", top) : "")
                : warn > 0 ? L.F("Gut – {0} Hinweise", warn) : L.T("Sehr gut – keine Probleme gefunden"),
                bad > 0 ? Level.Bad : warn > 0 ? Level.Warn : Level.Ok),
            new CheckItem("Prüfpunkte", L.F("{0} OK · {1} Warnung · {2} Problem", ok, warn, bad)),
        });
    }

    /* ================================================================== Windows */

    private static async Task<JsonElement> RunWindowsCollectorAsync(CancellationToken ct)
    {
        using var res = typeof(SystemChecker).Assembly.GetManifestResourceStream("NetStuff.SystemCheck.WindowsCollector.ps1")
                        ?? throw new InvalidOperationException("Sammelskript fehlt");
        var script = await new StreamReader(res).ReadToEndAsync(ct);
        var file = Path.Combine(Path.GetTempPath(), $"netstuff-syscheck-{Environment.ProcessId}.ps1");
        await File.WriteAllTextAsync(file, script, new System.Text.UTF8Encoding(true), ct);
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{file}\"")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("PowerShell nicht startbar");
            using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
            var outTask = p.StandardOutput.ReadToEndAsync(ct);
            _ = p.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            await p.WaitForExitAsync(timeout.Token);
            var text = (await outTask).Trim();
            int start = text.IndexOf('{');
            if (start < 0) throw new InvalidOperationException(L.T("Keine Systemdaten erhalten (PowerShell blockiert?)"));
            return JsonDocument.Parse(text[start..]).RootElement.Clone();
        }
        finally { try { File.Delete(file); } catch { } }
    }

    // ---------------------------------------------------------------- JSON-Hilfen
    private static JsonElement? Get(JsonElement e, params string[] path)
    {
        foreach (var p in path)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out var next) || next.ValueKind == JsonValueKind.Null) return null;
            e = next;
        }
        return e;
    }

    private static string Str(JsonElement e, params string[] path) => Get(e, path) is { } v
        ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.ToString(), _ => null }
        : null;

    private static double? Num(JsonElement e, params string[] path) => Get(e, path) is { } v
        ? v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.TryParse(v.ToString(), out var d) ? d : null
        : null;

    private static bool? Bool(JsonElement e, params string[] path) => Get(e, path) is { } v
        ? v.ValueKind == JsonValueKind.True ? true : v.ValueKind == JsonValueKind.False ? false
          : v.ValueKind == JsonValueKind.Number ? v.GetDouble() != 0 : v.ValueKind == JsonValueKind.String ? v.GetString() is "1" or "True" or "true" : null
        : null;

    private static DateTime? Date(JsonElement e, params string[] path) =>
        Str(e, path) is { } s && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime() : null;

    /// <summary>PowerShell macht aus Listen mit einem Element ein Objekt – beides als Liste behandeln.</summary>
    private static IEnumerable<JsonElement> Arr(JsonElement e, string name)
    {
        if (Get(e, name) is not { } v) return Array.Empty<JsonElement>();
        if (v.ValueKind == JsonValueKind.Array) return v.EnumerateArray().Where(x => x.ValueKind != JsonValueKind.Null).ToList();
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("error", out _)) return Array.Empty<JsonElement>();
        if (v.ValueKind == JsonValueKind.Object && !v.EnumerateObject().Any()) return Array.Empty<JsonElement>();   // leere Liste wird zu {}
        if (v.ValueKind == JsonValueKind.String && v.GetString() == "") return Array.Empty<JsonElement>();
        return v.ValueKind is JsonValueKind.Object or JsonValueKind.String or JsonValueKind.Number ? new[] { v } : Array.Empty<JsonElement>();
    }

    private static string Size(double? bytes) => bytes is { } b ? DiskAnalyzer.FormatSize((long)b) : "?";
    private static string Days(TimeSpan t) => t.TotalDays >= 2 ? L.F("{0:0} Tagen", t.TotalDays) : t.TotalHours >= 2 ? L.F("{0:0} Stunden", t.TotalHours) : L.F("{0:0} Minuten", t.TotalMinutes);

    private static void WindowsSections(JsonElement j, Action<string, List<CheckItem>> add)
    {
        var now = DateTime.Now;
        bool isAdmin = Bool(j, "admin") == true;
        bool laptop = Num(j, "cs", "type") is 2 || Get(j, "battery") is { ValueKind: JsonValueKind.Object } b && b.EnumerateObject().Any();

        // ---------------------------------------------------------------- System
        var sys = new List<CheckItem>();
        sys.Add(new CheckItem("Computer", $"{Str(j, "cs", "name")} · {Str(j, "cs", "maker")} {Str(j, "cs", "model")}".Trim()));
        int build = (int)(Num(j, "os", "build") ?? 0);
        var osText = $"{Str(j, "os", "caption")} {Str(j, "os", "display")} (Build {build}.{Str(j, "os", "ubr")}) · {Str(j, "os", "arch")}";
        var (osLevel, osNote) = WindowsSupport(build, Str(j, "os", "caption") ?? "");
        sys.Add(new CheckItem("Windows", osText + (osNote == null ? "" : " – " + L.T(osNote)), osLevel));
        var act = Arr(j, "activation").Select(a => a.ToString()).ToList();
        if (act.Count > 0)
            sys.Add(new CheckItem("Aktivierung", act.Contains("1") ? L.T("aktiviert") : L.T("nicht aktiviert"), act.Contains("1") ? Level.Ok : Level.Warn));
        if (Date(j, "os", "boot") is { } boot)
        {
            var up = now - boot;
            sys.Add(new CheckItem("Laufzeit", L.F("seit {0} (Neustart am {1:g})", Days(up), boot),
                up.TotalDays > 14 ? Level.Warn : Level.Ok));
        }
        sys.Add(new CheckItem("Benutzer", $"{Str(j, "user")}" + (isAdmin ? L.T(" · mit Administratorrechten") : L.T(" · ohne Administratorrechte (einige Angaben eingeschränkt)"))));
        if (Str(j, "cs", "partOfDomain") == "True") sys.Add(new CheckItem("Domäne", Str(j, "cs", "domain")));
        if (Str(j, "power") is { Length: > 0 } pw)
            sys.Add(new CheckItem("Energieplan", Regex.Match(pw, @"\((.+)\)") is { Success: true } pm ? pm.Groups[1].Value : pw.Trim()));
        add("System", sys);

        // ---------------------------------------------------------------- Hardware
        var hw = new List<CheckItem>();
        var cpu = Arr(j, "cpu").FirstOrDefault();
        var cpuName = cpu.ValueKind == JsonValueKind.Object ? Str(cpu, "name") ?? "" : "";
        if (cpuName != "")
        {
            var load = Num(cpu, "load");
            hw.Add(new CheckItem("Prozessor", L.F("{0} · {1} Kerne / {2} Threads", cpuName, Num(cpu, "cores"), Num(cpu, "threads"))
                + (load is { } l ? L.F(" · Auslastung {0:0} %", l) : ""), load > 90 ? Level.Warn : Level.Info));
        }
        if (Num(j, "os", "totalMem") is { } total && Num(j, "os", "freeMem") is { } free && total > 0)
        {
            double used = 1 - free / total;
            hw.Add(new CheckItem("Arbeitsspeicher", L.F("{0} gesamt · {1:0} % belegt", Size(total), used * 100),
                used > 0.92 ? Level.Warn : total < 7.5e9 ? Level.Warn : Level.Ok));
        }
        if (Str(j, "bios", "version") is { } bios)
        {
            var date = Date(j, "bios", "date");
            hw.Add(new CheckItem("BIOS/UEFI", $"{Str(j, "bios", "vendor")} {bios}" + (date is { } d ? L.F(" vom {0:d}", d) : "")
                + (Str(j, "board", "product") is { } board ? $" · {Str(j, "board", "maker")} {board}" : ""),
                date is { } dd && (now - dd).TotalDays > 365 * 3 ? Level.Info : Level.Ok));
        }
        foreach (var g in Arr(j, "gpu"))
        {
            var date = Date(g, "date");
            hw.Add(new CheckItem("Grafik", $"{Str(g, "name")} · " + L.F("Treiber {0}", Str(g, "driver")) + (date is { } d ? L.F(" vom {0:d}", d) : ""),
                date is { } dd && (now - dd).TotalDays > 730 ? Level.Info : Level.Ok));
        }
        add("Hardware", hw);

        // ---------------------------------------------------------------- Stabilität (mit CPU-Prüfung)
        var ev = Get(j, "events") ?? default;
        int bug = (int)(Num(ev, "bugcheck") ?? 0), kp = (int)(Num(ev, "kernelPower") ?? 0), whea = (int)(Num(ev, "whea") ?? 0),
            disk = (int)(Num(ev, "disk") ?? 0), dotnet = (int)(Num(ev, "dotnet") ?? 0), days = (int)(Num(ev, "days") ?? 14);
        var crashes = Arr(ev, "appCrashes").Select(a => (App: Str(a, "app"), Count: (int)(Num(a, "count") ?? 0))).Where(a => a.App != null).ToList();
        int crashTotal = crashes.Sum(c => c.Count);
        var st = new List<CheckItem>();
        if (ev.ValueKind == JsonValueKind.Object)
        {
            st.Add(new CheckItem("Bluescreens", bug == 0 ? L.F("keine in {0} Tagen", days) : L.F("{0} in {1} Tagen", bug, days), bug == 0 ? Level.Ok : Level.Bad));
            st.Add(new CheckItem("Unerwartete Abschaltungen", kp == 0 ? L.T("keine") : L.F("{0} (Absturz, Stromausfall oder Ausschalten am Netzschalter)", kp),
                kp == 0 ? Level.Ok : kp > 3 ? Level.Bad : Level.Warn));
            st.Add(new CheckItem("Hardwarefehler (WHEA)", whea == 0 ? L.T("keine") : L.F("{0} gemeldet – Prozessor, Arbeitsspeicher oder PCIe-Gerät meldet Fehler", whea),
                whea == 0 ? Level.Ok : Level.Bad));
            if (disk > 0) st.Add(new CheckItem("Datenträgerfehler", L.F("{0} Warnungen/Fehler von Datenträger oder Dateisystem", disk), Level.Warn));
            st.Add(new CheckItem("Programmabstürze", crashTotal == 0 ? L.T("keine")
                : L.F("{0} in {1} Tagen", crashTotal, days) + ": " + string.Join(", ", crashes.Take(6).Select(c => $"{c.App} ({c.Count})")),
                crashTotal > 40 ? Level.Warn : Level.Info));
            if (dotnet > 0) st.Add(new CheckItem(".NET-Abstürze", L.F("{0} in {1} Tagen", dotnet, days), dotnet > 10 ? Level.Warn : Level.Info));
        }
        // Intel Core 13./14. Generation (Raptor Lake): bekannte Spannungsdegradation → zufällige Abstürze
        var m = Regex.Match(cpuName, @"i[579]-1[34](6|7|9)\d\d", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var mcText = Str(j, "microcode");
            int mc = int.TryParse(mcText, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : 0;
            bool unstable = whea > 0 || bug > 0 || dotnet > 10;
            var mcInfo = mc > 0 ? L.F("Microcode 0x{0:X}", mc) : L.T("Microcode nicht lesbar");
            if (mc > 0 && mc < 0x12F)
                st.Add(new CheckItem("Intel-Prozessor (13./14. Gen.)", mcInfo + L.T(" – veraltet. Intel hat das Spannungsproblem dieser CPUs mit Microcode 0x12F behoben: BIOS des Mainboards aktualisieren, dann „Intel Default Settings“ verwenden."),
                    unstable ? Level.Bad : Level.Warn));
            else if (unstable)
                st.Add(new CheckItem("Intel-Prozessor (13./14. Gen.)", mcInfo + L.T(" ist aktuell – trotzdem Abstürze/Hardwarefehler. Das deutet auf einen bereits geschädigten Prozessor hin (bekanntes Problem dieser Serie). Mit dem Intel Processor Diagnostic Tool prüfen und den Austausch über die verlängerte Intel-Garantie anfragen."),
                    Level.Bad));
            else
                st.Add(new CheckItem("Intel-Prozessor (13./14. Gen.)", mcInfo + L.T(" – Schutz gegen das bekannte Spannungsproblem ist aktiv, keine Auffälligkeiten."), Level.Ok));
        }
        else if (whea > 0 && (bug > 0 || dotnet > 10))
            st.Add(new CheckItem("Einschätzung", L.T("Hardwarefehler zusammen mit Abstürzen deuten auf ein Hardwareproblem hin (Arbeitsspeicher, Prozessor, Übertaktung). Speichertest (mdsched) und BIOS-Standardwerte prüfen."), Level.Bad));
        add("Stabilität (letzte 14 Tage)", st);

        // ---------------------------------------------------------------- Datenträger
        var dk = new List<CheckItem>();
        foreach (var v in Arr(j, "volumes"))
        {
            double size = Num(v, "size") ?? 0, fr = Num(v, "free") ?? 0;
            if (size <= 0) continue;
            double pct = fr / size;
            var name = L.F("Laufwerk {0}", Str(v, "letter") + ":") + (string.IsNullOrEmpty(Str(v, "label")) ? "" : $" ({Str(v, "label")})");
            var bl = (int?)Num(v, "bitlocker");
            var blText = bl switch
            {
                1 or 6 => L.T("BitLocker an"),
                2 => L.T("nicht verschlüsselt"),
                3 => L.T("wird verschlüsselt"),
                4 => L.T("wird entschlüsselt"),
                5 => L.T("BitLocker angehalten"),
                _ => null,
            };
            var level = pct < 0.05 || fr < 5e9 ? Level.Bad : pct < 0.15 ? Level.Warn : Level.Ok;
            dk.Add(new CheckItem(name, L.F("{0} frei von {1} ({2:0} %)", Size(fr), Size(size), pct * 100) + (blText == null ? "" : " · " + blText), level));
            if (bl == 5 || bl == 2 && laptop && Str(v, "letter") == "C")
                dk.Add(new CheckItem(L.F("{0} Verschlüsselung", name), bl == 5
                    ? L.T("BitLocker ist angehalten – nach Updates normal, sollte aber wieder aufgenommen werden")
                    : L.T("Notebook ohne Laufwerksverschlüsselung – bei Verlust sind alle Daten lesbar. BitLocker bzw. Geräteverschlüsselung einschalten."), Level.Warn));
        }
        foreach (var d in Arr(j, "disks"))
        {
            var health = Str(d, "health") ?? "";
            var wear = Num(d, "wear");
            var extra = new List<string>();
            if (wear is { } w && w > 0) extra.Add(L.F("Verschleiß {0:0} %", w));
            if (Num(d, "temp") is { } t && t > 0) extra.Add($"{t:0} °C");
            if (Num(d, "hours") is { } h && h > 0) extra.Add(L.F("{0:N0} Betriebsstunden", h));
            if (Num(d, "readErrors") is { } re && re > 0) extra.Add(L.F("{0} nicht korrigierbare Lesefehler", re));
            var level = health is "Healthy" or "" ? (wear > 80 || Num(d, "readErrors") > 0 ? Level.Warn : Level.Ok) : Level.Bad;
            dk.Add(new CheckItem(Str(d, "name") ?? L.T("Laufwerk"),
                $"{Str(d, "media")} · {Str(d, "bus")} · {Size(Num(d, "size"))} · " + (health == "Healthy" ? L.T("Zustand gut") : L.F("Zustand: {0}", health))
                + (extra.Count > 0 ? " · " + string.Join(" · ", extra) : ""), level));
        }
        add("Datenträger", dk);

        // ---------------------------------------------------------------- Sicherheit
        var sec = new List<CheckItem>();
        var avs = Arr(j, "av").Select(a => (Name: Str(a, "name") ?? "?", State: (int)(Num(a, "state") ?? 0))).ToList();
        var thirdParty = avs.Where(a => !a.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase) && (a.State & 0x1000) != 0).ToList();
        var def = Get(j, "defender");
        if (thirdParty.Count > 0)
            sec.Add(new CheckItem("Virenschutz", string.Join(", ", thirdParty.Select(a => a.Name)) + ((thirdParty[0].State & 0xF0) == 0 ? L.T(" · aktiv, aktuell") : L.T(" · aktiv, Signaturen veraltet")),
                (thirdParty[0].State & 0xF0) == 0 ? Level.Ok : Level.Warn));
        else if (def is { } d && d.ValueKind == JsonValueKind.Object)
        {
            bool rtp = Bool(d, "rtp") == true;
            var age = Num(d, "sigAge") ?? 0;
            sec.Add(new CheckItem("Microsoft Defender", (rtp ? L.T("Echtzeitschutz an") : L.T("Echtzeitschutz AUS"))
                + L.F(" · Signaturen {0:0} Tage alt", age) + (Bool(d, "tamper") == true ? L.T(" · Manipulationsschutz an") : L.T(" · Manipulationsschutz aus")),
                !rtp || age > 7 ? Level.Bad : age > 3 || Bool(d, "tamper") == false ? Level.Warn : Level.Ok));
        }
        else sec.Add(new CheckItem("Virenschutz", L.T("kein aktiver Virenschutz gefunden"), Level.Bad));

        var fw = Arr(j, "firewall").Select(f => (Name: Str(f, "name"), On: Bool(f, "enabled") == true)).ToList();
        var fwProducts = Arr(j, "fwProducts").Select(f => f.ToString()).Where(s => s != "").ToList();
        if (fw.Count > 0)
        {
            var off = fw.Where(f => !f.On).Select(f => f.Name switch { "Domain" => L.T("Domäne"), "Private" => L.T("Privat"), "Public" => L.T("Öffentlich"), _ => f.Name }).ToList();
            sec.Add(new CheckItem("Firewall", off.Count == 0 ? L.T("in allen Profilen an")
                : fwProducts.Count > 0 ? L.F("Windows-Firewall aus ({0}) – ersetzt durch {1}", string.Join(", ", off), string.Join(", ", fwProducts))
                : L.F("AUS im Profil: {0}", string.Join(", ", off)),
                off.Count == 0 || fwProducts.Count > 0 ? Level.Ok : Level.Bad));
        }
        if (Num(j, "uac") is { } uac)
            sec.Add(new CheckItem("Benutzerkontensteuerung (UAC)", uac == 1 ? L.T("an") : L.T("AUS – Programme laufen ohne Rückfrage mit vollen Rechten"), uac == 1 ? Level.Ok : Level.Bad));
        var sb = Num(j, "secureBoot");
        sec.Add(new CheckItem("Secure Boot", sb == 1 ? L.T("an") : sb == 0 ? L.T("aus – schützt vor Bootkits, für Windows 11 empfohlen (im UEFI einschalten)") : L.T("nicht verfügbar (Legacy-BIOS-Start)"),
            sb == 1 ? Level.Ok : Level.Warn));
        if (Get(j, "tpm") is { } tpm && tpm.ValueKind == JsonValueKind.Object)
            sec.Add(Bool(tpm, "unknown") == true
                ? new CheckItem("TPM", L.T("nur mit Administratorrechten lesbar"), Level.Info)
                : new CheckItem("TPM", L.F("Version {0}", Str(tpm, "version")) + (Bool(tpm, "enabled") == true ? L.T(" · aktiv") : L.T(" · nicht aktiv")),
                    Bool(tpm, "enabled") == true ? Level.Ok : Level.Warn));
        if (Bool(j, "smb1") == true) sec.Add(new CheckItem("SMBv1", L.T("eingeschaltet – veraltetes, unsicheres Protokoll (WannaCry). Abschalten, sofern kein Altgerät es braucht."), Level.Bad));
        else if (Bool(j, "smb1") == false) sec.Add(new CheckItem("SMBv1", L.T("aus"), Level.Ok));
        if (Num(j, "rdp") is 0) sec.Add(new CheckItem("Remotedesktop", L.T("eingeschaltet – nur aus dem eigenen Netz bzw. über VPN erreichbar machen"), Level.Info));
        if (Bool(j, "guest") == true) sec.Add(new CheckItem("Gastkonto", L.T("aktiviert – deaktivieren"), Level.Warn));
        if (Str(j, "autologon") == "1") sec.Add(new CheckItem("Automatische Anmeldung", L.T("eingeschaltet – jeder mit Zugriff auf den PC ist angemeldet"), Level.Warn));
        foreach (var s in Arr(j, "services"))
        {
            var name = Str(s, "name");
            bool critical = name is "WinDefend" or "mpssvc" or "EventLog" or "Dnscache" or "BFE" or "Winmgmt" or "CryptSvc";
            if (critical && Str(s, "status") != "Running" && !(name == "WinDefend" && thirdParty.Count > 0))
                sec.Add(new CheckItem(L.F("Dienst {0}", Str(s, "display")), L.F("läuft nicht ({0})", Str(s, "status")), Level.Bad));
        }
        add("Sicherheit", sec);

        // ---------------------------------------------------------------- Updates
        var upd = new List<CheckItem>();
        var last = new[] { Date(j, "updates", "last"), Date(j, "hotfix", "date") }.Where(d => d != null).Max();
        if (last is { } lu)
        {
            var age = (now - lu).TotalDays;
            upd.Add(new CheckItem("Letztes Windows-Update", L.F("vor {0:0} Tagen ({1:d})", age, lu)
                + (Str(j, "hotfix", "id") is { } kb ? $" · {kb}" : ""),
                age > 90 ? Level.Bad : age > 45 ? Level.Warn : Level.Ok));
        }
        else upd.Add(new CheckItem("Letztes Windows-Update", L.T("nicht ermittelbar"), Level.Info));
        if (Num(j, "updates", "failed") is > 0 and var failed)
            upd.Add(new CheckItem("Fehlgeschlagene Updates", L.F("{0} in den letzten 30 Tagen", failed) + (Str(j, "updates", "failedTitle") is { } ft ? ": " + ft : ""), Level.Warn));
        var pending = Arr(j, "pendingReboot").Select(p => p.ToString()).ToList();
        if (pending.Count > 0) upd.Add(new CheckItem("Neustart ausstehend", string.Join(", ", pending.Select(L.T)) + L.T(" – Updates werden erst nach dem Neustart wirksam"), Level.Warn));
        add("Updates", upd);

        // ---------------------------------------------------------------- Geräte
        var dev = new List<CheckItem>();
        var problems = Arr(j, "devices").Select(d => (Name: Str(d, "name") ?? L.T("unbekanntes Gerät"), Code: (int)(Num(d, "code") ?? 0))).ToList();
        foreach (var g in problems.GroupBy(p => p.Code))
        {
            var names = g.GroupBy(x => x.Name).Select(x => x.Count() > 1 ? $"{x.Key} ({x.Count()}×)" : x.Key);
            var (lvl, meaning) = g.Key switch
            {
                28 => (Level.Warn, "Treiber fehlt – meist fehlen Chipsatz-/Mainboardtreiber"),
                22 => (Level.Info, "deaktiviert"),
                10 => (Level.Warn, "kann nicht gestartet werden"),
                43 => (Level.Warn, "Gerät hat einen Fehler gemeldet (USB/Grafik)"),
                45 => (Level.Info, "nicht angeschlossen"),
                _ => (Level.Warn, "Problem mit Code " + g.Key),
            };
            dev.Add(new CheckItem(L.T(meaning), string.Join(", ", names), lvl));
        }
        if (problems.Count == 0) dev.Add(new CheckItem("Geräte-Manager", L.T("alle Geräte funktionieren"), Level.Ok));
        add("Geräte", dev);

        // ---------------------------------------------------------------- Akku
        if (Get(j, "battery") is { ValueKind: JsonValueKind.Object } bat && bat.EnumerateObject().Any())
        {
            var bt = new List<CheckItem>();
            double? design = Num(bat, "design"), full = Num(bat, "full");
            bt.Add(new CheckItem("Ladestand", L.F("{0:0} %", Num(bat, "charge"))));
            if (design > 0 && full > 0)
            {
                double health = full.Value / design.Value;
                bt.Add(new CheckItem("Akkuzustand", L.F("{0:0} % der ursprünglichen Kapazität", health * 100)
                    + (Num(bat, "cycles") is > 0 and var c ? L.F(" · {0:0} Ladezyklen", c) : ""),
                    health < 0.6 ? Level.Bad : health < 0.8 ? Level.Warn : Level.Ok));
            }
            else bt.Add(new CheckItem("Akkuzustand", L.T("Kapazität nur mit Administratorrechten lesbar (oder: powercfg /batteryreport)"), Level.Info));
            add("Akku", bt);
        }

        // ---------------------------------------------------------------- Autostart
        var starts = Arr(j, "startup").Select(s => Str(s, "name")).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        if (starts.Count > 0)
            add("Autostart", new List<CheckItem>
            {
                new("Programme beim Anmelden", L.F("{0}: {1}", starts.Count, string.Join(", ", starts.Take(20))),
                    starts.Count > 15 ? Level.Warn : Level.Info),
            });
    }

    /// <summary>Supportstand nach Build-Nummer (Stand Ende 2026).</summary>
    private static (Level, string) WindowsSupport(int build, string caption)
    {
        bool enterprise = caption.Contains("Enterprise") || caption.Contains("Education");
        return build switch
        {
            < 19045 => (Level.Bad, "veraltet, keine Sicherheitsupdates mehr"),
            19045 => (Level.Bad, "Windows 10 – Support am 14.10.2025 beendet (nur mit ESU-Verlängerung noch Updates)"),
            < 22621 => (Level.Bad, "veraltete Windows-11-Version, keine Updates mehr"),
            < 26100 => enterprise ? (Level.Warn, "ältere Windows-11-Version – Upgrade auf 24H2/25H2 planen") : (Level.Bad, "Windows 11 22H2/23H2 – Support für Home/Pro beendet, auf 24H2/25H2 aktualisieren"),
            <= 26200 => (Level.Ok, null),
            _ => (Level.Info, "Insider-/Vorabversion"),
        };
    }

    /* ================================================================== macOS */

    private static async Task<string> RunAsync(string file, string args, CancellationToken ct, int timeoutMs = 15000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync(ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { try { p.Kill(true); } catch { } return null; }
            return (await outTask).Trim();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private static async Task MacSections(Action<string, List<CheckItem>> add, CancellationToken ct)
    {
        const string na = "nicht lesbar (App-Sandbox)";
        var sys = new List<CheckItem>();
        var ver = await RunAsync("/usr/bin/sw_vers", "-productVersion", ct);
        var buildVer = await RunAsync("/usr/bin/sw_vers", "-buildVersion", ct);
        int major = int.TryParse((ver ?? "").Split('.')[0], out var mj) ? mj : 0;
        sys.Add(new CheckItem("macOS", $"{ver} ({buildVer})", major == 0 ? Level.Info : major < 14 ? Level.Bad : major < 15 ? Level.Warn : Level.Ok));
        if (major is > 0 and < 15) sys.Add(new CheckItem("Hinweis", L.T("Apple liefert Sicherheitsupdates nur für die aktuelle und die zwei vorherigen macOS-Versionen – Upgrade planen."), Level.Warn));
        var model = await RunAsync("/usr/sbin/sysctl", "-n hw.model", ct);
        var cpu = await RunAsync("/usr/sbin/sysctl", "-n machdep.cpu.brand_string", ct);
        var mem = await RunAsync("/usr/sbin/sysctl", "-n hw.memsize", ct);
        sys.Add(new CheckItem("Gerät", $"{model} · {cpu} · {Environment.ProcessorCount} " + L.T("Kerne")
            + (long.TryParse(mem, out var mb) ? " · " + DiskAnalyzer.FormatSize(mb) + " RAM" : "")));
        var boot = await RunAsync("/usr/sbin/sysctl", "-n kern.boottime", ct);
        if (boot != null && Regex.Match(boot, @"sec = (\d+)") is { Success: true } bm)
        {
            var up = DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds(long.Parse(bm.Groups[1].Value)).UtcDateTime;
            sys.Add(new CheckItem("Laufzeit", L.F("seit {0}", Days(up)), up.TotalDays > 30 ? Level.Warn : Level.Ok));
        }
        var swap = await RunAsync("/usr/sbin/sysctl", "-n vm.swapusage", ct);
        if (swap != null && Regex.Match(swap, @"used = ([\d.,]+)M") is { Success: true } sm && double.TryParse(sm.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var used))
            sys.Add(new CheckItem("Auslagerung (Swap)", L.F("{0:0} MB belegt", used), used > 4096 ? Level.Warn : Level.Ok));
        add("System", sys);

        add("Datenträger", DriveItems(new[] { new DriveInfo("/") }.Where(d => d.IsReady)));

        var sec = new List<CheckItem>();
        var fv = await RunAsync("/usr/bin/fdesetup", "status", ct);
        sec.Add(new CheckItem("FileVault", fv == null ? L.T(na) : fv.Contains("On") ? L.T("an") : L.T("AUS – bei Verlust des Mac sind alle Daten lesbar"),
            fv == null ? Level.Info : fv.Contains("On") ? Level.Ok : Level.Bad));
        var sip = await RunAsync("/usr/bin/csrutil", "status", ct);
        sec.Add(new CheckItem("Systemintegritätsschutz (SIP)", sip == null ? L.T(na) : sip.Contains("enabled") ? L.T("an") : L.T("AUS"),
            sip == null ? Level.Info : sip.Contains("enabled") ? Level.Ok : Level.Bad));
        var gk = await RunAsync("/usr/sbin/spctl", "--status", ct);
        sec.Add(new CheckItem("Gatekeeper", gk == null ? L.T(na) : gk.Contains("enabled") ? L.T("an") : L.T("AUS – Apps aus beliebigen Quellen werden ohne Prüfung gestartet"),
            gk == null ? Level.Info : gk.Contains("enabled") ? Level.Ok : Level.Bad));
        var fw = await RunAsync("/usr/libexec/ApplicationFirewall/socketfilterfw", "--getglobalstate", ct);
        sec.Add(new CheckItem("Firewall", fw == null ? L.T(na) : fw.Contains("enabled") ? L.T("an") : L.T("aus – im Firmennetz/unterwegs einschalten"),
            fw == null ? Level.Info : fw.Contains("enabled") ? Level.Ok : Level.Warn));
        var lastUpd = await RunAsync("/usr/bin/defaults", "read /Library/Preferences/com.apple.SoftwareUpdate LastFullSuccessfulDate", ct);
        if (lastUpd != null && DateTime.TryParse(lastUpd.Replace(" +0000", "Z"), out var lu))
            sec.Add(new CheckItem("Softwareupdate", L.F("zuletzt erfolgreich geprüft vor {0}", Days(DateTime.Now - lu)), (DateTime.Now - lu).TotalDays > 30 ? Level.Warn : Level.Ok));
        add("Sicherheit", sec);

        var power = await RunAsync("/usr/sbin/system_profiler", "SPPowerDataType -json", ct, 30000);
        if (power != null)
        {
            try
            {
                var root = JsonDocument.Parse(power).RootElement;
                foreach (var e in root.GetProperty("SPPowerDataType").EnumerateArray())
                {
                    if (!e.TryGetProperty("sppower_battery_health_info", out var h)) continue;
                    var cond = Str(h, "sppower_battery_health") ?? "";
                    var cap = Str(h, "sppower_battery_health_maximum_capacity");
                    var cycles = Num(h, "sppower_battery_cycle_count");
                    add("Akku", new List<CheckItem>
                    {
                        new("Akkuzustand", $"{cond}" + (cap != null ? L.F(" · {0} der ursprünglichen Kapazität", cap) : "") + (cycles is { } c ? L.F(" · {0:0} Ladezyklen", c) : ""),
                            cond is "Good" or "Normal" ? Level.Ok : Level.Warn),
                    });
                }
            }
            catch { }
        }

        var reports = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", "DiagnosticReports");
        try
        {
            var since = DateTime.Now.AddDays(-14);
            var files = Directory.GetFiles(reports).Where(f => File.GetLastWriteTime(f) > since).Select(Path.GetFileName).ToList();
            var apps = files.Where(f => f.EndsWith(".ips")).Select(f => f.Split('-', '_')[0]).GroupBy(x => x).OrderByDescending(g => g.Count()).Take(6).ToList();
            int panics = files.Count(f => f.Contains("panic", StringComparison.OrdinalIgnoreCase));
            add("Stabilität (letzte 14 Tage)", new List<CheckItem>
            {
                new("Kernel-Panics", panics == 0 ? L.T("keine") : panics.ToString(), panics == 0 ? Level.Ok : Level.Bad),
                new("Programmabstürze", apps.Count == 0 ? L.T("keine") : string.Join(", ", apps.Select(g => $"{g.Key} ({g.Count()})")), apps.Sum(g => g.Count()) > 20 ? Level.Warn : Level.Info),
            });
        }
        catch { add("Stabilität (letzte 14 Tage)", new List<CheckItem> { new("Absturzberichte", L.T(na), Level.Info) }); }
    }

    /* ================================================================== gemeinsam */

    private static List<CheckItem> DriveItems(IEnumerable<DriveInfo> drives)
    {
        var list = new List<CheckItem>();
        foreach (var d in drives)
        {
            try
            {
                double pct = (double)d.AvailableFreeSpace / d.TotalSize;
                list.Add(new CheckItem(d.Name, L.F("{0} frei von {1} ({2:0} %)", DiskAnalyzer.FormatSize(d.AvailableFreeSpace), DiskAnalyzer.FormatSize(d.TotalSize), pct * 100),
                    pct < 0.05 || d.AvailableFreeSpace < 5_000_000_000 ? Level.Bad : pct < 0.15 ? Level.Warn : Level.Ok));
            }
            catch { }
        }
        return list;
    }

    private static async Task<List<CheckItem>> NetworkItemsAsync(CancellationToken ct)
    {
        var items = new List<CheckItem>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up
                         && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)))
            {
                var props = ni.GetIPProperties();
                var v4 = props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => $"{a.Address}/{a.PrefixLength}").ToList();
                if (v4.Count == 0) continue;
                var gw = props.GatewayAddresses.Select(g => g.Address).Where(a => !a.Equals(IPAddress.Any)).Select(a => a.ToString()).ToList();
                var dns = props.DnsAddresses.Select(a => a.ToString()).Take(3).ToList();
                bool apipa = v4.Any(a => a.StartsWith("169.254."));
                long speed = 0;
                try { speed = ni.Speed; } catch { }
                items.Add(new CheckItem(ni.Name, string.Join(", ", v4)
                    + (gw.Count > 0 ? L.F(" · Gateway {0}", string.Join(", ", gw)) : "")
                    + (dns.Count > 0 ? " · DNS " + string.Join(", ", dns) : "")
                    + (speed > 0 ? L.F(" · {0}", speed >= 1_000_000_000 ? $"{speed / 1e9:0.#} Gbit/s" : $"{speed / 1e6:0} Mbit/s") : ""),
                    apipa ? Level.Warn : Level.Info));
                if (apipa) items.Add(new CheckItem(ni.Name, L.T("keine Adresse vom DHCP-Server erhalten (169.254.x.x)"), Level.Warn));
            }
        }
        catch { }

        // Internet: Namensauflösung und HTTPS-Verbindung
        bool dnsOk = false;
        try { dnsOk = (await Dns.GetHostAddressesAsync("www.example.com", ct)).Length > 0; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } catch { }
        bool tcpOk = false;
        try
        {
            using var c = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(4000);
            await c.ConnectAsync("1.1.1.1", 443, cts.Token);
            tcpOk = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        items.Add(new CheckItem("Internet", tcpOk && dnsOk ? L.T("erreichbar (DNS und HTTPS)")
            : tcpOk ? L.T("Verbindung ok, aber DNS-Auflösung schlägt fehl") : dnsOk ? L.T("DNS ok, aber keine HTTPS-Verbindung (Firewall/Proxy?)") : L.T("nicht erreichbar"),
            tcpOk && dnsOk ? Level.Ok : Level.Bad));
        return items;
    }

    /// <summary>Uhrzeit per SNTP mit time.windows.com bzw. pool.ntp.org vergleichen – falsche Uhr stört Anmeldung, Zertifikate, 2FA.</summary>
    private static async Task<List<CheckItem>> TimeItemsAsync(CancellationToken ct)
    {
        foreach (var server in new[] { "time.windows.com", "pool.ntp.org" })
        {
            var offset = await NtpOffsetAsync(server, ct);
            if (offset == null) continue;
            double s = Math.Abs(offset.Value.TotalSeconds);
            return new List<CheckItem>
            {
                new("Systemuhr", L.F("Abweichung {0:0.0} s gegenüber {1}", offset.Value.TotalSeconds, server)
                    + (s > 30 ? L.T(" – zu groß: Anmeldungen (Kerberos, 2FA-Codes) und Zertifikatsprüfungen können scheitern") : ""),
                    s > 30 ? Level.Bad : s > 2 ? Level.Warn : Level.Ok),
                new("Zeitzone", TimeZoneInfo.Local.DisplayName),
            };
        }
        return new List<CheckItem> { new("Systemuhr", L.T("Zeitserver nicht erreichbar (UDP 123 gesperrt?)"), Level.Info) };
    }

    public static async Task<TimeSpan?> NtpOffsetAsync(string server, CancellationToken ct)
    {
        try
        {
            var addr = (await Dns.GetHostAddressesAsync(server, ct)).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (addr == null) return null;
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var req = new byte[48];
            req[0] = 0x1B;   // LI 0, Version 3, Client
            var t1 = DateTime.UtcNow;
            await udp.SendAsync(req, new IPEndPoint(addr, 123), ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(3000);
            var res = await udp.ReceiveAsync(cts.Token);
            var t4 = DateTime.UtcNow;
            if (res.Buffer.Length < 48) return null;
            DateTime Ts(int o)
            {
                ulong sec = (ulong)res.Buffer[o] << 24 | (ulong)res.Buffer[o + 1] << 16 | (ulong)res.Buffer[o + 2] << 8 | res.Buffer[o + 3];
                ulong frac = (ulong)res.Buffer[o + 4] << 24 | (ulong)res.Buffer[o + 5] << 16 | (ulong)res.Buffer[o + 6] << 8 | res.Buffer[o + 7];
                return new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(sec + frac / 4294967296.0);
            }
            DateTime t2 = Ts(32), t3 = Ts(40);
            return TimeSpan.FromTicks(((t2 - t1) + (t3 - t4)).Ticks / 2);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }
}

using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>
/// System-Check: Zustand des eigenen Geräts auf einen Blick – System, Hardware, Datenträger, Sicherheit,
/// Updates, Stabilität (Abstürze, Hardwarefehler), Geräte, Akku, Autostart, Netzwerk und Uhrzeit.
/// Windows: ein PowerShell-Lauf (nur lesend, ohne Administratorrechte) liefert die Daten als JSON;
/// macOS: Systembefehle (system_profiler, sw_vers, sysctl …), sandbox-tauglich; iOS: <see cref="DeviceHealth"/> der App. Bewertet wird hier im Kern.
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
        else if (Platform.DeviceHealth?.Invoke() is { } facts)
        {
            sink.Status("Sammle Gerätedaten …");
            IosSections(facts, Add);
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
        var items = new List<CheckItem>
        {
            new("Gesamtbewertung",
                bad > 0 ? L.F("{0} Probleme, {1} Warnungen", bad, warn) + (top.Count > 0 ? " – " + string.Join(", ", top) : "")
                : warn > 0 ? L.F("Gut – {0} Hinweise", warn) : L.T("Sehr gut – keine Probleme gefunden"),
                bad > 0 ? Level.Bad : warn > 0 ? Level.Warn : Level.Ok),
            new("Prüfpunkte", L.F("{0} OK · {1} Warnung · {2} Problem", ok, warn, bad)),
        };
        // Empfehlungen: Probleme zuerst, gleiche Empfehlung nur einmal (z. B. mehrere Laufwerke voll)
        // Ursache vor Symptom: eine zutreffende Intel-Diagnose erklärt Bluescreens und Hardwarefehler – sie kommt zuerst
        var fixes = all.Where(i => i.Fix != null).OrderByDescending(i => i.Level).ThenBy(i => i.Name.StartsWith("Intel") ? 0 : 1)
            .GroupBy(i => i.Fix).Select(g => g.First()).ToList();
        int n = 0;
        foreach (var f in fixes)
            items.Add(new CheckItem(L.F("{0}. {1}", ++n, f.Name), f.Fix, f.Level));
        if (fixes.Count == 0 && bad + warn == 0)
            items.Add(new CheckItem("Empfehlungen", L.T("keine – das System ist in gutem Zustand"), Level.Ok));
        return new CheckSection(L.F("Ergebnis und Empfehlungen für {0}", DeviceName), items);
    }

    /// <summary>Name des geprüften Geräts für Überschrift und Bericht (iOS liefert keinen Rechnernamen).</summary>
    public static string DeviceName => OperatingSystem.IsIOS() ? L.F("dieses {0}", Platform.DeviceHealth?.Invoke()?.Kind ?? "Gerät") : Environment.MachineName;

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
        sys.Add(new CheckItem("Windows", osText + (osNote == null ? "" : " – " + L.T(osNote)), osLevel).WithFix(build == 19045
            ? "Auf Windows 11 umsteigen: Einstellungen → Windows Update → „Auf Windows 11 aktualisieren“. Erfüllt die Hardware die Anforderungen nicht (App „PC-Integritätsprüfung“), Erweiterte Sicherheitsupdates (ESU) buchen oder den PC ersetzen."
            : "Einstellungen → Windows Update → „Nach Updates suchen“ und das angebotene Funktionsupdate (24H2/25H2) installieren. Vorher Daten sichern."));
        var act = Arr(j, "activation").Select(a => a.ToString()).ToList();
        if (act.Count > 0)
            sys.Add(new CheckItem("Aktivierung", act.Contains("1") ? L.T("aktiviert") : L.T("nicht aktiviert"), act.Contains("1") ? Level.Ok : Level.Warn)
                .WithFix("Einstellungen → System → Aktivierung öffnen und die Problembehandlung starten bzw. einen gültigen Produktschlüssel eingeben. Bei Firmen-PCs: Lizenz (Microsoft 365 / Volumenlizenz) prüfen."));
        if (Date(j, "os", "boot") is { } boot)
        {
            var up = now - boot;
            sys.Add(new CheckItem("Laufzeit", L.F("seit {0} (Neustart am {1:g})", Days(up), boot),
                up.TotalDays > 14 ? Level.Warn : Level.Ok)
                .WithFix("PC neu starten (Start → Ein/Aus → Neu starten, nicht „Herunterfahren“ – das ist bei Schnellstart kein echter Neustart). Updates werden erst dann wirksam."));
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
                + (load is { } l ? L.F(" · Auslastung {0:0} %", l) : ""), load > 90 ? Level.Warn : Level.Info)
                .WithFix("Task-Manager (Strg+Umschalt+Esc) → Prozesse nach CPU sortieren und das auslastende Programm beenden bzw. aktualisieren. Dauerhaft hohe Last ohne erkennbares Programm: Virenscan durchführen."));
        }
        if (Num(j, "os", "totalMem") is { } total && Num(j, "os", "freeMem") is { } free && total > 0)
        {
            double used = 1 - free / total;
            hw.Add(new CheckItem("Arbeitsspeicher", L.F("{0} gesamt · {1:0} % belegt", Size(total), used * 100),
                used > 0.92 ? Level.Warn : total < 7.5e9 ? Level.Warn : Level.Ok)
                .WithFix(total < 7.5e9
                    ? "Arbeitsspeicher aufrüsten – für Windows 11 mit Office und Browser sind 16 GB empfehlenswert."
                    : "Nicht benötigte Programme und Browser-Tabs schließen, Autostart reduzieren. Bleibt die Auslastung dauerhaft so hoch, Arbeitsspeicher aufrüsten."));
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
            st.Add(new CheckItem("Bluescreens", bug == 0 ? L.F("keine in {0} Tagen", days) : L.F("{0} in {1} Tagen", bug, days), bug == 0 ? Level.Ok : Level.Bad)
                .WithFix("1. Grafik-, Chipsatz- und BIOS-Updates des Herstellers installieren. 2. Übertaktung und XMP/EXPO im BIOS testweise ausschalten. 3. Arbeitsspeicher prüfen: Windows-Speicherdiagnose (mdsched.exe) oder MemTest86. 4. Absturzursache ansehen: Speicherabbilder in C:\\Windows\\Minidump mit WinDbg oder BlueScreenView auswerten."));
            st.Add(new CheckItem("Unerwartete Abschaltungen", kp == 0 ? L.T("keine") : L.F("{0} (Absturz, Stromausfall oder Ausschalten am Netzschalter)", kp),
                kp == 0 ? Level.Ok : kp > 3 ? Level.Bad : Level.Warn)
                .WithFix(bug > 0
                    ? "Gehen mit den Bluescreens einher – siehe dort. Zusätzlich Netzteil und Stromversorgung (Steckerleiste, USV) prüfen."
                    : "Ohne Bluescreen meist Stromversorgung: Netzteil, Kabel, Steckerleiste/USV prüfen; PC nicht am Netzschalter ausschalten. Bei Notebooks Akku und Netzteil prüfen."));
            st.Add(new CheckItem("Hardwarefehler (WHEA)", whea == 0 ? L.T("keine") : L.F("{0} gemeldet – Prozessor, Arbeitsspeicher oder PCIe-Gerät meldet Fehler", whea),
                whea == 0 ? Level.Ok : Level.Bad)
                .WithFix("Hardware gezielt testen: Arbeitsspeicher (mdsched.exe/MemTest86), Prozessor (Hersteller-Diagnosetool, z. B. Intel Processor Diagnostic Tool), BIOS-Standardwerte laden und Übertaktung/XMP ausschalten. Details: Ereignisanzeige → System → Quelle „WHEA-Logger“."));
            if (disk > 0) st.Add(new CheckItem("Datenträgerfehler", L.F("{0} Warnungen/Fehler von Datenträger oder Dateisystem", disk), Level.Warn)
                .WithFix("Datensicherung prüfen! Dann Laufwerk testen: Eingabeaufforderung als Administrator → chkdsk C: /scan, dazu das Herstellertool (z. B. WD Dashboard, Samsung Magician, Crucial Storage Executive) für die SMART-Werte. Bei externen Laufwerken auch Kabel und USB-Anschluss tauschen."));
            st.Add(new CheckItem("Programmabstürze", crashTotal == 0 ? L.T("keine")
                : L.F("{0} in {1} Tagen", crashTotal, days) + ": " + string.Join(", ", crashes.Take(6).Select(c => $"{c.App} ({c.Count})")),
                crashTotal > 40 ? Level.Warn : Level.Info)
                .WithFix(L.F("Die häufig abstürzenden Programme aktualisieren oder neu installieren ({0}). Stürzen viele verschiedene Programme ab, liegt die Ursache eher bei Hardware oder Treibern (siehe Bluescreens/Hardwarefehler).",
                    string.Join(", ", crashes.Take(3).Select(c => c.App)))));
            if (dotnet > 0) st.Add(new CheckItem(".NET-Abstürze", L.F("{0} in {1} Tagen", dotnet, days), dotnet > 10 ? Level.Warn : Level.Info)
                .WithFix("Häufige Abstürze verschiedener .NET-Programme mit Speicherzugriffsfehlern deuten auf instabile Hardware hin (Arbeitsspeicher, Prozessor). Erst die Hardware prüfen, dann betroffene Programme neu installieren."));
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
                    unstable ? Level.Bad : Level.Warn)
                    .WithFix("1. Neuestes BIOS von der Support-Seite des Mainboard-Herstellers installieren (enthält Microcode 0x12F oder neuer). 2. Im BIOS das Profil „Intel Default Settings“ bzw. „Intel Baseline“ wählen, Multicore Enhancement/Übertaktung aus. 3. Danach mit dem Intel Processor Diagnostic Tool testen."));
            else if (unstable)
                st.Add(new CheckItem("Intel-Prozessor (13./14. Gen.)", mcInfo + L.T(" ist aktuell – trotzdem Abstürze/Hardwarefehler. Das deutet auf einen bereits geschädigten Prozessor hin (bekanntes Problem dieser Serie). Mit dem Intel Processor Diagnostic Tool prüfen und den Austausch über die verlängerte Intel-Garantie anfragen."),
                    Level.Bad)
                    .WithFix("1. Intel Processor Diagnostic Tool (intel.de) ausführen. 2. Im BIOS „Intel Default Settings“ wählen und Übertaktung/XMP ausschalten – verringert die Abstürze oft, heilt die Schädigung aber nicht. 3. Austausch beantragen: Intel hat die Garantie für Core-Prozessoren der 13./14. Generation verlängert – über den Händler oder den Intel-Support (supporttickets.intel.com) mit Rechnung und Testergebnis."));
            else
                st.Add(new CheckItem("Intel-Prozessor (13./14. Gen.)", mcInfo + L.T(" – Schutz gegen das bekannte Spannungsproblem ist aktiv, keine Auffälligkeiten."), Level.Ok));
        }
        else if (whea > 0 && (bug > 0 || dotnet > 10))
            st.Add(new CheckItem("Einschätzung", L.T("Hardwarefehler zusammen mit Abstürzen deuten auf ein Hardwareproblem hin (Arbeitsspeicher, Prozessor, Übertaktung). Speichertest (mdsched) und BIOS-Standardwerte prüfen."), Level.Bad)
                .WithFix("Speichertest mit mdsched.exe oder MemTest86 durchführen, BIOS-Standardwerte laden (Übertaktung/XMP aus), BIOS und Chipsatztreiber aktualisieren. Bestehen die Fehler weiter, Hardware vom Fachhändler prüfen lassen."));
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
            dk.Add(new CheckItem(name, L.F("{0} frei von {1} ({2:0} %)", Size(fr), Size(size), pct * 100) + (blText == null ? "" : " · " + blText), level)
                .WithFix("Platz schaffen: Net-Stuff → Speicher-Checker zeigt, was den Platz belegt, und schlägt Gefahrloses zum Löschen vor. Außerdem: Einstellungen → System → Speicher → „Bereinigungsempfehlungen“ und Speicheroptimierung einschalten."));
            if (bl == 5 || bl == 2 && laptop && Str(v, "letter") == "C")
                dk.Add(new CheckItem(L.F("{0} Verschlüsselung", name), bl == 5
                    ? L.T("BitLocker ist angehalten – nach Updates normal, sollte aber wieder aufgenommen werden")
                    : L.T("Notebook ohne Laufwerksverschlüsselung – bei Verlust sind alle Daten lesbar. BitLocker bzw. Geräteverschlüsselung einschalten."), Level.Warn)
                    .WithFix(bl == 5
                        ? "BitLocker fortsetzen: Systemsteuerung → BitLocker-Laufwerkverschlüsselung → „Schutz fortsetzen“ (oder als Administrator: manage-bde -protectors -enable C:)."
                        : "Einstellungen → Datenschutz und Sicherheit → Geräteverschlüsselung (Home) bzw. Systemsteuerung → BitLocker-Laufwerkverschlüsselung (Pro) einschalten. Den Wiederherstellungsschlüssel im Microsoft-Konto bzw. an sicherer Stelle aufbewahren."));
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
                + (extra.Count > 0 ? " · " + string.Join(" · ", extra) : ""), level)
                .WithFix(level == Level.Bad
                    ? "Sofort alle Daten sichern und das Laufwerk austauschen – es meldet selbst einen Defekt."
                    : "Datensicherung aktuell halten und den Austausch planen; Zustand mit dem Herstellertool (SMART-Werte) beobachten."));
        }
        add("Datenträger", dk);

        // ---------------------------------------------------------------- Sicherheit
        var sec = new List<CheckItem>();
        var avs = Arr(j, "av").Select(a => (Name: Str(a, "name") ?? "?", State: (int)(Num(a, "state") ?? 0))).ToList();
        var thirdParty = avs.Where(a => !a.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase) && (a.State & 0x1000) != 0).ToList();
        var def = Get(j, "defender");
        if (thirdParty.Count > 0)
            sec.Add(new CheckItem("Virenschutz", string.Join(", ", thirdParty.Select(a => a.Name)) + ((thirdParty[0].State & 0xF0) == 0 ? L.T(" · aktiv, aktuell") : L.T(" · aktiv, Signaturen veraltet")),
                (thirdParty[0].State & 0xF0) == 0 ? Level.Ok : Level.Warn)
                .WithFix("Den installierten Virenschutz öffnen und die Signaturen aktualisieren; prüfen, ob die Lizenz noch gültig ist."));
        else if (def is { } d && d.ValueKind == JsonValueKind.Object)
        {
            bool rtp = Bool(d, "rtp") == true;
            var age = Num(d, "sigAge") ?? 0;
            sec.Add(new CheckItem("Microsoft Defender", (rtp ? L.T("Echtzeitschutz an") : L.T("Echtzeitschutz AUS"))
                + L.F(" · Signaturen {0:0} Tage alt", age) + (Bool(d, "tamper") == true ? L.T(" · Manipulationsschutz an") : L.T(" · Manipulationsschutz aus")),
                !rtp || age > 7 ? Level.Bad : age > 3 || Bool(d, "tamper") == false ? Level.Warn : Level.Ok)
                .WithFix("Windows-Sicherheit öffnen → Viren- und Bedrohungsschutz: Echtzeitschutz und Manipulationsschutz einschalten, unter „Schutzupdates“ nach Updates suchen. Lässt sich der Schutz nicht einschalten: Gruppenrichtlinie oder Schadsoftware prüfen (Microsoft Defender Offline-Scan)."));
        }
        else sec.Add(new CheckItem("Virenschutz", L.T("kein aktiver Virenschutz gefunden"), Level.Bad)
            .WithFix("Windows-Sicherheit öffnen und Microsoft Defender einschalten oder einen anderen Virenschutz installieren."));

        var fw = Arr(j, "firewall").Select(f => (Name: Str(f, "name"), On: Bool(f, "enabled") == true)).ToList();
        var fwProducts = Arr(j, "fwProducts").Select(f => f.ToString()).Where(s => s != "").ToList();
        if (fw.Count > 0)
        {
            var off = fw.Where(f => !f.On).Select(f => f.Name switch { "Domain" => L.T("Domäne"), "Private" => L.T("Privat"), "Public" => L.T("Öffentlich"), _ => f.Name }).ToList();
            sec.Add(new CheckItem("Firewall", off.Count == 0 ? L.T("in allen Profilen an")
                : fwProducts.Count > 0 ? L.F("Windows-Firewall aus ({0}) – ersetzt durch {1}", string.Join(", ", off), string.Join(", ", fwProducts))
                : L.F("AUS im Profil: {0}", string.Join(", ", off)),
                off.Count == 0 || fwProducts.Count > 0 ? Level.Ok : Level.Bad)
                .WithFix("Windows-Sicherheit → Firewall- und Netzwerkschutz → für Domäne, Privat und Öffentlich einschalten (oder als Administrator: netsh advfirewall set allprofiles state on)."));
        }
        if (Num(j, "uac") is { } uac)
            sec.Add(new CheckItem("Benutzerkontensteuerung (UAC)", uac == 1 ? L.T("an") : L.T("AUS – Programme laufen ohne Rückfrage mit vollen Rechten"), uac == 1 ? Level.Ok : Level.Bad)
                .WithFix("Systemsteuerung → Benutzerkonten → „Einstellungen der Benutzerkontensteuerung ändern“ → Standardstufe wählen und neu starten."));
        var sb = Num(j, "secureBoot");
        sec.Add(new CheckItem("Secure Boot", sb == 1 ? L.T("an") : sb == 0 ? L.T("aus – schützt vor Bootkits, für Windows 11 empfohlen (im UEFI einschalten)") : L.T("nicht verfügbar (Legacy-BIOS-Start)"),
            sb == 1 ? Level.Ok : Level.Warn)
            .WithFix(sb == 0
                ? "Beim Start ins UEFI-Setup (meist Entf oder F2) → Boot/Sicherheit → „Secure Boot“ aktivieren (bei ASUS: Boot → Secure Boot → OS Type „Windows UEFI mode“). Vorher den BitLocker-Wiederherstellungsschlüssel bereithalten."
                : "Windows startet im alten BIOS-Modus. Umstellung auf UEFI mit „mbr2gpt“ ist möglich, aber aufwendig – nur mit Datensicherung und bei Bedarf durch den Fachhändler."));
        if (Get(j, "tpm") is { } tpm && tpm.ValueKind == JsonValueKind.Object)
            sec.Add(Bool(tpm, "unknown") == true
                ? new CheckItem("TPM", L.T("nur mit Administratorrechten lesbar"), Level.Info)
                : new CheckItem("TPM", L.F("Version {0}", Str(tpm, "version")) + (Bool(tpm, "enabled") == true ? L.T(" · aktiv") : L.T(" · nicht aktiv")),
                    Bool(tpm, "enabled") == true ? Level.Ok : Level.Warn)
                    .WithFix("Im UEFI-Setup das TPM einschalten (Intel: „PTT“, AMD: „fTPM“)."));
        if (Bool(j, "smb1") == true) sec.Add(new CheckItem("SMBv1", L.T("eingeschaltet – veraltetes, unsicheres Protokoll (WannaCry). Abschalten, sofern kein Altgerät es braucht."), Level.Bad)
            .WithFix("PowerShell als Administrator: Disable-WindowsOptionalFeature -Online -FeatureName SMB1Protocol – danach neu starten. Alte NAS/Scanner, die nur SMBv1 können, ersetzen oder aktualisieren."));
        else if (Bool(j, "smb1") == false) sec.Add(new CheckItem("SMBv1", L.T("aus"), Level.Ok));
        if (Num(j, "rdp") is 0) sec.Add(new CheckItem("Remotedesktop", L.T("eingeschaltet – nur aus dem eigenen Netz bzw. über VPN erreichbar machen"), Level.Info));
        if (Bool(j, "guest") == true) sec.Add(new CheckItem("Gastkonto", L.T("aktiviert – deaktivieren"), Level.Warn)
            .WithFix("Eingabeaufforderung als Administrator: net user Gast /active:no (englisches Windows: net user Guest /active:no)."));
        if (Str(j, "autologon") == "1") sec.Add(new CheckItem("Automatische Anmeldung", L.T("eingeschaltet – jeder mit Zugriff auf den PC ist angemeldet"), Level.Warn)
            .WithFix("Win+R → netplwiz → „Benutzer müssen Benutzernamen und Kennwort eingeben“ anhaken; Bildschirmsperre mit Kennwort/PIN einrichten."));
        foreach (var s in Arr(j, "services"))
        {
            var name = Str(s, "name");
            bool critical = name is "WinDefend" or "mpssvc" or "EventLog" or "Dnscache" or "BFE" or "Winmgmt" or "CryptSvc";
            if (critical && Str(s, "status") != "Running" && !(name == "WinDefend" && thirdParty.Count > 0))
                sec.Add(new CheckItem(L.F("Dienst {0}", Str(s, "display")), L.F("läuft nicht ({0})", Str(s, "status")), Level.Bad)
                    .WithFix("Win+R → services.msc → Dienst starten und Starttyp „Automatisch“ setzen. Lässt er sich nicht starten, ist Schadsoftware möglich: Microsoft Defender Offline-Scan ausführen."));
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
                age > 90 ? Level.Bad : age > 45 ? Level.Warn : Level.Ok)
                .WithFix("Einstellungen → Windows Update → „Nach Updates suchen“ und alles installieren, danach neu starten. Hängt Windows Update: Einstellungen → System → Problembehandlung → Windows Update."));
        }
        else upd.Add(new CheckItem("Letztes Windows-Update", L.T("nicht ermittelbar"), Level.Info));
        if (Num(j, "updates", "failed") is > 0 and var failed)
            upd.Add(new CheckItem("Fehlgeschlagene Updates", L.F("{0} in den letzten 30 Tagen", failed) + (Str(j, "updates", "failedTitle") is { } ft ? ": " + ft : ""), Level.Warn)
                .WithFix("Einstellungen → System → Problembehandlung → Windows Update ausführen; mindestens 20 GB auf C: frei halten. Scheitert ein Update weiter, es aus dem Microsoft Update-Katalog (catalog.update.microsoft.com) herunterladen und manuell installieren."));
        var pending = Arr(j, "pendingReboot").Select(p => p.ToString()).ToList();
        if (pending.Count > 0) upd.Add(new CheckItem("Neustart ausstehend", string.Join(", ", pending.Select(L.T)) + L.T(" – Updates werden erst nach dem Neustart wirksam"), Level.Warn)
            .WithFix("PC neu starten (Start → Ein/Aus → Neu starten)."));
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
            dev.Add(new CheckItem(L.T(meaning), string.Join(", ", names), lvl).WithFix(g.Key == 28
                ? "Chipsatz- und Mainboardtreiber von der Support-Seite des PC- bzw. Mainboard-Herstellers installieren (Intel: Chipset Device Software / „Intel Driver & Support Assistant“). Alternativ: Einstellungen → Windows Update → Erweiterte Optionen → Optionale Updates → Treiberupdates."
                : "Geräte-Manager (Win+X → Geräte-Manager) → Gerät rechts anklicken → „Treiber aktualisieren“; hilft das nicht, Gerät deinstallieren und mit „Nach geänderter Hardware suchen“ neu erkennen lassen. Bei USB-Geräten anderen Anschluss/Kabel probieren."));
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
                    health < 0.6 ? Level.Bad : health < 0.8 ? Level.Warn : Level.Ok)
                    .WithFix("Akkutausch einplanen (Hersteller oder Fachhändler). Verlauf und Details: Eingabeaufforderung → powercfg /batteryreport."));
            }
            else bt.Add(new CheckItem("Akkuzustand", L.T("Kapazität nur mit Administratorrechten lesbar (oder: powercfg /batteryreport)"), Level.Info));
            add("Akku", bt);
        }

        // ---------------------------------------------------------------- Autostart
        var starts = Arr(j, "startup").Select(s => Str(s, "name")).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        if (starts.Count > 0)
            add("Autostart", new List<CheckItem>
            {
                new CheckItem("Programme beim Anmelden", L.F("{0}: {1}", starts.Count, string.Join(", ", starts.Take(20))),
                    starts.Count > 15 ? Level.Warn : Level.Info)
                    .WithFix("Task-Manager (Strg+Umschalt+Esc) → Autostart-Apps: nicht benötigte Programme deaktivieren – der PC startet schneller und hat mehr Arbeitsspeicher frei."),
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
            var text = (await outTask).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>
    /// Wie viele Hauptversionen hinter der aktuellen? Apple zählt seit 2025 nach Jahr (macOS 15 → 26, iOS 18 → 26),
    /// die neue Version erscheint im September. <paramref name="lastClassic"/>: letzte Version vor der Umstellung.
    /// </summary>
    internal static int AppleVersionsBehind(int major, int lastClassic, DateTime? now = null)
    {
        var d = now ?? DateTime.Now;
        int current = d.Month >= 10 ? d.Year - 1999 : d.Year - 2000;
        int Norm(int v) => v >= 26 ? lastClassic + (v - 25) : v;
        return Math.Max(0, Norm(current) - Norm(major));
    }

    private static DateTime? IsoDate(string s) =>
        DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime() : null;

    private static async Task MacSections(Action<string, List<CheckItem>> add, CancellationToken ct)
    {
        // Im Mac App Store läuft Net-Stuff in der App-Sandbox: fdesetup meldet dort fälschlich „Off“, Firewall-Werkzeug,
        // Update-Einstellungen und Absturzberichte sind gesperrt. system_profiler, sysctl, csrutil und spctl funktionieren.
        bool sandbox = Platform.IsSandboxed;
        var spText = await RunAsync("/usr/sbin/system_profiler",
            "SPSoftwareDataType SPHardwareDataType SPPowerDataType SPFirewallDataType SPInstallHistoryDataType -json -detailLevel mini", ct, 45000);
        JsonElement prof = default;
        try { if (spText != null) prof = JsonDocument.Parse(spText).RootElement.Clone(); } catch { }
        JsonElement First(string type) => Arr(prof, type).FirstOrDefault();

        var sw = First("SPSoftwareDataType");
        var hw = First("SPHardwareDataType");

        // ------------------------------------------------------------ System
        var sys = new List<CheckItem>();
        var ver = await RunAsync("/usr/bin/sw_vers", "-productVersion", ct);
        var buildVer = await RunAsync("/usr/bin/sw_vers", "-buildVersion", ct);
        int major = int.TryParse((ver ?? "").Split('.')[0], out var mj) ? mj : 0;
        int behind = major > 0 ? AppleVersionsBehind(major, 15) : 0;
        sys.Add(new CheckItem("macOS", $"{ver} ({buildVer})"
                + (behind >= 3 ? L.T(" – bekommt keine Sicherheitsupdates mehr") : behind == 2 ? L.T(" – Apple liefert Sicherheitsupdates nur für die aktuelle und die zwei vorherigen macOS-Versionen") : ""),
                major == 0 ? Level.Info : behind >= 3 ? Level.Bad : behind == 2 ? Level.Warn : Level.Ok)
            .WithFix("Systemeinstellungen → Allgemein → Softwareupdate → auf die aktuelle macOS-Version aktualisieren (vorher Time-Machine-Backup). Unterstützt der Mac sie nicht mehr: Ersatz einplanen."));

        var mem = await RunAsync("/usr/sbin/sysctl", "-n hw.memsize", ct);
        var chip = Str(hw, "chip_type") ?? await RunAsync("/usr/sbin/sysctl", "-n machdep.cpu.brand_string", ct);
        var modelId = Str(hw, "machine_model") ?? await RunAsync("/usr/sbin/sysctl", "-n hw.model", ct);
        var name = Str(hw, "machine_name");
        sys.Add(new CheckItem("Gerät", (name != null ? $"{name} ({modelId})" : modelId) + $" · {chip} · {Environment.ProcessorCount} " + L.T("Kerne")
            + (long.TryParse(mem, out var memBytes) ? " · " + DiskAnalyzer.FormatSize(memBytes) + " RAM" : "")));

        var boot = await RunAsync("/usr/sbin/sysctl", "-n kern.boottime", ct);
        if (boot != null && Regex.Match(boot, @"sec = (\d+)") is { Success: true } bm)
        {
            var up = DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds(long.Parse(bm.Groups[1].Value)).UtcDateTime;
            sys.Add(new CheckItem("Laufzeit", L.F("seit {0}", Days(up)), up.TotalDays > 30 ? Level.Warn : Level.Ok)
                .WithFix("Mac neu starten ( → Neustart) – manche Updates und Speicherfreigaben greifen erst danach."));
        }

        // Arbeitsspeicher: macOS lagert großzügig aus – maßgeblich ist der freie Anteil laut memory_pressure
        var mp = await RunAsync("/usr/bin/memory_pressure", "-Q", ct);
        int? free = mp != null && Regex.Match(mp, @"percentage:\s*(\d+)") is { Success: true } fm ? int.Parse(fm.Groups[1].Value) : null;
        var swap = await RunAsync("/usr/sbin/sysctl", "-n vm.swapusage", ct);
        double? swapMb = swap != null && Regex.Match(swap, @"used = ([\d.,]+)M") is { Success: true } sm
            && double.TryParse(sm.Groups[1].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var used) ? used : null;
        if (free != null || swapMb != null)
        {
            var parts = new List<string>();
            if (free != null) parts.Add(L.F("{0} % frei", free));
            if (swapMb != null) parts.Add(L.F("ausgelagert (Swap): {0}", DiskAnalyzer.FormatSize((long)(swapMb.Value * 1048576))));
            var lvl = free is < 10 ? Level.Bad : free is < 25 && swapMb > 4096 ? Level.Warn : free == null && swapMb > 8192 ? Level.Warn : Level.Ok;
            sys.Add(new CheckItem("Arbeitsspeicher", string.Join(" · ", parts), lvl)
                .WithFix("Arbeitsspeicher ist knapp: Aktivitätsanzeige → Speicher → speicherhungrige Apps beenden, Browser-Tabs schließen, Anmeldeobjekte reduzieren (Systemeinstellungen → Allgemein → Anmeldeobjekte)."));
        }
        add("System", sys);

        // ------------------------------------------------------------ Datenträger (APFS: System- und Datenvolume teilen sich den Platz)
        var volName = Str(sw, "boot_volume") ?? "Macintosh HD";
        add("Datenträger", DriveItems(new[] { new DriveInfo("/") }.Where(d => d.IsReady), _ => L.F("Startvolume „{0}“", volName)));

        // ------------------------------------------------------------ Sicherheit
        var sec = new List<CheckItem>();
        const string fvFix = "Systemeinstellungen → Datenschutz und Sicherheit → FileVault → „Einschalten“. Den Wiederherstellungsschlüssel sicher aufbewahren oder im iCloud-Account hinterlegen.";
        if (sandbox)
            sec.Add(new CheckItem("FileVault", L.T("von Apps aus dem App Store nicht abfragbar – bitte unter Systemeinstellungen → Datenschutz und Sicherheit → FileVault nachsehen (sollte an sein)"), Level.Info));
        else
        {
            var fv = await RunAsync("/usr/bin/fdesetup", "status", ct);
            sec.Add(new CheckItem("FileVault", fv == null ? L.T("nicht lesbar") : fv.Contains("On") ? L.T("an") : L.T("AUS – bei Verlust des Mac sind alle Daten lesbar"),
                fv == null ? Level.Info : fv.Contains("On") ? Level.Ok : Level.Bad).WithFix(fvFix));
        }

        var sipText = Str(sw, "system_integrity") ?? await RunAsync("/usr/bin/csrutil", "status", ct);
        if (sipText != null)
        {
            bool sipOn = sipText.Contains("enabled");
            sec.Add(new CheckItem("Systemintegritätsschutz (SIP)", sipOn ? L.T("an") : L.T("AUS"), sipOn ? Level.Ok : Level.Bad)
                .WithFix("Mac im Wiederherstellungsmodus starten (Apple Silicon: Ein/Aus gedrückt halten → Optionen; Intel: ⌘R), Terminal öffnen, „csrutil enable“ eingeben und neu starten."));
        }

        var gk = await RunAsync("/usr/sbin/spctl", "--status", ct);
        if (gk != null)
            sec.Add(new CheckItem("Gatekeeper", gk.Contains("enabled") ? L.T("an") : L.T("AUS – Apps aus beliebigen Quellen werden ohne Prüfung gestartet"),
                    gk.Contains("enabled") ? Level.Ok : Level.Bad)
                .WithFix("Terminal: „sudo spctl --master-enable“, danach unter Systemeinstellungen → Datenschutz und Sicherheit „App Store und verifizierte Entwickler“ wählen."));

        var fwState = Str(First("SPFirewallDataType"), "spfirewall_globalstate");
        if (fwState == null && !sandbox)
        {
            var fw = await RunAsync("/usr/libexec/ApplicationFirewall/socketfilterfw", "--getglobalstate", ct);
            fwState = fw == null ? null : fw.Contains("enabled") ? "limit" : "allow_all";
        }
        if (fwState != null)
        {
            bool fwOn = !fwState.EndsWith("allow_all");
            bool stealth = Str(First("SPFirewallDataType"), "spfirewall_stealthenabled") == "Yes";
            sec.Add(new CheckItem("Firewall",
                    !fwOn ? L.T("aus – im Firmennetz/unterwegs einschalten")
                    : (fwState.EndsWith("block_all") ? L.T("an, alle eingehenden Verbindungen blockiert") : L.T("an")) + (stealth ? L.T(" · Tarnmodus") : ""),
                    fwOn ? Level.Ok : Level.Warn)
                .WithFix("Systemeinstellungen → Netzwerk → Firewall einschalten."));
        }
        else sec.Add(new CheckItem("Firewall", L.T("nicht lesbar – Systemeinstellungen → Netzwerk → Firewall"), Level.Info));

        // Updates: Installationsverlauf (auch in der Sandbox lesbar)
        var apple = Arr(prof, "SPInstallHistoryDataType")
            .Where(e => Str(e, "package_source") == "package_source_apple")
            .Select(e => (Name: Str(e, "_name") ?? "", Date: IsoDate(Str(e, "install_date"))))
            .Where(e => e.Date != null).ToList();
        var lastOs = apple.Where(e => e.Name.StartsWith("macOS ")).MaxBy(e => e.Date);
        if (lastOs.Date is { } osDate)
        {
            var age = DateTime.Now - osDate;
            sec.Add(new CheckItem("Letztes Systemupdate", L.F("{0} am {1:d} (vor {2})", lastOs.Name, osDate, Days(age)), age.TotalDays > 90 ? Level.Warn : Level.Ok)
                .WithFix("Systemeinstellungen → Allgemein → Softwareupdate → nach Updates suchen; unter „Automatische Updates“ alles einschalten."));
        }
        var lastXp = apple.Where(e => e.Name.StartsWith("XProtect") || e.Name.StartsWith("MRT") || e.Name.Contains("Security Response")).MaxBy(e => e.Date);
        if (lastXp.Date is { } xpDate)
        {
            var age = DateTime.Now - xpDate;
            sec.Add(new CheckItem("Schutz vor Schadsoftware (XProtect)", L.F("aktualisiert am {0:d} (vor {1})", xpDate, Days(age)), age.TotalDays > 45 ? Level.Warn : Level.Ok)
                .WithFix("Systemeinstellungen → Allgemein → Softwareupdate → „Automatische Updates“ → „Sicherheitsmaßnahmen und Systemdateien installieren“ einschalten."));
        }
        add("Sicherheit und Updates", sec);

        // ------------------------------------------------------------ Akku
        foreach (var e in Arr(prof, "SPPowerDataType"))
        {
            var h = Get(e, "sppower_battery_health_info") ?? (Get(e, "sppower_battery_health") != null ? e : null);
            if (h is not { } bh) continue;
            var cond = Str(bh, "sppower_battery_health") ?? "";
            var cap = Str(bh, "sppower_battery_health_maximum_capacity")?.Replace(' ', ' ');
            var cycles = Num(bh, "sppower_battery_cycle_count");
            bool good = cond is "Good" or "Normal" or "";
            add("Akku", new List<CheckItem>
            {
                new CheckItem("Akkuzustand", (good ? L.T("normal") : cond) + (cap != null ? L.F(" · {0} der ursprünglichen Kapazität", cap) : "") + (cycles is { } c ? L.F(" · {0:0} Ladezyklen", c) : ""),
                        good ? Level.Ok : Level.Warn)
                    .WithFix("Systemeinstellungen → Batterie → Batteriezustand ansehen; bei „Service empfohlen“ den Akku im Apple Store oder bei einem autorisierten Servicepartner tauschen lassen."),
            });
            break;
        }

        // ------------------------------------------------------------ Stabilität (Absturzberichte – in der Sandbox gesperrt)
        if (sandbox) return;
        var reports = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", "DiagnosticReports");
        try
        {
            var since = DateTime.Now.AddDays(-14);
            var files = Directory.GetFiles(reports).Where(f => File.GetLastWriteTime(f) > since).Select(Path.GetFileName).ToList();
            var apps = files.Where(f => f.EndsWith(".ips")).Select(f => f.Split('-', '_')[0]).GroupBy(x => x).OrderByDescending(g => g.Count()).Take(6).ToList();
            int panics = files.Count(f => f.Contains("panic", StringComparison.OrdinalIgnoreCase));
            add("Stabilität (letzte 14 Tage)", new List<CheckItem>
            {
                new CheckItem("Kernel-Panics", panics == 0 ? L.T("keine") : panics.ToString(), panics == 0 ? Level.Ok : Level.Bad)
                    .WithFix("macOS aktualisieren, Peripherie (Docks, USB-Geräte) abziehen und prüfen, ob die Abstürze aufhören; Apple Diagnose starten (Apple Silicon: beim Start Ein/Aus gedrückt halten, dann ⌘D). Treten sie weiter auf: Apple Support."),
                new CheckItem("Programmabstürze", apps.Count == 0 ? L.T("keine") : string.Join(", ", apps.Select(g => $"{g.Key} ({g.Count()})")), apps.Sum(g => g.Count()) > 20 ? Level.Warn : Level.Info)
                    .WithFix("Häufig abstürzende Apps aktualisieren oder neu installieren."),
            });
        }
        catch { }
    }

    /* ================================================================== iOS / iPadOS */

    private static void IosSections(DeviceHealth f, Action<string, List<CheckItem>> add)
    {
        string kind = f.Kind ?? "iPhone";
        bool pad = kind == "iPad";
        string os = f.SystemName is { Length: > 0 } sn ? sn : pad ? "iPadOS" : "iOS";

        var sys = new List<CheckItem>();
        int major = int.TryParse((f.SystemVersion ?? "").Split('.')[0], out var mj) ? mj : 0;
        int behind = major > 0 ? AppleVersionsBehind(major, 18) : 0;
        sys.Add(new CheckItem(os, (f.SystemVersion ?? "?")
                + (behind >= 2 ? L.T(" – bekommt keine Sicherheitsupdates mehr") : behind == 1 ? L.T(" – nicht die aktuelle Hauptversion, nur noch eingeschränkt Sicherheitsupdates") : ""),
                major == 0 ? Level.Info : behind >= 2 ? Level.Bad : behind == 1 ? Level.Warn : Level.Ok)
            .WithFix(L.F("Einstellungen → Allgemein → Softwareupdate → auf die aktuelle Version aktualisieren und „Automatische Updates“ (inkl. Sicherheitsmaßnahmen) einschalten. Bietet das {0} keine neue Version mehr an: Ersatz einplanen.", kind)));
        sys.Add(new CheckItem("Gerät", (f.Model is { Length: > 0 } id && id != kind ? $"{kind} ({id})" : kind) + (f.MemoryBytes is { } m ? $" · {DiskAnalyzer.FormatSize(m)} RAM" : "") + $" · {Environment.ProcessorCount} " + L.T("Kerne")));
        if (f.Uptime is { } up)
            sys.Add(new CheckItem("Laufzeit", L.F("seit {0}", Days(up)), up.TotalDays > 30 ? Level.Warn : Level.Ok)
                .WithFix(L.F("{0} gelegentlich neu starten (Seitentaste und Lautstärketaste gedrückt halten → ausschalten) – manche Updates und Speicherfreigaben greifen erst danach.", kind)));
        add("System", sys);

        if (f.StorageTotal is > 0 && f.StorageFree is { } freeBytes)
        {
            long total = f.StorageTotal.Value;
            double pct = (double)freeBytes / total;
            add("Speicherplatz", new List<CheckItem>
            {
                new CheckItem(L.F("{0}-Speicher", kind), L.F("{0} frei von {1} ({2:0} %)", DiskAnalyzer.FormatSize(freeBytes), DiskAnalyzer.FormatSize(total), pct * 100),
                        freeBytes < 2_000_000_000 || pct < 0.05 ? Level.Bad : freeBytes < 5_000_000_000 || pct < 0.10 ? Level.Warn : Level.Ok)
                    .WithFix(L.F("Einstellungen → Allgemein → {0}-Speicher: Empfehlungen umsetzen (nicht verwendete Apps auslagern, große Videos und Anhänge löschen, Fotos in iCloud optimieren). Zu wenig Platz verhindert Updates.", kind)),
            });
        }

        var sec = new List<CheckItem>();
        if (f.PasscodeSet is { } pc)
            sec.Add(new CheckItem("Gerätecode", pc ? L.T("eingerichtet – Daten sind verschlüsselt geschützt") : L.T("KEIN Code – bei Verlust sind alle Daten zugänglich"), pc ? Level.Ok : Level.Bad)
                .WithFix("Einstellungen → Face ID & Code (bzw. Touch ID & Code) → „Code aktivieren“ – mindestens 6 Ziffern."));
        if (f.Biometry is { Length: > 0 } bio)
            sec.Add(new CheckItem(bio, f.BiometryNotEnrolled ? L.T("vorhanden, aber nicht eingerichtet") : L.T("eingerichtet"), f.BiometryNotEnrolled ? Level.Warn : Level.Ok)
                .WithFix(L.F("Einstellungen → {0} & Code → {0} einrichten – schneller entsperren macht einen langen Gerätecode alltagstauglich.", bio)));
        sec.Add(new CheckItem("Automatische Updates", L.T("von Apps nicht abfragbar – Einstellungen → Allgemein → Softwareupdate → Automatische Updates (alles einschalten)"), Level.Info));
        add("Sicherheit", sec);

        var power = new List<CheckItem>();
        if (f.BatteryLevel is { } bl)
            power.Add(new CheckItem("Ladestand", $"{bl * 100:0} %" + (f.BatteryCharging == true ? L.T(" · wird geladen") : ""),
                bl < 0.1 && f.BatteryCharging != true ? Level.Warn : Level.Ok)
                .WithFix(L.F("{0} laden.", kind)));
        power.Add(new CheckItem("Stromsparmodus", f.LowPowerMode ? L.T("an – Hintergrundaktivität und Leistung sind reduziert") : L.T("aus"), f.LowPowerMode ? Level.Warn : Level.Ok)
            .WithFix("Bei Messungen (Speedtest, Überwachung) den Stromsparmodus im Kontrollzentrum ausschalten – er drosselt Prozessor und Netzwerk."));
        power.Add(new CheckItem("Temperatur", f.ThermalState switch { 0 => L.T("normal"), 1 => L.T("erhöht"), 2 => L.T("hoch – Leistung wird gedrosselt"), _ => L.T("kritisch") },
                f.ThermalState >= 3 ? Level.Bad : f.ThermalState == 2 ? Level.Warn : Level.Ok)
            .WithFix(L.F("{0} abkühlen lassen: aus der Sonne nehmen, Hülle abnehmen, nicht gleichzeitig laden und stark nutzen.", kind)));
        if (!pad || f.BatteryLevel != null)
            power.Add(new CheckItem("Akkuzustand", L.T("von Apps nicht abfragbar – Einstellungen → Batterie → Batteriezustand (unter 80 % Kapazität: Tausch empfehlenswert)"), Level.Info));
        add("Akku und Temperatur", power);
    }

    /* ================================================================== gemeinsam */

    private static List<CheckItem> DriveItems(IEnumerable<DriveInfo> drives, Func<DriveInfo, string> label = null)
    {
        var list = new List<CheckItem>();
        foreach (var d in drives)
        {
            try
            {
                double pct = (double)d.AvailableFreeSpace / d.TotalSize;
                list.Add(new CheckItem(label?.Invoke(d) ?? d.Name, L.F("{0} frei von {1} ({2:0} %)", DiskAnalyzer.FormatSize(d.AvailableFreeSpace), DiskAnalyzer.FormatSize(d.TotalSize), pct * 100),
                    pct < 0.05 || d.AvailableFreeSpace < 5_000_000_000 ? Level.Bad : pct < 0.15 ? Level.Warn : Level.Ok)
                    .WithFix(OperatingSystem.IsMacOS()
                        ? "Platz schaffen: Net-Stuff → Speicher-Checker zeigt, was den Platz belegt. Außerdem: Systemeinstellungen → Allgemein → Speicher → Empfehlungen (Papierkorb automatisch leeren, in iCloud speichern)."
                        : "Platz schaffen: Net-Stuff → Speicher-Checker zeigt, was den Platz belegt, und schlägt Gefahrloses zum Löschen vor."));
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
            var up = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up
                         && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)).ToList();
            // 169.254.x.x ist auf Direktverbindungen (iPhone per USB, Thunderbolt-Bridge, Kabel zwischen zwei Geräten) normal –
            // ein Problem nur, wenn kein anderer Adapter ein Gateway hat
            bool anyGateway = up.Any(n => { try { return n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && g.Address.AddressFamily == AddressFamily.InterNetwork); } catch { return false; } });
            foreach (var ni in up)
            {
                var props = ni.GetIPProperties();
                var v4 = props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => $"{a.Address}/{a.PrefixLength}").ToList();
                if (v4.Count == 0) continue;
                var gw = props.GatewayAddresses.Select(g => g.Address).Where(a => !a.Equals(IPAddress.Any)).Select(a => a.ToString()).ToList();
                var dns = props.DnsAddresses.Select(a => a.ToString()).Take(3).ToList();
                bool apipa = v4.All(a => a.StartsWith("169.254.")) && !anyGateway;
                long speed = 0;
                try { speed = ni.Speed; } catch { }
                items.Add(new CheckItem(ni.Name, string.Join(", ", v4)
                    + (gw.Count > 0 ? L.F(" · Gateway {0}", string.Join(", ", gw)) : "")
                    + (dns.Count > 0 ? " · DNS " + string.Join(", ", dns) : "")
                    + (speed > 0 ? L.F(" · {0}", speed >= 1_000_000_000 ? $"{speed / 1e9:0.#} Gbit/s" : $"{speed / 1e6:0} Mbit/s") : ""),
                    apipa ? Level.Warn : Level.Info));
                if (apipa) items.Add(new CheckItem(ni.Name, L.T("keine Adresse vom DHCP-Server erhalten (169.254.x.x)"), Level.Warn)
                    .WithFix(OperatingSystem.IsWindows()
                        ? "Kabel bzw. WLAN-Verbindung prüfen, Router/DHCP-Server prüfen; Adresse neu anfordern (ipconfig /renew). Net-Stuff → DHCP-Test zeigt, ob ein DHCP-Server antwortet."
                        : OperatingSystem.IsMacOS() && Platform.IsSandboxed
                        ? "Kabel bzw. WLAN-Verbindung prüfen, Router/DHCP-Server prüfen; Adresse neu anfordern: Systemeinstellungen → Netzwerk → Dienst → Details → TCP/IP → „DHCP-Lease erneuern“."
                        : OperatingSystem.IsMacOS()
                        ? "Kabel bzw. WLAN-Verbindung prüfen, Router/DHCP-Server prüfen; Adresse neu anfordern: Systemeinstellungen → Netzwerk → Dienst → Details → TCP/IP → „DHCP-Lease erneuern“. Net-Stuff → DHCP-Test zeigt, ob ein DHCP-Server antwortet."
                        : "WLAN-Verbindung prüfen, Router/DHCP-Server prüfen; Einstellungen → WLAN → (i) → „Lease erneuern“."));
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
            tcpOk && dnsOk ? Level.Ok : Level.Bad)
            .WithFix(tcpOk
                ? "DNS-Server prüfen: in den Netzwerkeinstellungen den Router oder einen bekannten Resolver eintragen (z. B. 1.1.1.1). Net-Stuff → Resolver-Vergleich hilft bei der Auswahl."
                : dnsOk ? "Firewall, Proxy oder Virenschutz blockieren HTTPS – Proxy-Einstellungen und Sicherheitssoftware prüfen."
                : "Netzwerkkabel/WLAN, Router und Internetanschluss prüfen; Router neu starten. Net-Stuff → Ping und Traceroute zeigen, wo die Verbindung abbricht."));
        return items;
    }

    /// <summary>Uhrzeit per SNTP mit time.windows.com (Mac/iOS: time.apple.com) bzw. pool.ntp.org vergleichen – falsche Uhr stört Anmeldung, Zertifikate, 2FA.</summary>
    private static async Task<List<CheckItem>> TimeItemsAsync(CancellationToken ct)
    {
        foreach (var server in OperatingSystem.IsWindows() ? new[] { "time.windows.com", "pool.ntp.org" } : new[] { "time.apple.com", "pool.ntp.org" })
        {
            var offset = await NtpOffsetAsync(server, ct);
            if (offset == null) continue;
            double s = Math.Abs(offset.Value.TotalSeconds);
            return new List<CheckItem>
            {
                new CheckItem("Systemuhr", L.F("Abweichung {0:0.0} s gegenüber {1}", offset.Value.TotalSeconds, server)
                    + (s > 30 ? L.T(" – zu groß: Anmeldungen (Kerberos, 2FA-Codes) und Zertifikatsprüfungen können scheitern") : ""),
                    s > 30 ? Level.Bad : s > 2 ? Level.Warn : Level.Ok)
                    .WithFix(OperatingSystem.IsIOS()
                        ? "Einstellungen → Allgemein → Datum & Uhrzeit → „Automatisch einstellen“ einschalten."
                        : OperatingSystem.IsMacOS()
                        ? "Systemeinstellungen → Allgemein → Datum & Uhrzeit → „Uhrzeit und Datum automatisch einstellen“ einschalten."
                        : "Einstellungen → Zeit und Sprache → Datum und Uhrzeit → „Uhrzeit automatisch festlegen“ einschalten und „Jetzt synchronisieren“ (als Administrator auch: w32tm /resync). In Domänen: Zeitdienst des Domänencontrollers prüfen."),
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

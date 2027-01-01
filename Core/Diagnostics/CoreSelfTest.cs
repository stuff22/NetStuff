using System.IO;
using System.Text;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Diagnostics;

/// <summary>
/// Plattformunabhängiger Selbsttest des Kerns: Protokoll-Parser und Dienste ohne Oberfläche.
/// Aufruf: NetStuff.exe --selftest datei.txt (Windows) oder dotnet run --project CoreTests (jedes System).
/// </summary>
public static class CoreSelfTest
{
    /// <summary>„--part 2/4“ → (2, 4); ohne Angabe (1, 1) = alle Tests. Ungültige Angaben brechen ab, damit kein Test unbemerkt fehlt.</summary>
    public static (int Part, int Parts) PartFrom(string[] args)
    {
        int i = Array.IndexOf(args, "--part");
        if (i < 0) return (1, 1);
        var p = i + 1 < args.Length ? args[i + 1].Split('/') : [];
        if (p.Length != 2 || !int.TryParse(p[0], out var part) || !int.TryParse(p[1], out var parts) || part < 1 || part > parts)
            throw new ArgumentException("Aufruf: --part 1/4");
        return (part, parts);
    }

    /// <summary>Führt alle Tests aus; <paramref name="live"/> = zusätzlich echte Website-Kopie. Ergebnis: eine Zeile je Test (PASS/FAIL).</summary>
    public static async Task<string> RunAsync(bool live = false, Action<string> progress = null, int part = 1, int parts = 1)
    {
        var sb = new StringBuilder();
        void Log(string s) { sb.AppendLine(s); progress?.Invoke(s); }
        int number = 0;
        async Task T(string name, Func<Task<string>> f)
        {
            if (number++ % parts != part - 1) return;   // aufgeteilter Lauf: jeder Test gehört zu genau einem Teil
            try { Log($"PASS {name}: {await f()}"); }
            catch (Exception ex) { Log($"FAIL {name}: {ex.GetType().Name}: {ex.Message}"); }
        }

        // LLDP-Parser mit synthetischem Frame
        await T("LLDP-Parser", () =>
        {
            var f = new List<byte>();
            f.AddRange(new byte[] { 0x01, 0x80, 0xC2, 0, 0, 0x0E, 0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x88, 0xCC });
            void Tlv(int type, byte[] v) { int h = (type << 9) | v.Length; f.Add((byte)(h >> 8)); f.Add((byte)h); f.AddRange(v); }
            Tlv(1, new byte[] { 4, 0x00, 0x11, 0x22, 0x33, 0x44, 0x55 });
            Tlv(2, new byte[] { 5 }.Concat(Encoding.ASCII.GetBytes("Gi1/0/12")).ToArray());
            Tlv(3, new byte[] { 0, 120 });
            Tlv(5, Encoding.ASCII.GetBytes("core-sw01"));
            Tlv(127, new byte[] { 0x00, 0x80, 0xC2, 1, 0, 20 });
            Tlv(0, Array.Empty<byte>());
            var n = LldpCapture.Parse(f.ToArray());
            if (n?.DeviceName != "core-sw01" || n.PortId != "Gi1/0/12" || n.Vlan != "20") throw new Exception($"falsch: {n?.DeviceName}/{n?.PortId}/{n?.Vlan}");

            // Derselbe Rahmen in einer klassischen pcap-Datei (macOS: tcpdump -w), zweimal hintereinander
            var pcap = new List<byte>();
            pcap.AddRange(new byte[] { 0xD4, 0xC3, 0xB2, 0xA1, 2, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0, 0, 1, 0, 0, 0 });
            for (int k = 0; k < 2; k++)
            {
                pcap.AddRange(new byte[8]);
                pcap.AddRange(BitConverter.GetBytes(f.Count));
                pcap.AddRange(BitConverter.GetBytes(f.Count));
                pcap.AddRange(f);
            }
            var frames = PcapNg.ReadFrames(pcap.ToArray());
            var decoded = LldpCapture.Decode(frames);
            if (frames.Count != 2 || decoded.Count != 1 || decoded[0].DeviceName != "core-sw01") throw new Exception($"pcap: {frames.Count} Rahmen, {decoded.Count} Nachbarn");
            return Task.FromResult($"{n.DeviceName} {n.PortId} VLAN {n.Vlan} · pcap ✓");
        });

        // DHCP über Mitschnitt (macOS: tcpdump, weil der System-Client Port 68 belegt)
        await T("DHCP-Mitschnitt", () =>
        {
            const uint xid = 0x12345678;
            byte[] Frame(bool offer)
            {
                var d = new List<byte> { (byte)(offer ? 2 : 1), 1, 6, 0, 0x12, 0x34, 0x56, 0x78, 0, 0, 0x80, 0 };
                d.AddRange(new byte[4]);                                            // ciaddr
                d.AddRange(offer ? new byte[] { 10, 0, 0, 50 } : new byte[4]);     // yiaddr
                d.AddRange(new byte[8]);                                            // siaddr, giaddr
                d.AddRange(new byte[16 + 192]);                                     // chaddr, sname, file
                d.AddRange(new byte[] { 99, 130, 83, 99, 53, 1, (byte)(offer ? 2 : 1) });
                if (offer) d.AddRange(new byte[] { 54, 4, 10, 0, 0, 1, 1, 4, 255, 255, 255, 0, 3, 4, 10, 0, 0, 1, 51, 4, 0, 1, 81, 128 });
                d.Add(255);
                var udp = new List<byte> { 0, (byte)(offer ? 67 : 68), 0, (byte)(offer ? 68 : 67), (byte)((d.Count + 8) >> 8), (byte)(d.Count + 8), 0, 0 };
                udp.AddRange(d);
                var ip = new List<byte> { 0x45, 0, (byte)((udp.Count + 20) >> 8), (byte)(udp.Count + 20), 0, 0, 0, 0, 64, 17, 0, 0 };
                ip.AddRange(offer ? new byte[] { 10, 0, 0, 1 } : new byte[] { 10, 0, 0, 74 });
                ip.AddRange(new byte[] { 255, 255, 255, 255 });
                ip.AddRange(udp);
                var eth = new List<byte>();
                eth.AddRange(Enumerable.Repeat((byte)0xFF, 6)); eth.AddRange(new byte[] { 0, 0x11, 0x22, 0x33, 0x44, 0x55, 0x08, 0x00 });
                eth.AddRange(ip);
                return eth.ToArray();
            }
            // klassisches pcap mit Zeitstempeln: DISCOVER bei 1,000 s, OFFER bei 1,012 s
            var pcap = new List<byte> { 0xD4, 0xC3, 0xB2, 0xA1, 2, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0, 0, 1, 0, 0, 0 };
            foreach (var (f, usec) in new[] { (Frame(false), 0), (Frame(true), 12000) })
            {
                pcap.AddRange(BitConverter.GetBytes(1)); pcap.AddRange(BitConverter.GetBytes(usec));
                pcap.AddRange(BitConverter.GetBytes(f.Length)); pcap.AddRange(BitConverter.GetBytes(f.Length));
                pcap.AddRange(f);
            }
            var offers = DhcpTester.OffersFromFrames(PcapNg.ReadFramesTimed(pcap.ToArray()), xid);
            if (offers.Count != 1) throw new Exception($"{offers.Count} Angebote");
            var o = offers[0];
            if (o.Server != "10.0.0.1" || o.OfferedIp != "10.0.0.50" || o.SubnetMask != "255.255.255.0" || Math.Abs(o.Ms - 12) > 0.5)
                throw new Exception($"falsch: {o.Server} {o.OfferedIp} {o.SubnetMask} {o.Ms} ms");
            return Task.FromResult($"Server {o.Server} bietet {o.OfferedIp} an · {o.Ms:0} ms · Lease {o.Lease}");
        });

        // Sitemap-Parser (urlset mit CDATA, Entities, lastmod; Index)
        await T("Sitemap-Parser", () =>
        {
            const string set = "<?xml version=\"1.0\"?><urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">"
                + "<url><loc>https://example.com/b?x=1&amp;y=2</loc><lastmod>2026-11-20T10:00:00+01:00</lastmod></url>"
                + "<url>\n <loc><![CDATA[ https://example.com/%C3%BCber-uns ]]></loc>\n</url></urlset>";
            const string index = "<sitemapindex><sitemap><loc>https://example.com/s1.xml</loc></sitemap><sitemap><loc>https://example.com/s2.xml</loc></sitemap></sitemapindex>";
            var a = SitemapReader.Locs(set);
            var b = SitemapReader.Locs(index);
            if (a.Count != 2 || a[0].Loc != "https://example.com/b?x=1&y=2" || a[0].LastMod != "2026-11-20" || a[1].Loc != "https://example.com/%C3%BCber-uns" || b.Count != 2)
                throw new Exception($"falsch: {string.Join(" | ", a)} · Index {b.Count}");
            return Task.FromResult($"{a.Count} Links (lastmod {a[0].LastMod}) · Index mit {b.Count} Sitemaps");
        });

        // E-Mail-Header (Beispiel, offline)
        await T("E-Mail-Header", async () =>
        {
            var h = MailHeaderAnalyzer.Parse(MailHeaderAnalyzer.Sample + "\nHallo, das ist der Text: kein Header\n");
            var hops = MailHeaderAnalyzer.Hops(h);
            if (hops.Count != 3) throw new Exception($"{hops.Count} Stationen");
            if (hops[0].Ip != "203.0.113.7" || hops[0].With != "ESMTPSA" || hops[1].Ip != "198.51.100.25" || hops[1].Tls != "TLS 1.3" || hops[1].Encrypted != true)
                throw new Exception($"Stationen falsch: {hops[0].Ip} {hops[0].With} · {hops[1].Ip} {hops[1].Tls}");
            if (hops[1].Delay != TimeSpan.FromSeconds(3)) throw new Exception($"Verzögerung {hops[1].Delay}");
            var subject = MailHeaderAnalyzer.Decode(h.First(x => x.Name == "Subject").Value);
            if (subject != "Angebot für das neue Netzwerk") throw new Exception("Betreff: " + subject);
            if (MailHeaderAnalyzer.Decode("=?iso-8859-1?B?R3L832U=?=") != "Grüße") throw new Exception("Latin-1-Dekodierung");
            var sink = new CheckCollector();
            await MailHeaderAnalyzer.AnalyzeAsync(MailHeaderAnalyzer.Sample, sink, lookupLocations: false);
            var verdict = sink.Sections[0].Items[0];
            if (verdict.Level != Level.Ok) throw new Exception("Urteil: " + verdict.Value);
            if (!sink.AllItems.Any(i => i.Name == "Antwortadresse weicht ab")) throw new Exception("Reply-To-Warnung fehlt");
            return $"{sink.Sections.Count} Abschnitte · {hops.Count} Stationen · {verdict.Value[..Math.Min(40, verdict.Value.Length)]} …";
        });

        // Speicher-Checker (Testordner im Temp-Verzeichnis)
        await T("Speicher-Checker", async () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "netstuff-selftest-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var data = new byte[2 * 1024 * 1024 + 123];
                new Random(42).NextBytes(data);
                Directory.CreateDirectory(Path.Combine(dir, "Fotos", "2024"));
                Directory.CreateDirectory(Path.Combine(dir, "Kopie"));
                Directory.CreateDirectory(Path.Combine(dir, "Archiv"));
                Directory.CreateDirectory(Path.Combine(dir, "Temp"));
                Directory.CreateDirectory(Path.Combine(dir, "Leer"));
                File.WriteAllBytes(Path.Combine(dir, "Fotos", "2024", "bild.jpg"), data);
                File.WriteAllBytes(Path.Combine(dir, "Kopie", "bild (1).jpg"), data);
                data[^1] ^= 0xFF;   // gleiche Größe, anderes Ende → kein Duplikat
                File.WriteAllBytes(Path.Combine(dir, "anders.jpg"), data);
                File.WriteAllBytes(Path.Combine(dir, "Archiv.zip"), new byte[1024 * 1024 + 5]);
                File.WriteAllBytes(Path.Combine(dir, "Temp", "x.tmp"), new byte[1000]);
                var old = Path.Combine(dir, "alt.txt");
                File.WriteAllText(old, "alt");
                File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddYears(-6));

                var scanner = new DiskAnalyzer();
                var root = await scanner.ScanAsync(dir, CancellationToken.None);
                long expected = 3L * data.Length + 1024 * 1024 + 5 + 1000 + 3;
                if (root.Size != expected || root.Files != 6 || root.Dirs != 6)
                    throw new Exception($"Summen falsch: {root.Size} B (erwartet {expected}), {root.Files} Dateien, {root.Dirs} Ordner");
                if (root.SubFolders[0].Name != "Fotos" && root.SubFolders[0].Name != "Kopie") throw new Exception("Sortierung: " + root.SubFolders[0].Name);
                var report = DiskAnalyzer.Analyze(root);
                if (!report.Hints.Any(h => h.Title == "Bereits entpackte Archive")) throw new Exception("entpacktes Archiv nicht erkannt");
                if (!report.Hints.Any(h => h.Title == "Temporäre Dateien")) throw new Exception("Temp-Ordner nicht erkannt");
                if (report.EmptyFolders != 2) throw new Exception($"{report.EmptyFolders} leere Ordner");
                var oldFiles = DiskAnalyzer.OldFiles(root, 5);
                if (oldFiles.Count != 1) throw new Exception($"{oldFiles.Count} alte Dateien");
                var dups = await DiskAnalyzer.FindDuplicatesAsync(root, 1024, null, CancellationToken.None);
                if (dups.Count != 1 || dups[0].Files.Count != 2 || dups[0].Wasted != data.Length)
                    throw new Exception($"Duplikate: {dups.Count} Gruppen " + string.Join(" | ", dups.Select(g => g.PathsText)));
                var dupText = dups[0].WastedText;

                // Löschen planen: Scan-Wurzel nie, Inhalt gewählter Ordner nur einmal, bei Duplikaten bleibt die erste Datei
                var fotos = root.Items.First(n => n.Name == "Fotos");
                var plan = DiskCleaner.Plan(new[] { root, fotos, fotos.Items[0], fotos.Items[0].Items[0] });
                if (plan.Items.Count != 1 || plan.Items[0] != fotos || plan.Files != 1 || plan.Folders != 2) throw new Exception("Löschplan falsch");
                var dplan = DiskCleaner.PlanDuplicates(dups);
                if (dplan.Items.Count != 1 || dplan.Items[0] == dups[0].Files[0]) throw new Exception("Duplikat-Plan falsch");
                // Löschen nachbilden (ohne Papierkorb) und Baum bereinigen
                File.Delete(dplan.Items[0].FullPath);
                var result = new DeleteResult();
                result.Deleted.Add(dplan.Items[0]);
                DiskCleaner.ApplyToTree(result, dups);
                if (root.Size != expected - data.Length || root.Files != 5 || dups.Count != 0 || !dplan.Items[0].IsRemoved)
                    throw new Exception($"Baum nach dem Löschen: {root.Size} B, {root.Files} Dateien, {dups.Count} Gruppen");
                return $"{root.SizeText} in {root.Files} Dateien · {report.Hints.Count} Hinweise · 1 Duplikat ({dupText}) · Löschplan ok";
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });

        // Löschvorschläge: Namenszerlegung und geschützte Orte
        await T("Speicher-Checker: Namen & Schutz", () =>
        {
            var cases = new (string Name, bool Media, string Key, string Marker)[]
            {
                ("Angebot_v2", false, "angebot", "v2"),
                ("Angebot v3.1", false, "angebot", "v3.1"),
                ("Bericht (1)", false, "bericht", "(1)"),
                ("Bericht - Kopie", false, "bericht", "Kopie"),
                ("Kopie von Bericht", false, "bericht", "Kopie"),
                ("Setup-1.4.2", false, "setup", "1.4.2"),
                ("Plan_2025-03-01", false, "plan", "2025-03-01"),
                ("Plan 01.04.2025 final", false, "plan", "01.04.2025 final"),
                ("Vertrag_final2", false, "vertrag", "final2"),
                ("IMG_2024-05-01 12.30.15", true, "img 2024 05 01 12 30 15", ""),
                ("IMG_0001 (1)", true, "img 0001", "(1)"),
                ("Final", false, "final", ""),
                ("Scan_2019-09-27_21.47", false, "scan", "2019-09-27 21.47"),
                ("Traunfellner am 2019-11-26 um 08.42.00", false, "traunfellner am", "2019-11-26 um 08.42.00"),
                ("Protokoll_EB.43183.2021.24848.1", false, "protokoll eb 43183 2021 24848 1", ""),
            };
            foreach (var c in cases)
            {
                var p = DiskCleanup.ParseName(c.Name, c.Media);
                if (p.Key != c.Key || p.Marker != c.Marker) throw new Exception($"„{c.Name}“ → „{p.Key}“ / „{p.Marker}“ (erwartet „{c.Key}“ / „{c.Marker}“)");
            }
            var prot = new (string Path, CleanupSafety? Cap)[]
            {
                (@"C:\Windows\System32\drivers", CleanupSafety.Keep),
                (@"C:\Windows\Temp\x.tmp", CleanupSafety.Review),
                (@"C:\Program Files\App\cache", CleanupSafety.Keep),
                (@"C:\Users\anna\AppData\Local\Temp\x.tmp", null),
                (@"\\nas\daten\Windows\alt.bak", CleanupSafety.Keep),
                ("/System/Library/Caches", CleanupSafety.Keep),
                ("/Library/Caches/com.x", CleanupSafety.Review),
                ("/Users/anna/Library/Caches/com.x", null),
                ("/Users/anna/Pictures/Fotos-Mediathek.photoslibrary/resources/derivatives", CleanupSafety.Keep),
                ("/Users/anna/dev/app/.git/objects/pack/x.pack", CleanupSafety.Keep),
                ("/Applications/Xcode.app/Contents/x.dmg", CleanupSafety.Keep),
                ("/Volumes/Daten/Downloads/setup.dmg", null),
                ("/Users/anna/Library/CloudStorage/OneDrive-Firma/Kunden/log.log", CleanupSafety.Review),
                (@"C:\Users\anna\OneDrive - Firma\Dokumente\a.bak", CleanupSafety.Review),
            };
            foreach (var (path, cap) in prot)
                if (DiskCleanup.Protection(path)?.Cap != cap) throw new Exception($"{path}: {DiskCleanup.Protection(path)?.Cap} statt {cap}");
            return Task.FromResult($"{cases.Length} Namen, {prot.Length} Pfade");
        });

        // Blacklist-Check: Eingaben, Adressumkehr (RFC 5782), Rückgabecodes (ohne Netzwerk)
        await T("Blacklist-Check: Grundlagen", () =>
        {
            if (BlacklistChecker.Reverse(System.Net.IPAddress.Parse("192.0.2.10")) != "10.2.0.192") throw new Exception("IPv4 umkehren");
            var v6 = BlacklistChecker.Reverse(System.Net.IPAddress.Parse("2001:db8::1"));
            if (!v6.StartsWith("1.0.0.0.") || !v6.EndsWith(".8.b.d.0.1.0.0.2") || v6.Split('.').Length != 32) throw new Exception("IPv6 umkehren: " + v6);
            if (BlacklistChecker.ParseTarget("Office@IT-Stuff.at") != "it-stuff.at" || BlacklistChecker.ParseTarget("https://www.example.com/x") != "www.example.com"
                || BlacklistChecker.ParseTarget("[2001:db8::1]") != "2001:db8::1" || BlacklistChecker.ParseTarget("kein punkt") != null)
                throw new Exception("Eingabe erkennen");
            if (BlacklistChecker.RegisteredDomain("mail.kunde.co.at") != "kunde.co.at" || BlacklistChecker.RegisteredDomain("a.b.example.com") != "example.com")
                throw new Exception("registrierte Domain");
            var zen = BlacklistChecker.Lists.First(l => l.Zone == "zen.spamhaus.org");
            if (zen.Interpret(System.Net.IPAddress.Parse("127.0.0.10"))?.Level != Level.Warn || zen.Interpret(System.Net.IPAddress.Parse("127.0.0.2"))?.Level != Level.Bad
                || !zen.IsRefusal(System.Net.IPAddress.Parse("127.255.255.254")))
                throw new Exception("Spamhaus-Codes (PBL = Hinweis, SBL = gelistet, 127.255.255.254 = abgelehnt)");
            var uribl = BlacklistChecker.Lists.First(l => l.Zone == "multi.uribl.com");
            if (!uribl.IsRefusal(System.Net.IPAddress.Parse("127.0.0.1")) || uribl.Interpret(System.Net.IPAddress.Parse("127.0.0.2"))?.Level != Level.Bad)
                throw new Exception("URIBL-Codes");
            var hk = BlacklistChecker.Lists.First(l => l.Zone.StartsWith("hostkarma"));
            if (hk.Interpret(System.Net.IPAddress.Parse("127.0.0.1")) != null) throw new Exception("Hostkarma-Whitelist darf kein Treffer sein");
            if (BlacklistChecker.Lists.Select(l => l.Zone).Distinct().Count() != BlacklistChecker.Lists.Length) throw new Exception("doppelte Liste");
            return Task.FromResult($"{BlacklistChecker.IpListCount} IP-Listen, {BlacklistChecker.DomainListCount} Domain-Listen");
        });

        // SSH: Terminal-Emulator (ohne Netzwerk)
        await T("SSH: Terminal-Emulator", () =>
        {
            var t = new NetStuff.Services.Terminal.TerminalEmulator(20, 5);
            string Line(int r) => string.Concat(t.GetLine(r).Select(c => c.Text ?? " ")).TrimEnd();
            string resp = null;
            t.Response += r => resp = r;
            t.Feed("Hallo\r\nWelt \x1b[31mrot\x1b[0m");
            if (Line(0) != "Hallo" || Line(1) != "Welt rot") throw new Exception($"Text: '{Line(0)}' / '{Line(1)}'");
            if (t.GetLine(1)[5].Fg != 1 || t.GetLine(1)[8].Fg != -1) throw new Exception("Farbe (SGR 31/0)");
            t.Feed("\x1b[38;2;10;20;30mX\x1b[38;5;196mY");
            if (t.GetLine(1)[8].Fg != (0x1000000 | (10 << 16) | (20 << 8) | 30) || t.GetLine(1)[9].Fg != 196) throw new Exception("TrueColor/256 Farben");
            t.Feed("\x1b[3;5HZ\x1b[6n");
            if (Line(2) != "    Z" || resp != "\x1b[3;6R") throw new Exception($"Cursor: '{Line(2)}' {resp?.Replace("\x1b", "ESC")}");
            t.Feed("\x1b[2J\x1b[H");
            if (Line(0) != "" || t.CursorX != 0 || t.CursorY != 0) throw new Exception("Bildschirm löschen");
            // Zeilenumbruch am Rand und Scrollback
            t.Feed(new string('a', 25) + "\r\n1\r\n2\r\n3\r\n4");
            if (Line(0) != new string('a', 20) && t.ScrollbackCount < 1) throw new Exception("Umbruch/Scrollback");
            if (Line(4) != "4" || t.ScrollbackCount < 1) throw new Exception($"Scrollen: '{Line(4)}', Scrollback {t.ScrollbackCount}");
            // Zweitpuffer (vim/htop) stellt den Inhalt danach wieder her
            t.Feed("\x1b[?1049h\x1b[HVIM\x1b[?1049l");
            if (Line(4) != "4" || t.IsAltScreen) throw new Exception("Zweitpuffer");
            // Scrollbereich + Zeilen einfügen
            t.Feed("\x1b[2J\x1b[H1\r\n2\r\n3\r\n4\r\n5\x1b[2;4r\x1b[2H\x1b[L\x1b[r");
            if (Line(1) != "" || Line(2) != "2" || Line(3) != "3" || Line(4) != "5") throw new Exception($"Scrollbereich: {Line(1)}|{Line(2)}|{Line(3)}|{Line(4)}");
            // Zeilenzeichen (mc, dialog)
            t.Feed("\x1b[H\x1b(0lqk\x1b(B");
            if (!Line(0).StartsWith("┌─┐")) throw new Exception("Zeilenzeichen: " + Line(0));
            // UTF-8 über Paketgrenzen
            var bytes = System.Text.Encoding.UTF8.GetBytes("\x1b[2J\x1b[HÄö€");
            t.Feed(bytes, 0, 9); t.Feed(bytes, 9, bytes.Length - 9);
            if (Line(0) != "Äö€") throw new Exception("UTF-8: " + Line(0));
            t.Resize(30, 8);
            if (t.Cols != 30 || t.Rows != 8 || Line(0) != "Äö€") throw new Exception("Größe ändern");
            if (NetStuff.Services.Terminal.TerminalKeys.Encode(NetStuff.Services.Terminal.TermKey.Up, false, false, false, true) != "\x1bOA"
                || NetStuff.Services.Terminal.TerminalKeys.Encode(NetStuff.Services.Terminal.TermKey.Right, false, false, true, false) != "\x1b[1;5C"
                || NetStuff.Services.Terminal.TerminalKeys.Control('c') != "\x03")
                throw new Exception("Tastencodes");
            return Task.FromResult("Text, Farben, Cursor, Scrollen, Zweitpuffer, Scrollbereich, Zeilenzeichen, UTF-8, Tasten");
        });

        // SSH: Tresor-Verschlüsselung (nur im Speicher, nicht der echte Tresor)
        await T("SSH: Tresor-Verschlüsselung", () =>
        {
            var key = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2("Test-Master-1"u8.ToArray(), new byte[16], 1000,
                System.Security.Cryptography.HashAlgorithmName.SHA256, 64);
            var other = (byte[])key.Clone(); other[40] ^= 1;
            var enc = NetStuff.Services.Ssh.SshVault.Encrypt("geheim äöü 🔑", key);
            if (!enc.StartsWith("v1:") || enc.Contains("geheim")) throw new Exception("Format");
            if (NetStuff.Services.Ssh.SshVault.TryDecrypt(enc, key) != "geheim äöü 🔑") throw new Exception("Rundlauf");
            if (NetStuff.Services.Ssh.SshVault.Encrypt("geheim äöü 🔑", key) == enc) throw new Exception("IV nicht zufällig");
            if (NetStuff.Services.Ssh.SshVault.TryDecrypt(enc, other) != null) throw new Exception("falscher Schlüssel akzeptiert");
            var raw = Convert.FromBase64String(enc[3..]); raw[20] ^= 1;
            if (NetStuff.Services.Ssh.SshVault.TryDecrypt("v1:" + Convert.ToBase64String(raw), key) != null) throw new Exception("Manipulation nicht erkannt");
            return Task.FromResult("AES-256 + HMAC-SHA256, Manipulation erkannt");
        });

        // Cloud-Speicher: Zusammenführen beim Wechsel des Speicherorts (nur Testordner, nie der echte Speicherort)
        await T("Cloud-Speicher: Zusammenführen", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "netstuff-cloud-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                string local = Path.Combine(root, "lokal"), cloud = CloudStorage.FolderFor(Path.Combine(root, "OneDrive"));
                if (!cloud.EndsWith(Path.Combine("OneDrive", CloudStorage.FolderName))) throw new Exception("FolderFor: " + cloud);
                if (CloudStorage.FolderFor(cloud) != cloud) throw new Exception("FolderFor auf Net-Stuff-Ordner");
                Directory.CreateDirectory(Path.Combine(local, "projects"));
                Directory.CreateDirectory(Path.Combine(cloud, "projects"));
                File.WriteAllText(Path.Combine(local, "favorites.json"), "[{\"Name\":\"A\",\"Tool\":\"ping\",\"Target\":\"10.0.0.1\"}]");
                File.WriteAllText(Path.Combine(cloud, "favorites.json"), "[{\"Name\":\"B\",\"Tool\":\"dns\",\"Target\":\"it-stuff.at\"},{\"Name\":\"A\",\"Tool\":\"ping\",\"Target\":\"10.0.0.1\"}]");
                File.WriteAllText(Path.Combine(local, "history.json"), "[{\"Tool\":\"ping\",\"Target\":\"10.0.0.1\",\"Time\":\"2026-11-30T09:00:00\"}]");
                File.WriteAllText(Path.Combine(cloud, "history.json"), "[{\"Tool\":\"dns\",\"Target\":\"it-stuff.at\",\"Time\":\"2026-12-01T09:00:00\"}]");
                // p1: lokal neuer → gewinnt; p2: in der Cloud neuer → bleibt; p3: nur lokal → kommt dazu
                File.WriteAllText(Path.Combine(local, "projects", "p1.json"), "{\"Id\":\"p1\",\"Customer\":\"lokal neu\"}");
                File.WriteAllText(Path.Combine(cloud, "projects", "p1.json"), "{\"Id\":\"p1\",\"Customer\":\"cloud alt\"}");
                File.SetLastWriteTimeUtc(Path.Combine(cloud, "projects", "p1.json"), DateTime.UtcNow.AddDays(-1));
                File.WriteAllText(Path.Combine(local, "projects", "p2.json"), "{\"Id\":\"p2\",\"Customer\":\"lokal alt\"}");
                File.SetLastWriteTimeUtc(Path.Combine(local, "projects", "p2.json"), DateTime.UtcNow.AddDays(-1));
                File.WriteAllText(Path.Combine(cloud, "projects", "p2.json"), "{\"Id\":\"p2\",\"Customer\":\"cloud neu\"}");
                File.WriteAllText(Path.Combine(local, "projects", "p3.json"), "{\"Id\":\"p3\",\"Customer\":\"nur lokal\"}");
                File.WriteAllText(Path.Combine(cloud, CloudStorage.SharedSettingsFile), "{\"CompanyName\":\"Firma aus der Cloud\",\"Technician\":\"\"}");
                File.WriteAllText(Path.Combine(local, CloudStorage.SharedSettingsFile), "{\"CompanyName\":\"Firma lokal\",\"Technician\":\"Techniker lokal\"}");

                CloudStorage.Migrate(local, cloud);

                var fav = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(cloud, "favorites.json"))).AsArray();
                if (fav.Count != 2) throw new Exception($"Favoriten: {fav.Count} statt 2 (ohne Doppelte)");
                var hist = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(cloud, "history.json"))).AsArray();
                if (hist.Count != 2 || hist[0]["Tool"]?.ToString() != "dns") throw new Exception("Verlauf nicht zusammengeführt/sortiert");
                string Cust(string id) => System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(cloud, "projects", id + ".json")))["Customer"]?.ToString();
                if (Cust("p1") != "lokal neu" || Cust("p2") != "cloud neu" || Cust("p3") != "nur lokal")
                    throw new Exception($"Projekte: {Cust("p1")} / {Cust("p2")} / {Cust("p3")}");
                var shared = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(cloud, CloudStorage.SharedSettingsFile)));
                if (shared["CompanyName"]?.ToString() != "Firma aus der Cloud" || shared["Technician"]?.ToString() != "Techniker lokal")
                    throw new Exception("Firmendaten: Cloud muss gelten, leere Felder lokal auffüllen");
                if (Directory.GetFiles(cloud, ".*.tmp").Length > 0) throw new Exception("Hilfsdatei nicht entfernt");

                // Erkennung: ein Laufwerk mit vorhandenen Net-Stuff-Daten (anderes Gerät) hat Vorrang
                var empty = Path.Combine(root, "Dropbox");
                Directory.CreateDirectory(empty);
                var chosen = CloudStorage.ChooseAutomatically(new[] { new CloudProvider("Dropbox", empty), new CloudProvider("OneDrive", Path.Combine(root, "OneDrive")) });
                if (chosen?.Name != "OneDrive") throw new Exception("Automatische Wahl: " + chosen?.Name);
                return Task.FromResult("Listen, Projekte, Firmendaten, Auswahl");
            }
            finally { try { Directory.Delete(root, true); } catch { } }
        });

        // Beschädigte oder gesperrte Listen dürfen nie überschrieben werden (nur Testordner)
        await T("Speicher: beschädigte und gesperrte Dateien", () =>
        {
            var file = "selftest-" + Guid.NewGuid().ToString("N")[..8] + ".json";
            var root = Path.Combine(Path.GetTempPath(), "netstuff-store-" + Guid.NewGuid().ToString("N")[..8]);
            var oldData = Platform.DataDir;
            var oldDir = CloudStorage.TestDir(Path.Combine(root, "cloud"));
            try
            {
                Platform.DataDir = Path.Combine(root, "lokal");
                var path = Path.Combine(CloudStorage.Dir, file);
                List<Favorite> Load() => JsonStore.LoadList<Favorite>(file);
                Favorite F(string n) => new() { Name = n, Tool = "ping", Target = n };
                void Check(bool ok, string what) { if (!ok) throw new Exception(what); }

                JsonStore.SaveList(file, Enumerable.Range(1, 20).Select(i => F("Host " + i)));
                Check(Load().Count == 20, "Speichern/Laden");

                // abgeschnittene Datei: Sicherung laden, beschädigte Datei aufheben, Hinzufügen verliert nichts
                var whole = File.ReadAllText(path);
                File.WriteAllText(path, whole[..(whole.Length / 2)]);
                var list = Load();
                Check(list.Count == 20, $"beschädigt: {list.Count} statt 20 aus der Sicherung");
                Check(JsonStore.Notice.Contains(file), "kein Hinweis auf die beschädigte Datei");
                list.Insert(0, F("neu"));
                JsonStore.SaveList(file, list);
                Check(Load().Count == 21, "nach dem Speichern nicht 21");
                Check(Directory.GetFiles(JsonStore.BackupDir, "*-beschaedigt-*").Length == 1, "beschädigte Datei nicht aufgehoben");
                Check(JsonStore.Notice == "", "Hinweis bleibt stehen");

                // noch nicht aus iCloud geladen (Platzhalter): nichts schreiben, später zusammenführen
                var stub = Path.Combine(CloudStorage.Dir, "." + file + ".icloud");
                var cloud = File.ReadAllText(path);
                File.Delete(path);
                File.WriteAllText(stub, "");
                Directory.Delete(JsonStore.BackupDir, true);   // neues Gerät ohne Sicherung
                if (OperatingSystem.IsWindows())   // am Mac/iPhone würde der Test 5 s auf iCloud warten
                {
                    Check(!JsonStore.TryLoadList<Favorite>(file, out var none) && none.Count == 0, "Platzhalter als leer gelesen");
                    JsonStore.SaveList(file, new[] { F("unterwegs") });
                    Check(!File.Exists(path), "Datei trotz Platzhalter überschrieben");
                    File.Delete(stub);
                    File.WriteAllText(path, cloud);
                    // ohne neu zu laden zweimal speichern: Einträge aus der Cloud bleiben beide Male erhalten
                    JsonStore.SaveList(file, new[] { F("unterwegs") });
                    JsonStore.SaveList(file, new[] { F("unterwegs"), F("zweiter") });
                    Check(Load().Count == 23, $"zusammengeführt: {Load().Count} statt 23");

                    // Änderungen warten über einen Neustart hinweg (Datei gesperrt, App beendet, wieder lesbar)
                    using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        Load();
                        JsonStore.SaveList(file, new[] { F("gesperrt") });
                    }
                    Check(Load().Count == 24, "wartende Änderung nicht übernommen");
                    Check(Directory.GetFiles(JsonStore.BackupDir, "pending-*").Length == 0, "wartende Änderung nicht entfernt");
                }
                return Task.FromResult("Sicherung, Aufheben, Platzhalter, Sperre");
            }
            finally
            {
                Platform.DataDir = oldData;
                CloudStorage.TestDir(oldDir);
                try { Directory.Delete(root, true); } catch { }
            }
        });

        // Versionen vergleichen (Testordner)
        await T("Speicher-Checker: Versionen", async () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "netstuff-versions-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "Fotos"));
                Directory.CreateDirectory(Path.Combine(dir, "Library", "Caches", "com.test"));
                Directory.CreateDirectory(Path.Combine(dir, "Projekt", "Cache"));
                Directory.CreateDirectory(Path.Combine(dir, "Website", "wp-includes"));
                void W(string name, string text, int daysAgo)
                {
                    var p = Path.Combine(dir, name);
                    File.WriteAllText(p, text);
                    File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-daysAgo));
                }
                W("Angebot_v1.docx", "erste Fassung", 30);
                W("Angebot_v2.docx", "zweite Fassung, länger", 20);
                W("Angebot_v3.docx", "dritte Fassung, noch länger", 10);
                W("Bericht.pdf", "gleicher Inhalt", 5);
                W("Bericht (1).pdf", "gleicher Inhalt", 5);
                W("Setup-1.4.2.dmg", new string('a', 1_100_000), 60);   // Installer zählen erst ab 1 MB
                W("Setup-1.5.0.dmg", new string('b', 1_200_000), 3);
                W(Path.Combine("Fotos", "IMG_0001.jpg"), "a", 1);
                W(Path.Combine("Fotos", "IMG_0002.jpg"), "b", 1);
                W(Path.Combine("Library", "Caches", "com.test", "x.bin"), "cache", 30);
                W(Path.Combine("Projekt", "Cache", "Cache.php"), "<?php class Cache {}", 30);
                W(Path.Combine("Website", "wp-config.php"), "<?php", 30);
                W(Path.Combine("Website", "logo_v1.png"), "a", 30);
                W(Path.Combine("Website", "logo_v2.png"), "bb", 20);

                var root = await new DiskAnalyzer().ScanAsync(dir, CancellationToken.None);
                var groups = await DiskCleanup.FindVersionsAsync(root, null, CancellationToken.None);
                string Desc() => string.Join(" | ", groups.Select(g => g.Name + ": " + string.Join(", ", g.Files.Select(f => (f.Keep ? "*" : "") + f.Name + "=" + f.Safety))));
                if (groups.Count != 3) throw new Exception($"{groups.Count} Gruppen: {Desc()}");
                var angebot = groups.Single(g => g.Name == "angebot.docx");
                if (angebot.Keeper.Name != "Angebot_v3.docx" || angebot.Files.Count != 3) throw new Exception("Angebot: " + Desc());
                var bericht = groups.Single(g => g.Name == "bericht.pdf");
                if (bericht.Keeper.Name != "Bericht.pdf" || bericht.Files[1].Safety != CleanupSafety.Safe || bericht.Files[1].Identical != true)
                    throw new Exception("Bericht: " + Desc());
                if (groups.Single(g => g.Name == "setup.dmg").Keeper.Name != "Setup-1.5.0.dmg") throw new Exception("Setup: " + Desc());

                var report = DiskAnalyzer.Analyze(root);
                var sugg = DiskCleanup.Suggestions(report);
                var cache = sugg.FirstOrDefault(s => s.Name == "Caches");
                if (cache?.Safety != CleanupSafety.Safe) throw new Exception("Library/Caches: " + cache?.Safety);
                var codeCache = sugg.FirstOrDefault(s => s.Name == "Cache");
                if (codeCache?.Safety != CleanupSafety.Review) throw new Exception("Projekt/Cache: " + codeCache?.Safety);
                var dmg = sugg.FirstOrDefault(s => s.Name == "Setup-1.4.2.dmg");
                if (dmg?.Safety != CleanupSafety.Review) throw new Exception("Installer: " + dmg?.Safety);
                // Löschen aus den Reitern: „Behalten“ und „Nicht löschen“ werden nie zum Löschen übergeben
                var rows = new List<object>(angebot.Files) { cache, new CleanupSuggestion { Node = cache.Node, Safety = CleanupSafety.Keep } };
                var del = DiskCleanup.DeletableNodes(rows, out int skipped);
                if (skipped != 2 || del.Count != 3 || del.Contains(angebot.Keeper.Node)) throw new Exception($"Löschauswahl: {del.Count} löschbar, {skipped} übersprungen");
                var plan = DiskCleaner.Plan(del);
                if (plan.IsEmpty) throw new Exception("Löschplan leer");
                return $"{groups.Count} Gruppen · {DiskAnalyzer.FormatSize(groups.Sum(g => g.Reclaimable))} frei · {sugg.Count} Löschvorschläge";
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        });

        // CDP-Parser
        await T("CDP-Parser", () =>
        {
            var payload = new List<byte> { 2, 180, 0, 0 };
            void Tlv(int t, byte[] v) { int l = v.Length + 4; payload.AddRange(new[] { (byte)(t >> 8), (byte)t, (byte)(l >> 8), (byte)l }); payload.AddRange(v); }
            Tlv(1, Encoding.ASCII.GetBytes("access-sw2"));
            Tlv(3, Encoding.ASCII.GetBytes("FastEthernet0/7"));
            Tlv(0x0A, new byte[] { 0, 30 });
            var f = new List<byte> { 0x01, 0x00, 0x0C, 0xCC, 0xCC, 0xCC, 0, 1, 2, 3, 4, 5 };
            int len = payload.Count + 8;
            f.Add((byte)(len >> 8)); f.Add((byte)len);
            f.AddRange(new byte[] { 0xAA, 0xAA, 0x03, 0x00, 0x00, 0x0C, 0x20, 0x00 });
            f.AddRange(payload);
            var n = LldpCapture.Parse(f.ToArray());
            if (n?.DeviceName != "access-sw2" || n.PortId != "FastEthernet0/7" || n.Vlan != "30") throw new Exception("falsch");
            return Task.FromResult($"{n.DeviceName} {n.PortId} VLAN {n.Vlan}");
        });

        // Übersetzung
        await T("Übersetzung", () =>
        {
            var a = L.T("Übersicht");
            var b = L.T("63 Geräte gefunden");
            return Task.FromResult($"{L.Language}: '{a}' / '{b}'");
        });

        // iPerf3 gegen öffentliche Server
        // Öffentliche iPerf3-Server sind oft ausgelastet: der Reihe nach probieren, Fehler nur wenn keiner funktioniert
        await T("iPerf3 (öffentlicher Server)", async () =>
        {
            var errors = new List<string>();
            foreach (var host in new[] { "speedtest.wtnet.de", "ping.online.net", "iperf3.moji.fr" })
            {
                foreach (var port in PortCatalog.Parse("5200-5209"))
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(40000);
                        var up = await IperfClient.RunAsync(host, port, 4, 2, false, null, cts.Token);
                        var down = await IperfClient.RunAsync(host, port, 4, 2, true, null, cts.Token);
                        return $"{host}:{port}: ↑ {up.Mbps:0.0} (client {up.ClientMbps:0.0}) / ↓ {down.Mbps:0.0} Mbit/s, Retr {up.Retransmits}"
                               + (errors.Count > 0 ? $" (vorher: {string.Join("; ", errors)})" : "");
                    }
                    catch (IperfBusyException) { }
                    catch (Exception ex) { errors.Add($"{host}: {ex.GetType().Name}"); break; }
                }
            }
            throw new Exception("kein Server verfügbar: " + string.Join("; ", errors));
        });

        // SNMP gegen Gateway
        await T("SNMP Gateway", async () =>
        {
            var gw = NetUtil.ActiveIPv4().Select(x => x.Gateway).First(g => g != null);
            var s = new SnmpService(gw, 161, "public", false);
            try
            {
                var info = await s.SystemInfoAsync();
                return string.Join(" | ", info.Take(3).Select(i => $"{i.Name}={i.Value}"));
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or TimeoutException or OperationCanceledException
                                       || ex.GetType().Name.Contains("Timeout"))
            {
                // Die meisten Heimrouter sprechen kein SNMP – das ist kein Fehler des Programms
                return $"übersprungen – Gateway {gw} antwortet nicht auf SNMP ({ex.GetType().Name})";
            }
        });

        // Erreichbarkeit (ICMP über Platform.Icmp)
        await T("Ping 1.1.1.1", async () =>
        {
            var t = new PingStats { Host = "1.1.1.1" };
            using var cts = new CancellationTokenSource(3500);
            await PingRunner.RunAsync(t, new PingSettings { IntervalMs = 1000, TimeoutMs = 1500 }, cts.Token);
            if (t.Received == 0) throw new Exception($"keine Antwort ({t.Status})");
            return $"{t.Received}/{t.Sent} Antworten, Ø {t.AvgText}, Jitter {t.JitterText}";
        });
        await T("ICMP-Parser (macOS-Sender)", () =>
        {
            // Echo-Request wie gesendet (Seq 0x1234) – Prüfsumme muss sich selbst zu 0 ergänzen
            var req = new byte[] { 8, 0, 0, 0, 0xAB, 0xCD, 0x12, 0x34, 1, 2, 3, 4 };
            var cs = DatagramIcmpSender.Checksum(req);
            req[2] = (byte)(cs >> 8); req[3] = (byte)cs;
            if (DatagramIcmpSender.Checksum(req) != 0) throw new Exception("Prüfsumme falsch");

            static byte[] Ip(byte ttl, byte[] body) { var h = new byte[20 + body.Length]; h[0] = 0x45; h[8] = ttl; h[9] = 1; body.CopyTo(h, 20); return h; }
            var reply = Ip(57, new byte[] { 0, 0, 0, 0, 0xAB, 0xCD, 0x12, 0x34, 1, 2, 3, 4 });
            var r1 = DatagramIcmpSender.Parse4(reply, 0x1234);
            if (r1 is not { Status: System.Net.NetworkInformation.IPStatus.Success, Ttl: 57 }) throw new Exception("Echo-Antwort: " + r1);
            if (DatagramIcmpSender.Parse4(reply, 0x1235) != null) throw new Exception("fremde Sequenz akzeptiert");
            // Time Exceeded vom Router: äußerer IP-Kopf + ICMP 11 + innerer IP-Kopf + erste 8 Bytes des Echo-Requests
            var inner = Ip(1, req[..8]);
            var te = Ip(254, new byte[] { 11, 0, 0, 0, 0, 0, 0, 0 }.Concat(inner).ToArray());
            var r2 = DatagramIcmpSender.Parse4(te, 0x1234);
            if (r2 is not { Status: System.Net.NetworkInformation.IPStatus.TtlExpired }) throw new Exception("Time Exceeded: " + r2);
            // Linux-Variante ohne IP-Kopf
            var r3 = DatagramIcmpSender.Parse4(reply[20..], 0x1234);
            if (r3 is not { Status: System.Net.NetworkInformation.IPStatus.Success }) throw new Exception("ohne IP-Kopf: " + r3);
            return Task.FromResult("Echo, TTL, Time Exceeded und Sequenzprüfung korrekt");
        });

        await T("Path-MTU 1.1.1.1", async () =>
        {
            var r = await PathMtu.DiscoverAsync(System.Net.IPAddress.Parse("1.1.1.1"), 1500, null);
            if (!r.Reachable || r.Mtu < 1200 || r.Mtu > 1500) throw new Exception($"unplausibel: {r.Mtu}");
            return $"MTU {r.Mtu}, MSS {r.Mss}";
        });
        await T("Traceroute 1.1.1.1", async () =>
        {
            var hops = new List<TraceHop>();
            using var cts = new CancellationTokenSource(60000);
            await Traceroute.RunAsync(System.Net.IPAddress.Parse("1.1.1.1"), 20, 1000, hops, null, cts.Token);
            if (hops.Count == 0) throw new Exception("keine Hops");
            if (hops.Count >= 3 && hops.Take(hops.Count - 1).Where(h => h.Address != null).All(h => h.Address.ToString() == "1.1.1.1"))
                throw new Exception("alle Hops melden die Zieladresse – Router-Adressen fehlen (" + Icmp.Sender.GetType().Name + ")");
            var pts = Traceroute.MapPoints(null, hops);
            var echo = await Icmp.Sender.SendAsync(System.Net.IPAddress.Parse("1.1.1.1"), 2000, new byte[32], 128, false);
            if (echo.Status == System.Net.NetworkInformation.IPStatus.Success && echo.Ttl >= 128)
                throw new Exception($"Antwort-TTL {echo.Ttl} unplausibel (gesendeter statt empfangener Wert?)");
            return $"{hops.Count} Hops, Ziel {(hops[^1].Reached ? "erreicht" : "nicht erreicht")}, erster Hop {hops[0].Ip} {hops[0].Host}, Antwort-TTL {echo.Ttl} [{Icmp.Sender.GetType().Name}]";
        });

        // DNS & Web (echte Abfragen)
        static string Sum(CheckCollector c) =>
            $"{c.Sections.Count} Abschnitte, {c.AllItems.Count(i => i.Level == Level.Ok)} OK / {c.AllItems.Count(i => i.Level == Level.Warn)} Warn / {c.AllItems.Count(i => i.Level == Level.Bad)} Fehler";
        await T("DNS-Abfrage example.com", async () =>
        {
            var r = await DnsLookup.QueryAsync("example.com", "1.1.1.1", false, new[] { DnsClient.QueryType.A, DnsClient.QueryType.NS, DnsClient.QueryType.SOA });
            if (!r.Rows.Any(x => x.Type == "A") || !r.Rows.Any(x => x.Type == "NS")) throw new Exception("A/NS fehlen");
            return $"{r.Rows.Count} Einträge, DNSSEC {(r.Authenticated ? "validiert" : "nicht validiert")}";
        });
        await T("SSL/TLS cloudflare.com", async () =>
        {
            var c = new CheckCollector();
            await SslChecker.CheckAsync("cloudflare.com", 443, null, c);
            if (!c.Sections.Any(s => s.Title.Contains("Zertifikat")) || !c.AllItems.Any(i => i.Value.StartsWith("TLS 1.3") || i.Name == "TLS 1.3"))
                throw new Exception("Zertifikat/TLS 1.3 fehlt: " + Sum(c));
            return Sum(c);
        });
        await T("HTTP-Header example.com", async () =>
        {
            var c = new CheckCollector();
            await HttpHeaderChecker.CheckAsync(HttpHeaderChecker.ParseUrl("example.com"), new HttpHeaderOptions(), c);
            var grade = c.Sections.FirstOrDefault(s => s.Title.Contains("Note") || s.Title.Contains("grade"))?.Title;
            if (grade == null) throw new Exception("keine Sicherheitsnote: " + Sum(c));
            return $"{grade}; {Sum(c)}";
        });
        await T("Mail-Check gmail.com", async () =>
        {
            var c = new CheckCollector();
            await MailChecker.CheckAsync("gmail.com", new MailCheckOptions { DkimSelectors = new[] { "20230601", "google" }, SmtpTest = false }, c);
            if (!c.AllItems.Any(i => i.Name.StartsWith("MX ")) || !c.AllItems.Any(i => i.Value.StartsWith("v=spf1"))) throw new Exception("MX/SPF fehlen: " + Sum(c));
            return Sum(c);
        });
        await T("Domain-Check example.com", async () =>
        {
            var c = new CheckCollector();
            var summary = await DomainChecker.CheckAsync("example.com", false, c);
            if (c.Sections.Count < 6) throw new Exception("zu wenige Abschnitte: " + Sum(c));
            return $"{summary.Items[0].Value}; {Sum(c)}";
        });

        // Lokales Netz & Werkzeuge
        await T("Subnetzrechner", () =>
        {
            var v4 = SubnetCalculator.Calculate("192.168.10.77/22");
            string V(SubnetInfo s, string name) => s.Sections[0].Items.First(i => i.Name == L.T(name)).Value;
            if (V(v4, "Netzadresse") != "192.168.8.0/22" || V(v4, "Broadcast") != "192.168.11.255" || new string(V(v4, "Nutzbare Hosts").Where(char.IsDigit).ToArray()) != "1022")
                throw new Exception($"IPv4 falsch: {V(v4, "Netzadresse")} / {V(v4, "Broadcast")} / {V(v4, "Nutzbare Hosts")} Hosts");
            var mask = SubnetCalculator.Calculate("10.1.2.3 255.255.255.0");
            if (mask.Prefix != 24) throw new Exception("Maske → Präfix falsch");
            var (rows, _) = SubnetCalculator.Split(v4, 24);
            if (rows.Count != 4 || rows[3].Network != "192.168.11.0/24") throw new Exception("Aufteilen falsch");
            var v6 = SubnetCalculator.Calculate("2001:db8:abcd:12::1/48");
            if (V(v6, "Netz") != "2001:db8:abcd::/48") throw new Exception("IPv6 falsch: " + V(v6, "Netz"));
            if (SubnetCalculator.ReverseZone(NetUtil.ToUInt(System.Net.IPAddress.Parse("10.20.0.0")), 15) != "20–21.10.in-addr.arpa  " + L.F("({0} Zonen)", 2))
                throw new Exception("Reverse-Zone falsch");
            return Task.FromResult("IPv4, Maske, Aufteilen, IPv6, Reverse-Zone korrekt");
        });
        await T("Wake-on-LAN Paket", () =>
        {
            var p = WakeOnLan.MagicPacket(WakeOnLan.ParseMac("c8-5e-a9:8c.e0 38"));
            if (p.Length != 102 || p[0] != 0xFF || p[5] != 0xFF || p[6] != 0xC8 || p[101] != 0x38) throw new Exception("Paket falsch");
            try { WakeOnLan.ParseMac("12:34"); throw new Exception("ungültige MAC akzeptiert"); } catch (Exception ex) when (!ex.Message.Contains("akzeptiert")) { }
            return Task.FromResult("Magic Packet korrekt, ungültige MAC erkannt");
        });
        await T("Resolver-Vergleich", async () =>
        {
            var rows = ResolverBench.DefaultResolvers().Where(r => r.Address is "1.1.1.1" or "8.8.8.8" or "9.9.9.9" or "https://cloudflare-dns.com/dns-query").ToList();
            var summary = await ResolverBench.RunAsync(rows, "example.com", DnsClient.QueryType.A, 2);
            var ok = rows.Count(r => r.Level == Level.Ok);
            if (ok < 3) throw new Exception(string.Join("; ", rows.Select(r => $"{r.Name}: {r.Verdict} {r.Answer}")));
            return $"{ok}/{rows.Count} übereinstimmend · {summary}";
        });
        await T("Whois/RDAP", async () =>
        {
            var w = await WhoisLookup.WhoisAsync("example.com", null, true);
            var r = await WhoisLookup.RdapAsync("example.com");
            if (!w.Raw.Contains("whois", StringComparison.OrdinalIgnoreCase) || r.Summary.Count == 0) throw new Exception("leer");
            return $"Whois {w.Raw.Length} Zeichen, {w.Summary.Count} Felder · RDAP {r.Summary.Count} Felder";
        });
        await T("Port-Scanner 1.1.1.1", async () =>
        {
            using var cts = new CancellationTokenSource(30000);
            var open = await PortScanner.ScanAsync(System.Net.IPAddress.Parse("1.1.1.1"), new[] { 22, 53, 80, 443, 3389 },
                new PortScanSettings { TimeoutMs = 1500, Parallel = 5 }, null, null, cts.Token);
            if (!open.Any(p => p.Port == 443)) throw new Exception("443 nicht offen: " + string.Join(",", open.Select(p => p.Port)));
            var https = open.First(p => p.Port == 443);
            return $"offen: {string.Join(", ", open.Select(p => $"{p.Port}/{p.Service}"))} · 443: {https.Banner}";
        });

        // Übersicht, Netzwerkscanner, Auswertungen
        await T("Übersicht (Adapter)", () =>
        {
            var a = NetworkOverview.Adapters();
            var up = a.Where(x => x.Up).ToList();
            if (up.Count == 0) throw new Exception("kein aktiver Adapter");
            var main = up.First();
            return Task.FromResult($"{a.Count} Adapter, {up.Count} aktiv · {main.Name}: {string.Join(", ", main.Items.Where(i => i.Name is "IPv4" or "Gateway").Select(i => i.Value))}");
        });
        await T("Übersicht (öffentlich)", async () =>
        {
            var items = await NetworkOverview.PublicInfoAsync();
            var v4 = items.First(i => i.Name == L.T("Öffentliche IPv4"));
            if (v4.Level != Level.Ok) throw new Exception(v4.Value);
            return string.Join(" · ", items.Where(i => i.Name != L.T("Reverse-DNS")).Select(i => i.Value));
        });
        await T("Netzwerkscanner (Gateway)", async () =>
        {
            var gw = NetUtil.ActiveIPv4().Select(x => x.Gateway).First(g => g != null);
            using var cts = new CancellationTokenSource(30000);
            var hosts = await NetworkScanner.ScanAsync(new[] { gw }, new NetScanSettings { CheckPorts = true }, null, null, null, cts.Token);
            if (hosts.Count != 1) throw new Exception("Gateway nicht gefunden");
            var h = hosts[0];
            return $"{h.Ip} · {h.PingText} · MAC {(h.Mac == "" ? (Platform.HasArp ? "–" : "– (ARP auf dieser Plattform nicht verfügbar)") : h.Mac)} · {h.Vendor} · Typ „{h.Type}“ · Ports {h.Ports}";
        });
        await T("Geräteerkennung", () =>
        {
            ScanHost H(string vendor, string name, params int[] ports) { var h = new ScanHost { Address = System.Net.IPAddress.Parse("10.0.0.9"), Vendor = vendor, Hostname = name }; h.OpenPorts.AddRange(ports); return h; }
            var cases = new (ScanHost Host, string Expect)[]
            {
                (H("Brother Industries", "", 80, 9100), "Drucker"), (H("Synology", "diskstation", 5000, 445), "NAS"),
                (H("", "pc01.local", 135, 445, 3389), "Windows-PC/Server"), (H("Apple, Inc.", "christophs-iphone", 62078), "iPhone"),
                (H("Espressif", "shelly1"), "IoT-Gerät"), (H("", "", 22), "Linux / Netzwerkgerät"),
            };
            var fails = cases.Where(c => DeviceClassifier.Classify(c.Host) != c.Expect).Select(c => $"{c.Host.Vendor}/{c.Host.Hostname} → {DeviceClassifier.Classify(c.Host)}").ToList();
            if (fails.Count > 0) throw new Exception(string.Join("; ", fails));
            return Task.FromResult($"{cases.Length} Fälle korrekt");
        });
        await T("DHCP-Auswertung", () =>
        {
            var one = DhcpCheck.Evaluate(new List<DhcpOffer> { new() { Server = "10.0.0.1", RelayOrSource = "10.0.0.1", OfferedIp = "10.0.0.50", SubnetMask = "255.255.255.0", Router = "10.0.0.1", Dns = "10.0.0.1", Lease = "1 Tage" } });
            var two = DhcpCheck.Evaluate(new List<DhcpOffer> { new() { Server = "10.0.0.1", RelayOrSource = "10.0.0.1" }, new() { Server = "192.168.1.1", RelayOrSource = "192.168.1.1" } });
            if (one[0].Items[0].Level != Level.Ok || two[0].Items[0].Level != Level.Bad || one.Count != 2 || two.Count != 3) throw new Exception("Bewertung falsch");
            if (DhcpCheck.Evaluate(new()).Single().Items[0].Level != Level.Warn) throw new Exception("leere Antwort falsch");
            var mac = DhcpCheck.RandomMac();
            if ((mac[0] & 0x01) != 0 || (mac[0] & 0x02) == 0) throw new Exception("Zufalls-MAC nicht lokal/unicast");
            return Task.FromResult("1 Server ✓, 2 Server ✗ (Rogue), keine Antwort ⚠, Zufalls-MAC korrekt");
        });
        await T("WLAN-Auswertung", () =>
        {
            WlanBss B(string ssid, int mhz, int rssi, int width = 20, bool conn = false)
            {
                var b = new WlanBss { Ssid = ssid, Bssid = $"00:11:22:33:44:{mhz % 100:00}", FrequencyMhz = mhz, Rssi = rssi, WidthMhz = width, CenterMhz = mhz, Connected = conn };
                (b.Channel, b.Band) = WlanParser.ChannelOf(mhz);
                return b;
            }
            var nets = new List<WlanBss> { B("A", 2412, -40), B("B", 2417, -55), B("C", 2437, -45, conn: true), B("D", 5180, -60, 80) };
            var best = WlanAnalysis.BestChannels(nets, "2,4 GHz");
            if (best[0] != 11) throw new Exception("beste Kanalwahl falsch: " + string.Join(",", best));
            var advice = WlanAnalysis.ChannelAdvice(nets, "2,4 GHz");
            if (!advice.Contains("11") || !advice.Contains("„C“")) throw new Exception(advice);
            if (WlanAnalysis.ChannelAdvice(nets, "6 GHz") != "") throw new Exception("leeres Band");
            var bss = new WlanBss { FrequencyMhz = 5500 };
            (bss.Channel, bss.Band) = WlanParser.ChannelOf(5500);
            // RSN mit SAE + PSK, VHT 80 MHz um Kanal 106
            var ies = new byte[] { 48, 22, 1, 0, 0, 0x0F, 0xAC, 4, 1, 0, 0, 0x0F, 0xAC, 4, 2, 0, 0, 0x0F, 0xAC, 2, 0, 0x0F, 0xAC, 8, 192, 5, 1, 106, 0, 0, 0 };
            WlanParser.ParseIes(bss, ies, 0x11, 8);
            if (bss.Security != "WPA2/WPA3-Personal" || bss.WidthMhz != 80 || bss.Standard != "Wi-Fi 5 (ac)") throw new Exception($"{bss.Security} / {bss.WidthMhz} / {bss.Standard}");
            return Task.FromResult($"Kanalempfehlung 2,4 GHz: {string.Join(", ", best)} · Beacon-Parser: {bss.Security}, {bss.WidthMhz} MHz, {bss.Standard} · WLAN-Scan {(Platform.Wlan != null ? "verfügbar" : "auf dieser Plattform nicht verfügbar")}");
        });
        await T("SNMP-/LLDP-Auswertung", () =>
        {
            var sup = SnmpReport.Supplies(new List<(string, int, int)> { ("Toner Schwarz", 5, 100), ("Toner Cyan", 60, 100), ("Resttonerbehälter", -3, -2) });
            if (sup.Items[0].Level != Level.Bad || sup.Items[1].Level != Level.Ok || sup.Items[2].Level != Level.Info) throw new Exception("Tonerbewertung falsch");
            var lldp = LldpReport.Sections(new List<NeighborInfo> { new() { Protocol = "LLDP", DeviceName = "core-sw01", PortId = "Gi1/0/12", Vlan = "20", SourceMac = "00:11:22:33:44:55" } });
            if (lldp.Count != 1 || !lldp[0].Items.Any(i => i.Value == "20")) throw new Exception("LLDP-Bericht falsch");
            return Task.FromResult("Toner 5 % ✗ / 60 % ✓ / nicht messbar ℹ · LLDP-Bericht korrekt");
        });

        // Website-Kopierer: URL → lokaler Pfad
        await T("Kopierer Pfade", () =>
        {
            void Eq(string url, string mt, bool html, string expected)
            {
                var p = SiteCopier.MapPath(new Uri(url), mt, html).Replace('\\', '/');
                if (p != expected) throw new Exception($"{url} → {p} (erwartet {expected})");
            }
            Eq("https://www.ex.at/", "text/html", true, "www.ex.at/index.html");
            Eq("https://www.ex.at/kontakt", "text/html", true, "www.ex.at/kontakt.html");
            Eq("https://www.ex.at/a/b/", "text/html", true, "www.ex.at/a/b/index.html");
            Eq("https://www.ex.at/index.php", "text/html", true, "www.ex.at/index.html");
            Eq("https://www.ex.at/img/logo.png", "image/png", false, "www.ex.at/img/logo.png");
            Eq("https://www.ex.at/style.php", "text/css", false, "www.ex.at/style.css");
            Eq("https://ex.at:8080/x/con", "image/png", false, "ex.at_8080/x/_con.png");
            var q = SiteCopier.MapPath(new Uri("https://ex.at/wp/style.css?ver=6.1"), "text/css", false).Replace('\\', '/');
            if (!System.Text.RegularExpressions.Regex.IsMatch(q, @"^ex\.at/wp/style_[0-9a-f]{8}\.css$")) throw new Exception(q);
            return Task.FromResult("8 Zuordnungen korrekt");
        });

        // Website-Kopierer: Links umschreiben
        await T("Kopierer Links", () =>
        {
            var html = "<html><head><base href=\"/\"><link rel=\"stylesheet\" href=\"css/a.css?v=1\" integrity=\"sha-x\" crossorigin=\"anonymous\">" +
                       "<link rel=\"canonical\" href=\"https://ex.at/\"><style>body{background:url('img/bg.jpg')}</style>" +
                       "<script src=\"js/app.js\"></script><script>var u = \"<a href='x'>\";</script></head><body>" +
                       "<a href=\"/kontakt#form\">K</a> <a href=\"mailto:a@b.c\">M</a> <a href=\"https://andere.at/seite\">X</a>" +
                       "<img src=\"img/a.png\" srcset=\"img/a.png 1x, img/a@2x.png 2x\" alt=\"a &amp; b\"><div style=\"background-image:url(img/c.jpg)\"></div>" +
                       "</body></html>";
            var docUrl = new Uri("https://ex.at/de/start/");
            var local = new Dictionary<string, string>
            {
                ["https://ex.at/css/a.css?v=1"] = "css/a_1.css",
                ["https://ex.at/kontakt"] = "kontakt.html",
                ["https://ex.at/img/a.png"] = "img/a.png",
                ["https://ex.at/img/a@2x.png"] = "img/a%402x.png",
                ["https://ex.at/img/bg.jpg"] = "img/bg.jpg",
                ["https://ex.at/img/c.jpg"] = "img/c.jpg",
                ["https://ex.at/js/app.js"] = "js/app.js",
            };
            var found = new List<string>();
            var outp = SiteCopier.TestRewriteHtml(html, docUrl, u =>
            {
                if (u == null) return "";
                var k = u.GetLeftPart(UriPartial.Query);
                return local.TryGetValue(k, out var l) ? l + u.Fragment : u.AbsoluteUri;
            }, found);
            string[] must =
            {
                "href=\"css/a_1.css\"", "url(\"img/bg.jpg\")", "src=\"js/app.js\"", "href=\"kontakt.html#form\"", "href=\"mailto:a@b.c\"",
                "href=\"https://andere.at/seite\"", "srcset=\"img/a.png 1x, img/a%402x.png 2x\"", "url(&quot;img/c.jpg&quot;)",
                "<a href='x'>", "alt=\"a &amp; b\"",
            };
            foreach (var m in must) if (!outp.Contains(m)) throw new Exception($"fehlt: {m}\n{outp}");
            if (outp.Contains("integrity") || outp.Contains("crossorigin") || outp.Contains("base href")) throw new Exception("integrity/crossorigin/base nicht entfernt");
            if (!found.Contains("Page https://ex.at/kontakt#form") || !found.Contains("Resource https://ex.at/img/a@2x.png") || found.Any(f => f.Contains("canonical") || f.EndsWith("ex.at/")))
                throw new Exception("Erkennung: " + string.Join(" | ", found));
            return Task.FromResult($"{found.Count} Links erkannt und umgeschrieben");
        });

        // Website-Kopierer live (nur mit --copytest, lädt echte Daten)
        if (live)
            await T("Kopierer live", async () =>
            {
                var dir = Path.Combine(Path.GetTempPath(), "ns-copytest");
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                var c = new SiteCopier(new SiteCopyOptions { MaxDepth = 2, MaxFiles = 80, Parallel = 4, Foreign = ForeignMode.Ask }, dir);
                var asked = new List<string>();
                c.ForeignHostFound += h => { lock (asked) asked.Add(h.Host); c.Decide(h.Host, true); };
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                await c.RunAsync(new Uri("https://books.toscrape.com/"), cts.Token);
                if (c.StartFile == null) throw new Exception("Startseite fehlt");
                var start = File.ReadAllText(c.StartFile);
                var rx = new System.Text.RegularExpressions.Regex(@"(?:href|src)=""([^""]+)""");
                var links = rx.Matches(start).Select(m => m.Groups[1].Value).Where(l => !l.StartsWith("http") && !l.StartsWith("#")).ToList();
                var broken = links.Where(l => !File.Exists(Path.Combine(Path.GetDirectoryName(c.StartFile)!, Uri.UnescapeDataString(l.Split('#')[0])))).ToList();
                var absOwn = rx.Matches(start).Count(m => m.Groups[1].Value.StartsWith("https://books.toscrape.com"));
                return $"{c.FilesDone} Dateien, {c.PagesDone} Seiten, {SiteCopier.FormatSize(c.BytesDone)}, {c.Errors} Fehler; Start {Path.GetRelativePath(dir, c.StartFile)}; " +
                       $"{links.Count} lokale Links, {broken.Count} ohne Datei ({string.Join(", ", broken.Take(5))}), {absOwn} online belassen; gefragt: {string.Join(", ", asked)}";
            });

        await T("robots.txt", () =>
        {
            var r = RobotsRules.Parse("User-agent: Googlebot\nDisallow: /\n\nUser-agent: *\nDisallow: /intern/\nAllow: /intern/frei\nDisallow: /*.pdf$\n");
            if (!r.Allows("/") || r.Allows("/intern/x") || !r.Allows("/intern/frei/a") || r.Allows("/doc/a.pdf") || !r.Allows("/doc/a.pdf?x"))
                throw new Exception("falsch");
            return Task.FromResult("Regeln korrekt");
        });

        // Router-Hostliste: nachgebaute FRITZ!Box (TR-064 mit HTTP-Digest) – neue und alte FRITZ!OS-Variante
        foreach (var modern in new[] { true, false })
            await T(modern ? "TR-064 Hostliste (HostListPath)" : "TR-064 Hostliste (GetGenericHostEntry)", async () =>
            {
                using var fake = new FakeFritzBox(modern, "admin", "geheim");
                var noAuth = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "", "", "", default, fake.Port);
                if (noAuth.Hosts.Count != 0 || !noAuth.Summary.Contains("Kennwort")) throw new Exception("ohne Anmeldung: " + noAuth.Summary);
                var wrong = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "admin", "falsch", "", default, fake.Port);
                if (wrong.Hosts.Count != 0 || !wrong.Summary.Contains("abgelehnt")) throw new Exception("falsches Kennwort: " + wrong.Summary);
                var r = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "admin", "geheim", "", default, fake.Port);
                if (r.Hosts.Count != 2) throw new Exception($"{r.Hosts.Count} Einträge: {r.Summary}");
                var nas = r.Hosts["192.168.178.20"];
                if (NetUtil.FormatMac(nas.Mac) != NetUtil.FormatMac(new byte[] { 0x00, 0x11, 0x32, 0xAA, 0xBB, 0xCC }) || nas.Name != "nas" || !nas.Active)
                    throw new Exception($"NAS falsch: {NetUtil.FormatMac(nas.Mac)} {nas.Name} {nas.Active}");
                if (r.Hosts["192.168.178.30"] is not { Active: true, Name: "raspi" }) throw new Exception("Inaktiver Eintrag hat aktiven überschrieben");
                return r.Summary;
            });

        await T("SNMP-ARP-Zeile", () =>
        {
            var res = new RouterHostResult();
            RouterHosts.AddSnmp(res, new Lextm.SharpSnmpLib.Variable(new Lextm.SharpSnmpLib.ObjectIdentifier("1.3.6.1.2.1.4.22.1.2.12.10.0.0.42"),
                new Lextm.SharpSnmpLib.OctetString(new byte[] { 0xB8, 0x27, 0xEB, 1, 2, 3 })), 4);
            if (!res.Hosts.TryGetValue("10.0.0.42", out var h) || h.Mac[0] != 0xB8) throw new Exception("nicht erkannt");
            return Task.FromResult("10.0.0.42 → " + NetUtil.FormatMac(h.Mac));
        });

        // Router-Web-APIs gegen nachgebaute Router (HTTP statt HTTPS, sonst identische Abläufe)
        await T("UniFi OS (lokales Konto)", async () =>
        {
            using var r = new FakeRouter();
            r.Route("GET /", _ => (200, "<title>UniFi OS</title>"));
            r.Route("POST /api/auth/login", c => c.Body.Contains("\"geheim\"") ? (200, "{}", new() { ["X-Csrf-Token"] = "t1", ["Set-Cookie"] = "TOKEN=abc; Path=/" }) : (401, "{}", null));
            r.Route("GET /proxy/network/api/self/sites", c => c.Header("Cookie").Contains("TOKEN=abc") ? (200, "{\"data\":[{\"name\":\"default\"}]}") : (401, ""));
            r.Route("GET /proxy/network/api/s/default/stat/sta", c => c.Header("X-Csrf-Token") == "t1"
                ? (200, "{\"data\":[{\"mac\":\"aa:bb:cc:00:00:01\",\"ip\":\"10.0.0.50\",\"hostname\":\"laptop\"},{\"mac\":\"aa:bb:cc:00:00:02\",\"ip\":\"10.0.0.51\",\"name\":\"Drucker\"}]}") : (401, ""));
            r.Route("GET /proxy/network/api/s/default/stat/device", _ => (200, "{\"data\":[{\"mac\":\"18:e8:29:5c:71:2d\",\"ip\":\"10.0.0.12\",\"name\":\"AP Büro\",\"model\":\"U6LR\",\"serial\":\"18E8295C712D\"}]}"));
            var none = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "", "", "", default, kind: RouterKind.UniFi, webBase: r.Base);
            if (!none.Summary.Contains("UniFi OS erkannt")) throw new Exception("ohne Anmeldung: " + none.Summary);
            var res = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "admin", "geheim", "", default, kind: RouterKind.UniFi, webBase: r.Base);
            if (res.Hosts.Count != 3 || res.Hosts["10.0.0.51"].Name != "Drucker" || res.Hosts["10.0.0.12"].Serial != "18E8295C712D")
                throw new Exception($"{res.Hosts.Count} Einträge: {res.Summary}");
            return res.Summary;
        });

        await T("UniFi (API-Schlüssel)", async () =>
        {
            using var r = new FakeRouter();
            r.Route("GET /", _ => (200, "UniFi OS"));
            r.Route("GET /proxy/network/integration/v1/sites", c => c.Header("X-API-KEY") == "KEY1" ? (200, "{\"data\":[{\"id\":\"s1\"}]}") : (401, ""));
            r.Route("GET /proxy/network/integration/v1/sites/s1/clients", _ => (200, "{\"data\":[{\"name\":\"tv\",\"ipAddress\":\"10.0.0.60\",\"macAddress\":\"aa:bb:cc:00:00:60\"}]}"));
            r.Route("GET /proxy/network/integration/v1/sites/s1/devices", _ => (200, "{\"data\":[]}"));
            var res = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "", "KEY1", "", default, kind: RouterKind.UniFi, webBase: r.Base);
            if (res.Hosts.Count != 1 || res.Hosts["10.0.0.60"].Name != "tv") throw new Exception(res.Summary);
            return res.Summary;
        });

        await T("UniFi: gespeicherte Anmeldung, Zertifikat, Seiten", async () =>
        {
            // Nachgebaute https-Konsole mit 450 Clients; mehr als 200 je Anfrage lehnt sie ab (wie in der Spezifikation)
            string Answer(string path, string head)
            {
                if (path == "/") return "200|UniFi OS";
                if (!head.Contains("X-API-KEY: KEY1", StringComparison.OrdinalIgnoreCase)) return "401|";
                var u = new Uri("https://x" + path);
                var q = u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')).ToDictionary(p => p[0], p => int.Parse(p[1]));
                int offset = q.GetValueOrDefault("offset"), limit = q.GetValueOrDefault("limit", 25);
                if (limit > 200) return "400|";
                string Page(IReadOnlyCollection<string> all) => $"200|{{\"offset\":{offset},\"limit\":{limit},\"totalCount\":{all.Count},\"data\":[{string.Join(",", all.Skip(offset).Take(limit))}]}}";
                return u.AbsolutePath.Split("/v1/")[^1] switch
                {
                    "sites" => Page(new[] { "{\"id\":\"s1\"}" }),
                    "sites/s1/clients" => Page(Enumerable.Range(0, 450).Select(i => $"{{\"name\":\"c{i}\",\"ipAddress\":\"10.1.{i / 250}.{i % 250 + 1}\",\"macAddress\":\"aa:bb:cc:00:{i / 256:x2}:{i % 256:x2}\"}}").ToList()),
                    "sites/s1/devices" => Page(new[] { "{\"name\":\"AP\",\"ipAddress\":\"10.1.9.9\",\"macAddress\":\"aa:bb:cc:01:00:00\",\"model\":\"U7 Pro\"}" }),
                    _ => "404|",
                };
            }
            var before = Services.Ssh.SshVault.DeviceStore;
            var mem = new MemorySecretStore();
            Services.Ssh.SshVault.DeviceStore = mem;   // nie die echte Anmeldung des Nutzers anfassen
            try
            {
                using var real = new FakeTlsConsole(Answer);
                using var other = new FakeTlsConsole(Answer);   // gleiche Adresse, anderes Gerät

                var (none, hint) = await UniFiLogin.TestAsync("127.0.0.1", "", "", default, real.Base);
                if (none != null || !real.Requests.IsEmpty) throw new Exception("ohne Schlüssel: " + hint);
                var (bad, rejected) = await UniFiLogin.TestAsync("127.0.0.1", "", "FALSCH", default, real.Base);
                if (bad != null || rejected != L.T("UniFi: API-Schlüssel abgelehnt")) throw new Exception("falscher Schlüssel: " + rejected);

                var (login, msg) = await UniFiLogin.TestAsync("127.0.0.1", "", " KEY1 ", default, real.Base);
                if (login == null || login.CertSha256.Length != 64) throw new Exception("Anmeldung: " + msg);
                login.Save();
                if (UniFiLogin.Load() != login) throw new Exception("gespeicherte Anmeldung nicht lesbar");

                var all = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "", "KEY1", "", default, kind: RouterKind.UniFi, webBase: real.Base, certPin: login.CertSha256);
                if (all.Hosts.Count != 451 || all.Hosts["10.1.1.200"].Name != "c449" || all.Hosts["10.1.9.9"].Model != "U7 Pro") throw new Exception($"{all.Hosts.Count} von 451: {all.Summary}");

                // Leeres Feld: gespeicherter Schlüssel gilt nur für dieselbe Adresse und dasselbe Zertifikat
                if ((await UniFiLogin.TestAsync("127.0.0.1", "", "", default, real.Base)).Login == null) throw new Exception("gespeicherter Schlüssel nicht verwendet");
                if ((await UniFiLogin.TestAsync("127.0.0.2", "", "", default, other.Base)).Login != null) throw new Exception("Schlüssel für andere Adresse verwendet");
                var (foreign, changed) = await UniFiLogin.TestAsync("127.0.0.1", "", "", default, other.Base);
                if (foreign != null || !changed.Contains(L.T("UniFi: Die Konsole hat ein anderes Zertifikat als bei der Anmeldung. Es wurde nichts gesendet. Nach einem Update oder Austausch der Konsole bitte den Schlüssel oder das Kennwort neu eintragen.")))
                    throw new Exception("fremdes Zertifikat: " + changed);
                if (!other.Requests.IsEmpty) throw new Exception("An das fremde Gerät wurde etwas gesendet");

                var scan = new NetScanSettings();
                if (!await login.ApplyAsync(scan, default) || scan.RouterCertSha256 != login.CertSha256 || scan.Router != "127.0.0.1" || scan.RouterKind != RouterKind.UniFi) throw new Exception("Scan-Einstellungen");
                UniFiLogin.Delete();
                if (UniFiLogin.Load() != null) throw new Exception("Abmelden löscht nicht");
                mem.Save("unifi", new byte[] { 1, 2, 3 });
                if (UniFiLogin.Load() != null) throw new Exception("beschädigte Anmeldung");
                return "451 Einträge in Seiten zu 200; fremdes Zertifikat: nichts gesendet";
            }
            finally { Services.Ssh.SshVault.DeviceStore = before; }
        });

        await T("OpenWrt (ubus)", async () =>
        {
            using var r = new FakeRouter();
            r.Route("POST /ubus", c =>
            {
                if (c.Body.Contains("\"login\""))
                    return (200, c.Body.Contains("\"geheim\"") ? "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":[0,{\"ubus_rpc_session\":\"S1\"}]}" : "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":[6]}");
                if (c.Body.Contains("getHostHints"))
                    return (200, "{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":[0,{\"aa:bb:cc:00:00:70\":{\"ipaddrs\":[\"192.168.1.70\"],\"name\":\"nas\"},\"aa:bb:cc:00:00:71\":{\"ipaddrs\":[\"192.168.1.71\"]}}]}");
                if (c.Body.Contains("getDHCPLeases"))
                    return (200, "{\"jsonrpc\":\"2.0\",\"id\":3,\"result\":[0,{\"dhcp_leases\":[{\"hostname\":\"handy\",\"ipaddr\":\"192.168.1.72\",\"macaddr\":\"aa:bb:cc:00:00:72\"}]}]}");
                return (200, "{\"jsonrpc\":\"2.0\",\"id\":9,\"result\":[6]}");
            });
            var bad = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "", "falsch", "", default, kind: RouterKind.OpenWrt, webBase: r.Base, allowHttp: true);
            if (!bad.Summary.Contains("abgelehnt")) throw new Exception("falsches Kennwort: " + bad.Summary);
            var res = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "", "geheim", "", default, kind: RouterKind.OpenWrt, webBase: r.Base, allowHttp: true);
            if (res.Hosts.Count != 3 || res.Hosts["192.168.1.70"].Name != "nas" || res.Hosts["192.168.1.72"].Name != "handy") throw new Exception(res.Summary);
            return res.Summary;
        });

        await T("MikroTik (REST)", async () =>
        {
            using var r = new FakeRouter();
            var auth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:geheim"));
            (int, string) Guard(Ctx c, string ok) => c.Header("Authorization") == auth ? (200, ok) : (401, "{\"error\":401,\"message\":\"Unauthorized\"}");
            r.Route("GET /rest/system/identity", c => Guard(c, "{\"name\":\"hEX\"}"));
            r.Route("GET /rest/ip/dhcp-server/lease", c => Guard(c, "[{\"address\":\"192.168.88.10\",\"mac-address\":\"AA:BB:CC:00:00:10\",\"host-name\":\"pc\",\"status\":\"bound\"}]"));
            r.Route("GET /rest/ip/arp", c => Guard(c, "[{\"address\":\"192.168.88.10\",\"mac-address\":\"AA:BB:CC:00:00:10\",\"complete\":\"true\"},{\"address\":\"192.168.88.11\",\"mac-address\":\"AA:BB:CC:00:00:11\",\"complete\":\"true\"}]"));
            var none = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "", "", "", default, kind: RouterKind.MikroTik, webBase: r.Base);
            if (!none.Summary.Contains("MikroTik erkannt")) throw new Exception("ohne Anmeldung: " + none.Summary);
            var res = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "admin", "geheim", "", default, kind: RouterKind.MikroTik, webBase: r.Base, allowHttp: true);
            if (res.Hosts.Count != 2 || res.Hosts["192.168.88.10"].Name != "pc") throw new Exception(res.Summary);
            return res.Summary;
        });

        await T("Automatisch: keine falschen Treffer", async () =>
        {
            using var r = new FakeRouter();
            r.Route("GET /", _ => (200, "<title>Irgendein Router</title>"));
            var res = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "", "", "", default, tr064Port: 1, webBase: r.Base);
            if (res.Notes.Count != 0 || res.Hosts.Count != 0) throw new Exception(res.Summary);
            return "nichts erkannt (richtig)";
        });

        await T("Router-Kennwort nie unverschlüsselt", async () =>
        {
            // Fremder Router, OpenWrt und MikroTik nur über http: Das Kennwort darf in keiner Anfrage stehen
            const string secret = "Geheim-4711";
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:" + secret));
            foreach (var product in new[] { "", "OpenWrt", "MikroTik", "OPNsense" })
            {
                using var r = new FakeRouter();
                r.Route("GET /", _ => (200, "<title>Irgendein Router</title>"));
                if (product == "OpenWrt") r.Route("POST /ubus", _ => (200, "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":[6]}"));
                if (product == "MikroTik") r.Route("GET /rest/system/identity", _ => (401, "{\"error\":401,\"message\":\"Unauthorized\"}"));
                if (product == "OPNsense") r.Route("GET /api/core/firmware/status", _ => (401, "{\"status\":401,\"message\":\"Authentication Failed\"}"));
                var res = await RouterHosts.QueryAsync(System.Net.IPAddress.Loopback, "admin", secret, "", default, tr064Port: 1, webBase: r.Base);
                if (r.Requests.Count == 0) throw new Exception("keine Anfrage angekommen");
                if (r.Requests.Any(q => q.Contains(secret) || q.Contains(basic))) throw new Exception($"Kennwort gesendet ({(product == "" ? "fremder Router" : product)})");
                if (product == "" ? res.Notes.Count != 0 : !(res.Summary.Contains(product) && res.Summary.Contains("nicht gesendet"))) throw new Exception(product + ": " + res.Summary);
            }
            return "fremder Router, OpenWrt, MikroTik, OPNsense";
        });

        await T("Überwachung: Zertifikate", async () =>
        {
            async Task<(bool Ok, double? Ms, string Value, bool Warn)> Check(int fromDays, int toDays)
            {
                using var key = System.Security.Cryptography.RSA.Create(2048);
                var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", key,
                    System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
                using var temp = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(fromDays), DateTimeOffset.Now.AddDays(toDays));
                using var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(
                    temp.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx, "x"), "x");
                var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                l.Start();
                _ = Task.Run(async () =>
                {
                    while (true)
                    {
                        System.Net.Sockets.TcpClient c;
                        try { c = await l.AcceptTcpClientAsync(); } catch { return; }
                        try
                        {
                            using (c)
                            {
                                using var ssl = new System.Net.Security.SslStream(c.GetStream());
                                await ssl.AuthenticateAsServerAsync(cert);
                                await ssl.ReadAsync(new byte[4096]);
                                await ssl.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                            }
                        }
                        catch { }   // der strenge erste Versuch bricht ab
                    }
                });
                try
                {
                    var t = new MonitorTarget { Name = "x", Type = "HTTP", Target = $"https://127.0.0.1:{((System.Net.IPEndPoint)l.LocalEndpoint).Port}/" };
                    return await MonitorService.RunCheck(t, default);
                }
                finally { l.Stop(); }
            }
            var old = await Check(-30, -2);
            if (!old.Ok || !old.Warn || !old.Value.Contains("abgelaufen")) throw new Exception("abgelaufen: " + old);
            var self = await Check(-1, 30);
            if (!self.Ok || self.Warn || !self.Value.Contains("Zertifikat")) throw new Exception("selbst signiert im LAN: " + self);
            return $"{old.Value} (Warnung) · selbst signiert im eigenen Netz ohne Warnung";
        });

        // Eigener Datenordner und keine echten Benachrichtigungen, solange an Verlauf und Meldungen getestet wird
        async Task<string> Isolated(Func<Task<string>> f)
        {
            var (dir, notifier, collect, retry) = (Platform.DataDir, Platform.Notifier, MonitorAlerts.Collect, MonitorAlerts.Retry);
            var temp = Path.Combine(Path.GetTempPath(), "netstuff-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            _ = MonitorService.Events;   // vorher laden, damit die Liste nicht aus dem Testordner kommt
            (Platform.DataDir, Platform.Notifier) = (temp, null);
            (MonitorAlerts.Collect, MonitorAlerts.Retry) = (TimeSpan.FromMilliseconds(150), [TimeSpan.FromMilliseconds(100)]);
            MonitorHistory.Reset();
            MonitorAlerts.Reset();
            try { return await f(); }
            finally
            {
                (Platform.DataDir, Platform.Notifier, MonitorAlerts.Collect, MonitorAlerts.Retry) = (dir, notifier, collect, retry);
                MonitorHistory.Reset();
                MonitorAlerts.Reset();
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        await T("Überwachung: Verlauf", () => Isolated(() =>
        {
            static void Is(object actual, object expected, string what) { if (!Equals(actual, expected)) throw new Exception($"{what}: {actual} statt {expected}"); }
            var start = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);
            var t = new MonitorTarget { Name = "=cmd()", Type = "Ping", Target = "10.0.0.1", Threshold = 3 };
            // 3 Stunden, eine Prüfung je Minute; Ausfall 11:00–11:09, dazu ein einzelner Fehler (kein Ausfall)
            for (int i = 0; i < 180; i++)
            {
                bool ok = i is < 60 or >= 70 && i != 100;
                MonitorService.Record(t, ok, ok ? 10 + i / 60 : null, ok ? "ok" : "Zeitüberschreitung", false, start.AddMinutes(i).ToLocalTime());
            }
            var now = start.AddMinutes(180);
            var r = MonitorHistory.For(t);
            Is(r.Hours.Count, 3, "Stunden");
            Is(r.Outages.Count, 1, "Ausfälle");
            Is(r.Outages[0].Start, start.AddMinutes(60), "Beginn = erster Fehler");
            Is(r.Outages[0].Duration, TimeSpan.FromMinutes(10), "Dauer");
            Is(Math.Round(r.Availability(TimeSpan.FromHours(24), now) ?? 0, 3), Math.Round(100.0 * 169 / 180, 3), "Verfügbarkeit");
            var series = r.Series(TimeSpan.FromHours(24), 24, now.AddMinutes(-1));
            Is(series[^1], 12.0, "Mittel der letzten Stunde");
            if (series[0] is not double.NaN) throw new Exception("nicht überwachte Zeit zählt als Ausfall");

            // Neustart: gespeichert, laufender Ausfall mit unbekanntem Ende
            for (int i = 0; i < 5; i++) MonitorService.Record(t, false, null, "weg", false, now.AddMinutes(i).ToLocalTime());
            MonitorHistory.Flush([new MonitorEvent { Name = "x", Message = "y", Level = Level.Bad }]);
            MonitorHistory.Reset();
            var again = MonitorHistory.For(new MonitorTarget { Name = "umbenannt", Type = "Ping", Target = "10.0.0.1" });
            Is(again.Outages.Count, 2, "Ausfälle nach Neustart");
            Is(again.Outages[1].Cut, true, "abgeschnitten");
            Is(again.Outages[1].Duration, TimeSpan.FromMinutes(4), "bekannte Dauer");
            Is(MonitorHistory.LoadEvents().Single().Level, Level.Bad, "Ereignisse");
            Is(MonitorHistory.For(new MonitorTarget { Type = "Ping", Target = "10.0.0.2" }).Hours.Count, 0, "anderes Ziel");
            if (MonitorHistory.ToCsv([t]).Split('\n').Any(l => l.StartsWith('='))) throw new Exception("Formel in der CSV-Datei");

            MonitorHistory.Add(t, true, 1, now.AddDays(MonitorHistory.KeepDays + 1));
            Is(again.Hours.Count, 1, "Aufräumen nach 90 Tagen");
            Is(MonitorHistory.Percent(99.999), MonitorHistory.Percent(99.99), "99,999 % ist nicht 100 %");
            return Task.FromResult("Ausfälle, Verfügbarkeit, Neustart, Aufräumen");
        }));

        await T("Überwachung: Webhook", () => Isolated(async () =>
        {
            var bodies = new List<string>();
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    System.Net.Sockets.TcpClient c;
                    try { c = await l.AcceptTcpClientAsync(); } catch { return; }
                    using (c)
                    {
                        var s = c.GetStream();
                        var data = new List<byte>();
                        var buf = new byte[8192];
                        int head = -1, len = 0;
                        while (head < 0 || data.Count < head + len)
                        {
                            int n = await s.ReadAsync(buf);
                            if (n == 0) break;
                            data.AddRange(buf.AsSpan(0, n));
                            if (head >= 0) continue;
                            var text = Encoding.ASCII.GetString(data.ToArray());
                            int end = text.IndexOf("\r\n\r\n");
                            if (end < 0) continue;
                            head = end + 4;
                            len = int.Parse(System.Text.RegularExpressions.Regex.Match(text, @"Content-Length: (\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value);
                        }
                        lock (bodies) bodies.Add(Encoding.UTF8.GetString(data.ToArray(), head, len));
                        // die ersten zwei Versuche scheitern wie bei einer Störung
                        var status = bodies.Count <= 2 ? "503 Service Unavailable" : "200 OK";
                        await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                    }
                }
            });
            try
            {
                MonitorAlerts.Save(new AlertSettings { WebhookOn = true, WebhookUrl = $"http://127.0.0.1:{((System.Net.IPEndPoint)l.LocalEndpoint).Port}/hook", Warnings = false });
                MonitorAlerts.Enqueue(new(DateTime.Now.AddHours(-25), AlertKind.Down, "zu alt", "", ""));
                MonitorAlerts.Enqueue(new(DateTime.Now, AlertKind.Down, "Büro", "10.0.0.1", "weg"));
                MonitorAlerts.Enqueue(new(DateTime.Now, AlertKind.Down, "Lager", "10.0.0.2", "weg"));
                MonitorAlerts.Enqueue(new(DateTime.Now, AlertKind.Warning, "abgewählt", "", ""));
                for (int i = 0; i < 100 && MonitorAlerts.Pending > 0; i++) await Task.Delay(50);
                if (MonitorAlerts.Pending > 0 || bodies.Count != 3) throw new Exception($"{bodies.Count} Versuche, {MonitorAlerts.Pending} offen");
                using var doc = System.Text.Json.JsonDocument.Parse(bodies[^1]);
                var names = string.Join(",", doc.RootElement.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("name").GetString()));
                if (names != "Büro,Lager") throw new Exception("gesendet: " + names);
            }
            finally { l.Stop(); }

            AlertMessage[] one = [new(DateTime.Now, AlertKind.Down, "<!channel> @everyone", "10.0.0.1", "weg")];
            async Task<string> For(string url) => await MonitorAlerts.WebhookContent(new Uri(url), one).ReadAsStringAsync();
            if (!(await For("https://discord.com/api/webhooks/1/x")).Contains("\"parse\":[]")) throw new Exception("Discord: Erwähnungen erlaubt");
            if ((await For("https://hooks.slack.com/services/x")).Contains("<!channel>")) throw new Exception("Slack: Erwähnung nicht entschärft");
            if (!(await For("https://firma.webhook.office.com/x")).Contains("AdaptiveCard")) throw new Exception("Teams-Format");
            if ((await For("https://ntfy.sh/x")).StartsWith('{')) throw new Exception("ntfy-Format");
            if (!(await For("https://evil-discord.com/x")).Contains("Net-Stuff")) throw new Exception("fremde Adresse als Discord erkannt");
            return "gebündelt, nach zwei Fehlversuchen zugestellt, 5 Formate";
        }));

        await T("Überwachung: E-Mail", () => Isolated(async () =>
        {
            var log = new StringBuilder();
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    System.Net.Sockets.TcpClient c;
                    try { c = await l.AcceptTcpClientAsync(); } catch { return; }
                    try
                    {
                        using (c)
                        {
                            using var r = new StreamReader(c.GetStream(), Encoding.UTF8);
                            using var w = new StreamWriter(c.GetStream(), new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
                            await w.WriteLineAsync("220 test ESMTP");
                            bool data = false;
                            while (await r.ReadLineAsync() is { } line)
                            {
                                lock (log) log.AppendLine(line);
                                if (data) { if (line == ".") { data = false; await w.WriteLineAsync("250 ok"); } continue; }
                                var cmd = line.Split(' ')[0].ToUpperInvariant();
                                if (cmd == "EHLO") { await w.WriteLineAsync("250-test"); await w.WriteLineAsync("250 AUTH PLAIN LOGIN"); }
                                else if (cmd == "DATA") { data = true; await w.WriteLineAsync("354 go"); }
                                else if (cmd == "QUIT") { await w.WriteLineAsync("221 bye"); break; }
                                else await w.WriteLineAsync("250 ok");
                            }
                        }
                    }
                    catch { }
                }
            });
            try
            {
                var s = new AlertSettings { MailOn = true, SmtpHost = "127.0.0.1", SmtpPort = ((System.Net.IPEndPoint)l.LocalEndpoint).Port, MailFrom = "a@example.com", MailTo = "b@example.com, c@example.com" };
                if (MonitorAlerts.Problem(s) is { } p) throw new Exception(p);
                var sent = await MonitorAlerts.TestAsync(s);
                if (sent.Count != 1 || !sent[0].Ok) throw new Exception(string.Join(" ", sent));
                var text = log.ToString();
                if (!text.Contains("RCPT TO:<b@example.com>") || !text.Contains("RCPT TO:<c@example.com>") || !text.Contains("Auto-Submitted: auto-generated")) throw new Exception("Nachricht unvollständig: " + text);

                // Ohne Verschlüsselung darf das Kennwort das Gerät nicht verlassen
                log.Clear();
                (s.SmtpUser, s.SmtpPassword) = ("a@example.com", "geheim-123");
                var plain = await MonitorAlerts.TestAsync(s);
                if (plain[0].Ok || log.ToString().Contains("AUTH")) throw new Exception("Anmeldung ohne Verschlüsselung");

                MonitorAlerts.Save(s);
                if (Directory.EnumerateFiles(Platform.DataDir, "*", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains("geheim-123"))) throw new Exception("Kennwort im Klartext gespeichert");
                MonitorAlerts.Reset();
                if (MonitorAlerts.Settings.SmtpPassword != (MonitorAlerts.CanKeepPassword ? "geheim-123" : "")) throw new Exception("Kennwort nach Neustart");
                if (MonitorAlerts.Problem(new AlertSettings { MailOn = true, SmtpHost = "x", MailFrom = "a@example.com", MailTo = "niemand" }) == null) throw new Exception("ungültiger Empfänger");
                return "zwei Empfänger, kein Kennwort im Klartext";
            }
            finally { l.Stop(); }
        }));

        await T("Befehlszeile", () =>
        {
            var tools = new[] { "dashboard", "ping", "trace", "portscan", "speed", "monitor", "ssh", "netscan", "wlan", "survey", "dns", "domaincheck", "whois", "mail", "ssl", "http", "cms", "syscheck", "settings" }
                .ToDictionary(k => k, k => k);
            var targets = new List<NamedTarget>
            {
                new("Fritzbox", "192.168.178.1", "ping"), new("Server Büro", "admin@10.0.0.5:2222", "ssh"),
                new("Webshop", "https://shop.example.com/de", "http"), new("Ping: 8.8.8.8", "8.8.8.8", "ping"),
            };
            var cases = new (string Input, string Tool, string Target, bool Run)[]
            {
                ("ping fritzbox", "ping", "192.168.178.1", true), ("Fritzbox anpingen", "ping", "192.168.178.1", true),
                ("Starte bitte einen Ping auf Fritzbox.", "ping", "192.168.178.1", true), ("ping 1.1.1.1, 9.9.9.9", "ping", "1.1.1.1, 9.9.9.9", true),
                ("ping nas", "ping", "nas", true), ("ping", "ping", "", false), ("ssh server büro", "ssh", "admin@10.0.0.5:2222", true),
                ("ping server buero", "ping", "10.0.0.5", true), ("zertifikat it-stuff.at", "ssl", "it-stuff.at", true),
                ("Zertifikat prüfen it-stuff.at", "ssl", "it-stuff.at", true), ("ssl webshop", "ssl", "shop.example.com", true),
                ("http webshop", "http", "https://shop.example.com/de", true), ("webshop", "http", "https://shop.example.com/de", true),
                ("Netzwerk scannen", "netscan", "", true), ("scan 10.1.0.0/24", "netscan", "10.1.0.0/24", true), ("öffne netzwerkscanner", "netscan", "", false),
                ("wlan ausleuchtung", "survey", "", false), ("wlan", "wlan", "", true), ("System prüfen", "syscheck", "", true), ("dns prüfen", "dns", "", false),
                ("dns öffnen it-stuff.at", "dns", "it-stuff.at", false), ("überwache fritzbox", "monitor", "192.168.178.1", false),
                ("it-stuff.at", "ping", "it-stuff.at", true), ("https://it-stuff.at/x", "http", "https://it-stuff.at/x", true), ("zert", "ssl", "", false),
                ("certificate example.com", "ssl", "example.com", true), ("connect server büro", "ssh", "admin@10.0.0.5:2222", true),
            };
            foreach (var (input, tool, target, run) in cases)
            {
                var c = CommandLine.Suggest(input, tools, targets).FirstOrDefault();
                if (c?.Tool != tool || c.Target != target || c.Run != run) throw new Exception($"„{input}“ → {c?.Tool ?? "nichts"} „{c?.Target}“ Start={c?.Run}");
            }
            if (CommandLine.Suggest("stopp", tools, targets).First().Action != CommandAction.Stop || CommandLine.Suggest("zum Bericht", tools, targets).First().Action != CommandAction.Report)
                throw new Exception("Stopp/Bericht");
            foreach (var none in new[] { "Heute ist das Wetter schön", "qwertz uiop" })
                if (CommandLine.Suggest(none, tools, targets) is { Count: > 0 } x) throw new Exception($"„{none}“ → {x[0].Title}");
            if (CommandLine.Suggest("lldp", tools, targets).Count != 0) throw new Exception("nicht verfügbares Werkzeug vorgeschlagen");
            if (CommandLine.Suggest("", tools, targets, [("ping", "a.at"), ("ping", "a.at"), ("speed", "")]) is not { Count: 2 }) throw new Exception("zuletzt verwendet");
            return Task.FromResult($"{cases.Length} Befehle richtig verstanden");
        });

        await T("Sprachsteuerung: Gehörtes → Befehl", () =>
        {
            var tools = new[] { "ping", "ssl", "wlan", "whois", "portscan", "dns" }.ToDictionary(k => k, k => k);
            var targets = new List<NamedTarget> { new("Fritzbox", "192.168.178.1", "ping"), new("SRV-DC01", "10.0.0.10", "ssh"), new("Server Büro", "admin@10.0.0.5:2222", "ssh"), new("R&D <Test>", "10.1.1.1", "ping") };
            var de = new SpeechVocabulary(true, ["ping", "zertifikat", "wlan", "whois", "dns", "port scan"], targets.Select(t => t.Name).Concat(["it-stuff.at", "https://www.shop.example.com/de"]));
            var en = new SpeechVocabulary(false, ["ping", "certificate", "wifi", "whois"], targets.Select(t => t.Name).Append("it-stuff.at"));
            var cases = new (SpeechVocabulary V, string Heard, string Expect)[]
            {
                (de, "ping Fritzbox", "ping Fritzbox"), (de, "ping S R V D C 0 1", "ping SRV-DC01"), (de, "ping SRV DC 01", "ping SRV-DC01"),
                (de, "ping zehn punkt null punkt null punkt eins", "ping 10.0.0.1"), (de, "ping eins neun zwei punkt eins sechs acht punkt eins sieben acht punkt eins", "ping 192.168.178.1"),
                (de, "ping auf hundertzweiundneunzig punkt hundertachtundsechzig punkt null punkt zwo", "ping auf 192.168.0.2"),
                (de, "ping hundertzweiunddreißig punkt hundertachtundsechzig punkt null punkt eins", "ping 192.168.0.1"),
                (de, "ping eins drei zwei punkt eins sechs acht punkt null punkt eins", "ping 132.168.0.1"),
                (de, "zertifikat it stuff punkt A T", "zertifikat it-stuff.at"), (de, "zertifikat it minus stuff punkt at", "zertifikat it-stuff.at"), (de, "ping it stuff", "ping it-stuff.at"),
                (de, "ping it stuff punkt com", "ping it stuff.com"), (de, "ping O. R. F. punkt A T", "ping orf.at"), (de, "ping Google. Com", "ping google.com"), (de, "weh lahn", "wlan"), (de, "hu is it stuff punkt at", "whois it-stuff.at"),
                (de, "zertifikat shop punkt example punkt com", "zertifikat https://www.shop.example.com/de"), (de, "ping Server eins", "ping Server eins"), (de, "Stopp.", "Stopp"), (de, "", ""),
                (de, "punkt", "."), (de, "ping punkt punkt", "ping.."),
                (en, "ping one ninety two dot one sixty eight dot zero dot one", "ping 192.168.0.1"), (en, "ping one hundred sixty eight dot ten dot oh dot twenty one", "ping 168.10.0.21"),
                (en, "certificate it dash stuff dot at", "certificate it-stuff.at"), (en, "wi fi", "wifi"),
            };
            foreach (var (v, heard, expect) in cases)
                if (v.ToCommand(heard) != expect) throw new Exception($"„{heard}“ → „{v.ToCommand(heard)}“ statt „{expect}“");
            // Grammatik: wohlgeformt, jede verwendete Regel vorhanden, Sonderzeichen in Namen unschädlich, auch ohne Namen gültig
            foreach (var v in new[] { de, en, new SpeechVocabulary(true, ["ping"], []) })
                foreach (var free in new[] { false, true })
                {
                    var x = System.Xml.Linq.XDocument.Parse(v.ToSrgs(free));
                    var ids = x.Descendants().Where(e => e.Name.LocalName == "rule").Select(e => (string)e.Attribute("id")).ToList();
                    var missing = x.Descendants().Where(e => e.Name.LocalName == "ruleref").Select(e => (string)e.Attribute("uri")).Where(u => u.StartsWith('#') && !ids.Contains(u[1..])).ToList();
                    if (missing.Count > 0 || ids.Distinct().Count() != ids.Count) throw new Exception("Regeln: " + string.Join(", ", missing.Concat(ids)));
                    if (x.Descendants().Any(e => e.Name.LocalName == "one-of" && !e.HasElements)) throw new Exception("leere Auswahl");
                }
            if (de.Hints.Count > 100) throw new Exception("zu viele Hinweise");
            var privacy = CommandLine.Suggest("vpn", new Dictionary<string, string> { ["privacy"] = "VPN & Datenschutz" }, []).FirstOrDefault();
            if (privacy?.Tool != "privacy") throw new Exception("VPN-Seite nicht in der Befehlszeile");
            return Task.FromResult($"{cases.Length} Sätze, Grammatik deutsch und englisch gültig");
        });

        await T("Laufwerke: hängendes wird übersprungen", () =>
        {
            using var release = new ManualResetEventSlim();
            int calls = 0;
            string Read(string n)
            {
                if (n == "test-defekt") { Interlocked.Increment(ref calls); release.Wait(); }
                if (n == "test-fehler") throw new IOException();
                return n;
            }
            var names = new[] { "test-a", "test-defekt", "test-fehler", "test-b" };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var first = Drives.Query(names, Read, 300);
            var firstMs = sw.ElapsedMilliseconds;
            var second = Drives.Query(names, Read, 5000);   // hängt noch: sofort überspringen, nicht erneut zugreifen
            var secondMs = sw.ElapsedMilliseconds - firstMs;
            release.Set();
            if (string.Join(",", first) != "test-a,test-b" || string.Join(",", second) != "test-a,test-b") throw new Exception(string.Join(",", first) + " / " + string.Join(",", second));
            if (firstMs > 3000 || secondMs > 3000 || calls != 1) throw new Exception($"{firstMs} ms, {secondMs} ms, {calls} Zugriffe");
            return Task.FromResult($"{firstMs} ms, danach {secondMs} ms");
        });
        await T("Scan-Vergleich", () =>
        {
            ScanHost H(string ip, string mac, string name = "", params int[] ports)
            {
                var h = new ScanHost { Address = System.Net.IPAddress.Parse(ip), Mac = mac, Hostname = name };
                h.OpenPorts.AddRange(ports);
                return h;
            }
            SeenNetwork Old(params SeenDevice[] d) => new() { Time = DateTime.Today.AddDays(-7), PortsChecked = true, Devices = d.ToList() };
            var old = Old(new() { Ip = "10.0.0.1", Mac = "AA:00:00:00:00:01", Hostname = "router", Ports = { 80 } }, new() { Ip = "10.0.0.2", Mac = "AA:00:00:00:00:02" },
                new() { Ip = "10.0.0.3", Mac = "AA:00:00:00:00:03" }, new() { Ip = "10.0.0.4", Hostname = "ohne-mac" }, new() { Ip = "10.0.0.6", Mac = "AA:00:00:00:00:06" });
            var now = new[]
            {
                H("10.0.0.1", "aa:00:00:00:00:01", "router", 80, 22),  // neuer Port
                H("10.0.0.9", "AA:00:00:00:00:02"),                   // neue IP
                H("10.0.0.2", "AA:00:00:00:00:99"),                   // neues Gerät auf alter IP
                H("10.0.0.4", "AA:00:00:00:00:04", "ohne-mac"),       // MAC jetzt bekannt: dasselbe Gerät
                H("10.0.0.6", "AA:00:00:00:00:06"),
            };
            var d = ScanComparison.Compare(old, now, true, true);
            if (d.Added != 1 || d.Changed != 2 || d.Missing.Count != 1 || d.Missing[0].Ip != "10.0.0.3") throw new Exception(d.Summary);
            if (!now[0].Change.Contains("22") || !now[1].Change.Contains("10.0.0.2") || now[2].Change == "" || now[3].Change + now[4].Change != "") throw new Exception(string.Join(" | ", now.Select(h => h.Change)));
            // verschwundenes Gerät kommt zurück: „wieder da“, nicht „neu“ – und wird davor kein zweites Mal als fehlend gemeldet
            var later = Old(d.Absent.Append(new SeenDevice { Ip = "10.0.0.1", Mac = "AA:00:00:00:00:01" }).ToArray());
            var still = ScanComparison.Compare(later, new[] { H("10.0.0.1", "AA:00:00:00:00:01") }, true, true);
            if (still.Added + still.Returned + still.Changed + still.Missing.Count != 0 || still.Absent.Count != 1) throw new Exception("abwesend: " + still.Summary);
            var back = ScanComparison.Compare(later, new[] { H("10.0.0.1", "AA:00:00:00:00:01"), H("10.0.0.3", "AA:00:00:00:00:03") }, true, true);
            if (back.Returned != 1 || back.Added + back.Changed + back.Missing.Count + back.Absent.Count != 0) throw new Exception("zurück: " + back.Summary);
            old = Old(old.Devices.Select(x => { x.LastSeen = null; return x; }).ToArray());
            if (ScanComparison.Compare(old, now, false, true).Changed != 1) throw new Exception("Ports verglichen, obwohl nicht geprüft");
            // gleicher Bereich, anderes Kundennetz, Gateway unbekannt: nicht vergleichen
            if (ScanComparison.Compare(old, new[] { H("10.0.0.1", "BB:00:00:00:00:01"), H("10.0.0.4", "") }, true, false).Previous != null) throw new Exception("fremdes Netz verglichen");
            if (ScanComparison.Compare(null, now, true, true).Previous != null || now.Any(h => h.Change != "")) throw new Exception("erster Scan");
            return Task.FromResult(d.Summary);
        });

        // Ubiquiti-Discovery: echte Antwort einer UNAS Pro (gekürzt)
        await T("Ubiquiti-Discovery", () =>
        {
            byte[] Tlv(int t, byte[] v) => new[] { (byte)t, (byte)(v.Length >> 8), (byte)v.Length }.Concat(v).ToArray();
            var body = Tlv(0x02, Convert.FromHexString("6c63f8100afd0a000006")).Concat(Tlv(0x01, Convert.FromHexString("6c63f8100afc")))
                .Concat(Tlv(0x0B, Encoding.ASCII.GetBytes("UNAS-Pro"))).Concat(Tlv(0x06, Encoding.ASCII.GetBytes("UNAS Pro")))
                .Concat(Tlv(0x0C, Encoding.ASCII.GetBytes("UNASPRO"))).Concat(Tlv(0x03, Encoding.ASCII.GetBytes("6.0.18"))).ToArray();
            var pkt = new byte[] { 1, 0, (byte)(body.Length >> 8), (byte)body.Length }.Concat(body).ToArray();
            var f = new DeviceFacts();
            DeviceProbe.ParseUbiquiti(pkt, System.Net.IPAddress.Parse("10.0.0.6"), f);
            if (NetUtil.FormatMac(f.Mac) != NetUtil.FormatMac(Convert.FromHexString("6c63f8100afd")) || f.Model != "UNAS Pro" || f.Firmware != "6.0.18")
                throw new Exception($"{NetUtil.FormatMac(f.Mac)} {f.Model} {f.Firmware}");
            return Task.FromResult($"{NetUtil.FormatMac(f.Mac)} · {f.Model} · {f.Firmware}");
        });

        // mDNS: nachgebauter Responder (Unicast) mit AirPlay- und iRobot-ähnlichen Einträgen
        await T("mDNS (Unicast an Gerät)", async () =>
        {
            using var fake = new FakeMdns();
            var f = new DeviceFacts();
            await DeviceProbe.MdnsAsync(System.Net.IPAddress.Loopback, f, default, fake.Port);
            if (f.Hostname != "Wohnzimmer.local" || NetUtil.FormatMac(f.Mac) != NetUtil.FormatMac(Convert.FromHexString("A4CF99112233"))
                || f.Model != "AppleTV14,1" || f.Serial != "593D25BE3F" || !f.Services.Contains("airplay"))
                throw new Exception($"{f.Hostname} {NetUtil.FormatMac(f.Mac)} {f.Model} {f.Serial} [{string.Join(",", f.Services)}]");
            return $"{f.Hostname} · {NetUtil.FormatMac(f.Mac)} ({f.MacSource}) · {f.Model} · SN {f.Serial}";
        });

        await T("UPnP-Beschreibung", () =>
        {
            var d = new SsdpDevice();
            SsdpDiscovery.ParseDescription(d, System.Xml.Linq.XDocument.Parse(
                "<root xmlns=\"urn:schemas-upnp-org:device-1-0\"><device><friendlyName>Küche</friendlyName><manufacturer>Sonos, Inc.</manufacturer>" +
                "<modelName>Sonos One</modelName><modelNumber>S18</modelNumber><serialNum>48-A6-B8-11-22-33:4</serialNum><MACAddress>48:A6:B8:11:22:33</MACAddress>" +
                "<UDN>uuid:RINCON_48A6B8112233</UDN></device></root>"));
            var f = new DeviceFacts();
            DeviceProbe.ApplySsdp(d, f);
            if (f.Serial != "48-A6-B8-11-22-33:4" || NetUtil.FormatMac(f.Mac) != NetUtil.FormatMac(Convert.FromHexString("48A6B8112233")) || f.Model != "Sonos One S18")
                throw new Exception($"{f.Serial} {NetUtil.FormatMac(f.Mac)} {f.Model}");
            return Task.FromResult($"{f.Name} · {f.Model} · SN {f.Serial}");
        });

        await T("Modelltext und MAC aus Seriennummer", () =>
        {
            var a = NetworkScanner.ModelText("Loxone Electronics GmbH", "Loxone Miniserver Loxone Miniserver");
            var b = NetworkScanner.ModelText("Synology Inc.", "DS412+");
            var c = NetworkScanner.ModelText("HP", "HP LaserJet M203dw");
            var d = NetworkScanner.ModelText("Hewlett Packard Enterprise", "iLO 5 in ProLiant ML350 Gen10");
            if (a != "Loxone Miniserver" || b != "Synology DS412+" || c != "HP LaserJet M203dw" || d != "Hewlett Packard Enterprise iLO 5 in ProLiant ML350 Gen10")
                throw new Exception($"{a} | {b} | {c} | {d}");
            string mac = "";
            if (OuiDatabase.Count > 0)
            {
                mac = NetUtil.FormatMac(NetworkScanner.MacFromId("0011321f7d4c", "Synology Inc."));
                if (mac != NetUtil.FormatMac(Convert.FromHexString("0011321f7d4c"))) throw new Exception("Synology-MAC: " + mac);
                if (NetworkScanner.MacFromId("0011321f7d4c", "Loxone") != null) throw new Exception("falscher Hersteller akzeptiert");
            }
            return Task.FromResult($"{a} · {b} · {c} · {mac}");
        });

        // Exif-Checker: Foto mit GPS, Namen, Seriennummer und Ausrichtung → erkennen, Metadaten entfernen, Ausrichtung behalten
        await T("Exif-Checker (JPEG mit GPS)", () =>
        {
            var jpeg = TestImages.JpegWithExif();
            var r = ExifChecker.Analyze(jpeg, "foto.jpg");
            string Item(string name) => r.Sections.SelectMany(s => s.Items).FirstOrDefault(i => i.Name == L.T(name))?.Value ?? "";
            if (!r.HasLocation || Math.Abs(r.Latitude!.Value - 48.208333) > 0.0001 || Math.Abs(r.Longitude!.Value - 16.370833) > 0.0001)
                throw new Exception($"Standort: {r.Latitude} {r.Longitude}");
            if (!Item("Namen").Contains("Max Muster") || !Item("Seriennummern").Contains("123456789") || Item("Kamera") != "Canon EOS R6")
                throw new Exception($"Namen={Item("Namen")} SN={Item("Seriennummern")} Kamera={Item("Kamera")}");
            if (r.Sections[0].Items[0].Level != Level.Bad) throw new Exception("Gesamturteil nicht rot");

            var clean = ExifChecker.StripMetadata(jpeg);
            var c = ExifChecker.Analyze(clean, "foto.jpg");
            if (c.HasLocation || c.Sections.SelectMany(s => s.Items).Any(i => i.Value.Contains("Max Muster") || i.Value.Contains("123456789")))
                throw new Exception("nach dem Entfernen noch Metadaten vorhanden");
            var orient = c.Sections.SelectMany(s => s.Items).FirstOrDefault(i => i.Name == L.T("Ausrichtung"))?.Value ?? "";
            if (orient != L.T("um 90° im Uhrzeigersinn gedreht")) throw new Exception("Ausrichtung verloren: " + orient);
            if (clean[^2] != 0xFF || clean[^1] != 0xD9 || clean.Length >= jpeg.Length) throw new Exception("JPEG-Struktur");
            return Task.FromResult($"{r.TagCount} Einträge → {c.TagCount}; Standort {r.Latitude:0.0000}, {r.Longitude:0.0000}; Ausrichtung „{orient}“ erhalten");
        });

        await T("Exif-Checker (PNG)", () =>
        {
            var png = TestImages.PngWithText();
            var r = ExifChecker.Analyze(png, "bild.png");
            if (!r.Sections.Last().Items.Any(i => i.Value.Contains("Erika Beispiel"))) throw new Exception("tEXt nicht erkannt");
            var clean = ExifChecker.StripMetadata(png);
            var c = ExifChecker.Analyze(clean, "bild.png");
            if (c.Sections.Last().Items.Any(i => i.Value.Contains("Erika Beispiel"))) throw new Exception("tEXt nicht entfernt");
            if (ExifChecker.StripMetadata(Encoding.ASCII.GetBytes("....ftypheic........")) != null) throw new Exception("HEIC sollte nicht unterstützt sein");
            return Task.FromResult($"{png.Length} → {clean.Length} Bytes");
        });

        return sb.ToString();
    }
}

/// <summary>Minimale FRITZ!Box für den Selbsttest: tr64desc.xml, Hosts-Dienst, HTTP-Digest (MD5, qop=auth).</summary>
internal sealed class FakeFritzBox : IDisposable
{
    private readonly System.Net.HttpListener _listener = new();
    private readonly bool _modern;
    private readonly string _user, _pass;
    private const string Realm = "F!Box SOAP-Auth", Nonce = "4F2A9C11D0E3B577";
    public int Port { get; }

    private static readonly (string Ip, string Mac, string Name, string Active)[] Entries =
    {
        ("192.168.178.20", "00:11:32:AA:BB:CC", "nas", "1"),
        ("192.168.178.30", "B8:27:EB:01:02:03", "raspi", "1"),
        ("192.168.178.30", "AA:AA:AA:AA:AA:AA", "altes-geraet", "0"),
        ("", "11:22:33:44:55:66", "ohne-ip", "0"),
    };

    public FakeFritzBox(bool modern, string user, string pass)
    {
        _modern = modern; _user = user; _pass = pass;
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start(); Port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _ = Task.Run(Loop);
    }

    private async Task Loop()
    {
        while (_listener.IsListening)
        {
            System.Net.HttpListenerContext c;
            try { c = await _listener.GetContextAsync(); } catch { return; }
            try { Handle(c); } catch { c.Response.StatusCode = 500; }
            try { c.Response.Close(); } catch { }
        }
    }

    private void Write(System.Net.HttpListenerContext c, string body, int status = 200)
    {
        c.Response.StatusCode = status;
        c.Response.ContentType = "text/xml";
        var b = Encoding.UTF8.GetBytes(body);
        c.Response.OutputStream.Write(b, 0, b.Length);
    }

    private static string Md5(string s) =>
        Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private bool Authorized(System.Net.HttpListenerContext c)
    {
        var h = c.Request.Headers["Authorization"] ?? "";
        if (!h.StartsWith("Digest ")) return false;
        var p = System.Text.RegularExpressions.Regex.Matches(h, @"(\w+)=(?:""([^""]*)""|([^,\s]+))")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
        if (p.GetValueOrDefault("username") != _user) return false;
        var ha1 = Md5($"{_user}:{Realm}:{_pass}");
        var ha2 = Md5($"{c.Request.HttpMethod}:{p.GetValueOrDefault("uri")}");
        var expect = Md5($"{ha1}:{Nonce}:{p.GetValueOrDefault("nc")}:{p.GetValueOrDefault("cnonce")}:{p.GetValueOrDefault("qop")}:{ha2}");
        return p.GetValueOrDefault("response") == expect;
    }

    private void Handle(System.Net.HttpListenerContext c)
    {
        var path = c.Request.Url!.AbsolutePath;
        if (path == "/tr64desc.xml")
        {
            Write(c, "<?xml version=\"1.0\"?><root xmlns=\"urn:dslforum-org:device-1-0\"><device><modelName>FRITZ!Box Test</modelName><serviceList>" +
                     "<service><serviceType>urn:dslforum-org:service:Hosts:1</serviceType><controlURL>/upnp/control/hosts</controlURL></service>" +
                     "</serviceList></device></root>");
            return;
        }
        if (path == "/devicehostlist.lua")
        {
            if (c.Request.QueryString["sid"] != "abc123") { Write(c, "", 403); return; }
            var items = string.Join("", Entries.Select((e, i) =>
                $"<Item><Index>{i + 1}</Index><IPAddress>{e.Ip}</IPAddress><MACAddress>{e.Mac}</MACAddress><Active>{e.Active}</Active><HostName>{e.Name}</HostName></Item>"));
            Write(c, $"<?xml version=\"1.0\"?><List>{items}</List>");
            return;
        }
        if (path != "/upnp/control/hosts") { Write(c, "", 404); return; }

        // Wie die FRITZ!Box: ohne gültige Digest-Anmeldung 401 mit Aufforderung
        if (!Authorized(c))
        {
            c.Response.AddHeader("WWW-Authenticate", $"Digest realm=\"{Realm}\", nonce=\"{Nonce}\", algorithm=MD5, qop=\"auth\"");
            Write(c, "", 401);
            return;
        }
        var action = (c.Request.Headers["SOAPAction"] ?? "").Trim('"').Split('#').Last();
        var body = new StreamReader(c.Request.InputStream).ReadToEnd();
        string Resp(string inner) => "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body>" +
                                     $"<u:{action}Response xmlns:u=\"urn:dslforum-org:service:Hosts:1\">{inner}</u:{action}Response></s:Body></s:Envelope>";
        switch (action)
        {
            case "X_AVM-DE_GetHostListPath" when _modern:
                Write(c, Resp("<NewX_AVM-DE_HostListPath>/devicehostlist.lua?sid=abc123</NewX_AVM-DE_HostListPath>"));
                break;
            case "GetHostNumberOfEntries":
                Write(c, Resp($"<NewHostNumberOfEntries>{Entries.Length}</NewHostNumberOfEntries>"));
                break;
            case "GetGenericHostEntry":
                var idx = int.Parse(System.Text.RegularExpressions.Regex.Match(body, @"<NewIndex>(\d+)</NewIndex>").Groups[1].Value);
                var e = Entries[idx];
                Write(c, Resp($"<NewIPAddress>{e.Ip}</NewIPAddress><NewAddressSource>DHCP</NewAddressSource><NewLeaseTimeRemaining>0</NewLeaseTimeRemaining>" +
                              $"<NewMACAddress>{e.Mac}</NewMACAddress><NewInterfaceType>Ethernet</NewInterfaceType><NewActive>{e.Active}</NewActive><NewHostName>{e.Name}</NewHostName>"));
                break;
            default: // unbekannte Aktion wie bei älteren FRITZ!OS-Versionen
                Write(c, "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><s:Fault><faultcode>s:Client</faultcode>" +
                         "<faultstring>UPnPError</faultstring><detail><UPnPError xmlns=\"urn:dslforum-org:control-1-0\"><errorCode>401</errorCode>" +
                         "<errorDescription>Invalid Action</errorDescription></UPnPError></detail></s:Fault></s:Body></s:Envelope>", 500);
                break;
        }
    }

    public void Dispose() { try { _listener.Stop(); _listener.Close(); } catch { } }
}

/// <summary>Anfrage an <see cref="FakeRouter"/>.</summary>
internal sealed class Ctx(System.Net.HttpListenerRequest req, string body)
{
    public string Body { get; } = body;
    public string Header(string n) => req.Headers[n] ?? "";
}

/// <summary>Geheimnisspeicher im Arbeitsspeicher für Tests.</summary>
internal sealed class MemorySecretStore : Services.Ssh.ISecretStore
{
    private readonly Dictionary<string, byte[]> _d = new();
    public byte[] Load(string name) => _d.GetValueOrDefault(name);
    public void Save(string name, byte[] data) => _d[name] = data;
    public void Delete(string name) => _d.Remove(name);
}

/// <summary>https-Server mit eigenem selbst signiertem Zertifikat; antwortet mit „Status|Inhalt“ und merkt sich jede Anfrage.</summary>
internal sealed class FakeTlsConsole : IDisposable
{
    private readonly System.Net.Sockets.TcpListener _l = new(System.Net.IPAddress.Loopback, 0);
    private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _cert;
    private readonly Func<string, string, string> _answer;
    public string Base { get; }
    public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

    public FakeTlsConsole(Func<string, string, string> answer)
    {
        _answer = answer;
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=UniFi Test", rsa,
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var made = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        _cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(
            made.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx), null);
        _l.Start();
        Base = $"https://127.0.0.1:{((System.Net.IPEndPoint)_l.LocalEndpoint).Port}";
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.Sockets.TcpClient c;
                try { c = await _l.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(() => ServeAsync(c));
            }
        });
    }

    private async Task ServeAsync(System.Net.Sockets.TcpClient c)
    {
        try
        {
            using var client = c;
            using var tls = new System.Net.Security.SslStream(c.GetStream());
            await tls.AuthenticateAsServerAsync(_cert);
            var head = new StringBuilder();
            var buf = new byte[4096];
            while (!head.ToString().Contains("\r\n\r\n"))
            {
                int n = await tls.ReadAsync(buf);
                if (n == 0) return;
                head.Append(Encoding.ASCII.GetString(buf, 0, n));
            }
            Requests.Enqueue(head.ToString());
            var parts = _answer(head.ToString().Split(' ')[1], head.ToString()).Split('|', 2);
            var body = Encoding.UTF8.GetBytes(parts[1]);
            await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {parts[0]} X\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            await tls.WriteAsync(body);
            await tls.ShutdownAsync();
        }
        catch { }   // abgebrochene Verbindung (Zertifikat abgelehnt) ist Teil des Tests
    }

    public void Dispose() { _l.Stop(); _cert.Dispose(); }
}

/// <summary>Kleiner HTTP-Server mit festen Antworten für die Router-API-Tests.</summary>
internal sealed class FakeRouter : IDisposable
{
    private readonly System.Net.HttpListener _l = new();
    private readonly Dictionary<string, Func<Ctx, (int Status, string Body, Dictionary<string, string> Headers)>> _routes = new();
    public string Base { get; }
    /// <summary>Alle Anfragen (Pfad, Kopfzeilen, Inhalt) – für die Prüfung, was gesendet wurde.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

    public FakeRouter()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start(); var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        Base = $"http://127.0.0.1:{port}";
        _l.Prefixes.Add(Base + "/");
        _l.Start();
        _ = Task.Run(async () =>
        {
            while (_l.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await _l.GetContextAsync(); } catch { return; }
                try
                {
                    var body = new StreamReader(c.Request.InputStream).ReadToEnd();
                    Requests.Enqueue($"{c.Request.RawUrl}\n{c.Request.Headers}\n{body}");
                    var key = c.Request.HttpMethod + " " + c.Request.Url!.AbsolutePath;
                    var (status, text, headers) = _routes.TryGetValue(key, out var f) ? f(new Ctx(c.Request, body)) : (404, "not found", null);
                    c.Response.StatusCode = status;
                    foreach (var (k, v) in headers ?? new()) c.Response.AddHeader(k, v);
                    var b = Encoding.UTF8.GetBytes(text);
                    c.Response.OutputStream.Write(b, 0, b.Length);
                }
                catch { c.Response.StatusCode = 500; }
                try { c.Response.Close(); } catch { }
            }
        });
    }

    public void Route(string key, Func<Ctx, (int, string, Dictionary<string, string>)> f) => _routes[key] = f;
    public void Route(string key, Func<Ctx, (int, string)> f) => _routes[key] = c => { var (s, b) = f(c); return (s, b, null); };
    public void Dispose() { try { _l.Stop(); _l.Close(); } catch { } }
}

/// <summary>mDNS-Responder für den Test: beantwortet Unicast-Anfragen wie ein Apple TV (Port 5353 → beliebiger Port).</summary>
internal sealed class FakeMdns : IDisposable
{
    private readonly System.Net.Sockets.UdpClient _u = new(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
    public int Port => ((System.Net.IPEndPoint)_u.Client.LocalEndPoint!).Port;

    public FakeMdns() => _ = Task.Run(Loop);

    private async Task Loop()
    {
        while (true)
        {
            System.Net.Sockets.UdpReceiveResult r;
            try { r = await _u.ReceiveAsync(); } catch { return; }
            var q = r.Buffer;
            int p = 12;
            var labels = new List<string>();
            while (q[p] != 0) { labels.Add(Encoding.UTF8.GetString(q, p + 1, q[p])); p += q[p] + 1; }
            var name = string.Join(".", labels);
            int type = q[p + 1] << 8 | q[p + 2];
            var answers = new List<byte[]>();
            byte[] N(string n) => n.Split('.').SelectMany(l => new[] { (byte)Encoding.UTF8.GetByteCount(l) }.Concat(Encoding.UTF8.GetBytes(l))).Concat(new byte[] { 0 }).ToArray();
            byte[] RR(string owner, int t, byte[] data) => N(owner).Concat(new byte[] { (byte)(t >> 8), (byte)t, 0x80, 1, 0, 0, 0, 120, (byte)(data.Length >> 8), (byte)data.Length }).Concat(data).ToArray();
            byte[] Txt(params string[] kv) => kv.SelectMany(s => new[] { (byte)Encoding.UTF8.GetByteCount(s) }.Concat(Encoding.UTF8.GetBytes(s))).ToArray();
            const string air = "Wohnzimmer._airplay._tcp.local", raop = "A4CF99112233@Wohnzimmer._raop._tcp.local";
            if (name == "1.0.0.127.in-addr.arpa") answers.Add(RR(name, 12, N("Wohnzimmer.local")));
            else if (name == "_services._dns-sd._udp.local")
            {
                answers.Add(RR(name, 12, N("_airplay._tcp.local")));
                answers.Add(RR(name, 12, N("_raop._tcp.local")));
                answers.Add(RR(name, 12, N("_amzn-alexa._tcp.local")));
            }
            else if (name == "_airplay._tcp.local")
            {
                answers.Add(RR(name, 12, N(air)));
                answers.Add(RR(air, 16, Txt("deviceid=A4:CF:99:11:22:33", "model=AppleTV14,1", "srcvers=770.8.1")));
            }
            else if (name == "_raop._tcp.local") answers.Add(RR(name, 12, N(raop)));
            else if (name == raop && type == 16) answers.Add(RR(raop, 16, Txt("am=AppleTV14,1")));
            else if (name == "_amzn-alexa._tcp.local")
            {
                answers.Add(RR(name, 12, N("Roboter._amzn-alexa._tcp.local")));
                answers.Add(RR("Roboter._amzn-alexa._tcp.local", 16, Txt("version=1", "dsn=593D25BE3F")));
            }
            if (answers.Count == 0) continue;
            var head = new byte[] { q[0], q[1], 0x84, 0, 0, 0, 0, (byte)answers.Count, 0, 0, 0, 0 };
            var resp = head.Concat(answers.SelectMany(a => a)).ToArray();
            await _u.SendAsync(resp, resp.Length, r.RemoteEndPoint);
        }
    }

    public void Dispose() => _u.Dispose();
}

/// <summary>Testbilder für den Exif-Checker (synthetisch, damit der Test überall gleich läuft).</summary>
public static class TestImages
{
    // 8×8-JPEG ohne Metadaten (mit sips erzeugt)
    private const string CleanJpeg = "/9j/4AAQSkZJRgABAQAASABIAAD/wAARCAAIAAgDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9sAQwAJCQkJCQkQCQkQFhAQEBYeFhYWFh4mHh4eHh4mLiYmJiYmJi4uLi4uLi4uNzc3Nzc3QEBAQEBISEhISEhISEhI/9sAQwELDAwSERIfEREfSzMqM0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tL/90ABAAB/9oADAMBAAIRAxEAPwDN03w30+Wtz/hG/wDZrb03tW5XPWxlXmepWW4+t7COp//Z";

    private record E(ushort Tag, ushort Type, int Count, byte[] Data);
    private static E Ascii(ushort tag, string v) { var b = Encoding.ASCII.GetBytes(v + "\0"); return new(tag, 2, b.Length, b); }
    private static E Short(ushort tag, int v) => new(tag, 3, 1, new[] { (byte)(v >> 8), (byte)v });
    private static E Long(ushort tag, uint v) => new(tag, 4, 1, BitConverter.GetBytes(v).Reverse().ToArray());
    private static E Rationals(ushort tag, params (uint N, uint D)[] v) =>
        new(tag, 5, v.Length, v.SelectMany(x => BitConverter.GetBytes(x.N).Reverse().Concat(BitConverter.GetBytes(x.D).Reverse())).ToArray());

    /// <summary>TIFF (Big Endian) mit IFD0, Exif-IFD und GPS-IFD; Zeiger werden hier eingesetzt.</summary>
    private static byte[] Tiff(List<E> ifd0, List<E> exif, List<E> gps)
    {
        int Size(List<E> l) => 2 + l.Count * 12 + 4 + l.Where(e => e.Data.Length > 4).Sum(e => e.Data.Length + (e.Data.Length & 1));
        ifd0.Add(Long(0x8769, 0)); ifd0.Add(Long(0x8825, 0));
        int o0 = 8, oExif = o0 + Size(ifd0), oGps = oExif + Size(exif);
        ifd0[^2] = Long(0x8769, (uint)oExif); ifd0[^1] = Long(0x8825, (uint)oGps);
        var outp = new List<byte> { (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8 };
        void Write(List<E> l, int start)
        {
            var sorted = l.OrderBy(e => e.Tag).ToList();
            int data = start + 2 + sorted.Count * 12 + 4;
            var extra = new List<byte>();
            outp.Add((byte)(sorted.Count >> 8)); outp.Add((byte)sorted.Count);
            foreach (var e in sorted)
            {
                outp.AddRange(new[] { (byte)(e.Tag >> 8), (byte)e.Tag, (byte)(e.Type >> 8), (byte)e.Type });
                outp.AddRange(BitConverter.GetBytes((uint)e.Count).Reverse());
                if (e.Data.Length <= 4) outp.AddRange(e.Data.Concat(new byte[4 - e.Data.Length]));
                else
                {
                    outp.AddRange(BitConverter.GetBytes((uint)(data + extra.Count)).Reverse());
                    extra.AddRange(e.Data);
                    if ((e.Data.Length & 1) == 1) extra.Add(0);
                }
            }
            outp.AddRange(new byte[4]);
            outp.AddRange(extra);
        }
        Write(ifd0, o0); Write(exif, oExif); Write(gps, oGps);
        return outp.ToArray();
    }

    public static byte[] JpegWithExif()
    {
        var tiff = Tiff(
            new() { Ascii(0x010F, "Canon"), Ascii(0x0110, "Canon EOS R6"), Short(0x0112, 6), Ascii(0x013B, "Max Muster"), Ascii(0x0131, "Lightroom 12.0") },
            new() { Ascii(0x9003, "2026:11:20 14:30:00"), Ascii(0xA431, "123456789") },
            new() { Ascii(0x0001, "N"), Rationals(0x0002, (48, 1), (12, 1), (30, 1)), Ascii(0x0003, "E"), Rationals(0x0004, (16, 1), (22, 1), (15, 1)) });
        var payload = Encoding.ASCII.GetBytes("Exif\0\0").Concat(tiff).ToArray();
        int len = payload.Length + 2;
        var app1 = new byte[] { 0xFF, 0xE1, (byte)(len >> 8), (byte)len }.Concat(payload);
        var clean = Convert.FromBase64String(CleanJpeg);
        return clean.Take(2).Concat(app1).Concat(clean.Skip(2)).ToArray();
    }

    private static uint Crc32(byte[] b)
    {
        uint c = 0xFFFFFFFF;
        foreach (var x in b)
        {
            c ^= x;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return ~c;
    }

    public static byte[] PngWithText()
    {
        byte[] Chunk(string type, byte[] data)
        {
            var t = Encoding.ASCII.GetBytes(type);
            var crc = BitConverter.GetBytes(Crc32(t.Concat(data).ToArray())).Reverse().ToArray();
            return BitConverter.GetBytes((uint)data.Length).Reverse().Concat(t).Concat(data).Concat(crc).ToArray();
        }
        var ihdr = new byte[] { 0, 0, 0, 1, 0, 0, 0, 1, 8, 0, 0, 0, 0 };
        var idat = new byte[] { 0x78, 0x9C, 0x63, 0x60, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01 };
        return new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }
            .Concat(Chunk("IHDR", ihdr)).Concat(Chunk("tEXt", Encoding.Latin1.GetBytes("Author\0Erika Beispiel")))
            .Concat(Chunk("IDAT", idat)).Concat(Chunk("IEND", Array.Empty<byte>())).ToArray();
    }
}

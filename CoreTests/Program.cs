using System.Runtime.InteropServices;
using NetStuff.Diagnostics;
using NetStuff.Infrastructure;

// Aufruf: dotnet run --project CoreTests [-- --live] [--lang en]
// Schneller in mehreren Prozessen gleichzeitig: --part 1/4, --part 2/4 … (zusammen laufen alle Tests)
var lang = Array.IndexOf(args, "--lang") is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : "de";
L.Init(lang);
Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine($"Net-Stuff Core-Selbsttest · {RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture} · .NET {Environment.Version}");
Console.WriteLine();

// Echter Scan ohne ARP-Tabelle (wie auf iOS): dotnet run --project CoreTests -- --scan 192.168.1.0/24 [--community public]
if (Array.IndexOf(args, "--scan") is var si and >= 0 && si + 1 < args.Length)
{
    string Arg(string n) => Array.IndexOf(args, n) is var k and >= 0 && k + 1 < args.Length ? args[k + 1] : "";
    var s = new NetStuff.Services.NetScanSettings { SnmpCommunity = Arg("--community") };
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var hosts = await NetStuff.Services.NetworkScanner.ScanAsync(NetStuff.Services.NetUtil.ParseRange(args[si + 1], 4096), s, null, null, null, default);
    foreach (var h in hosts)
        Console.WriteLine($"{h.Ip,-15} {h.Mac,-17} {(h.Mac == "" ? "" : h.MacSource == "" ? "ARP" : h.MacSource),-18} {h.Hostname,-34} {h.Model,-26} {h.Serial,-20} {h.Info}");
    Console.WriteLine($"{hosts.Count} Geräte, {hosts.Count(h => h.Mac != "")} mit MAC, {sw.Elapsed.TotalSeconds:0.0} s · Router: {s.RouterSummary}");
    return 0;
}

// Testfoto mit GPS, Namen und Seriennummer schreiben (für Simulator/Mac): --make-test-jpeg datei.jpg
if (Array.IndexOf(args, "--make-test-jpeg") is var mi and >= 0 && mi + 1 < args.Length)
{
    File.WriteAllBytes(args[mi + 1], TestImages.JpegWithExif());
    return 0;
}

// Löschvorschläge und Versionen eines Ordners auflisten (liest nur): dotnet run --project CoreTests -- --cleanup ~/Downloads
if (Array.IndexOf(args, "--cleanup") is var ci and >= 0 && ci + 1 < args.Length)
{
    var root = await new NetStuff.Services.DiskAnalyzer().ScanAsync(args[ci + 1], default);
    var sugg = NetStuff.Services.DiskCleanup.Suggestions(NetStuff.Services.DiskAnalyzer.Analyze(root));
    Console.Write(NetStuff.Services.DiskCleanup.Summary(sugg).ToText());
    foreach (var s in sugg.GroupBy(x => x.Safety).SelectMany(g => g.OrderByDescending(x => x.Size).Take(15))) Console.WriteLine($"  {s.SafetyText,-14} {s.SizeText,10}  {s.Category,-28} {s.FullPath}\n                 {s.ReasonText}");
    var groups = await NetStuff.Services.DiskCleanup.FindVersionsAsync(root, null, default);
    Console.Write(NetStuff.Services.DiskCleanup.VersionSummary(groups).ToText());
    foreach (var g in groups.Take(40))
    {
        Console.WriteLine($"  [{g.Name}]  {g.Folder}");
        foreach (var f in g.Files) Console.WriteLine($"     {(f.Keep ? "BEHALTEN" : f.Safety.ToString()),-9} {f.Name,-50} {f.MarkerText,-18} {f.SizeText,10}  {f.ComparisonText}  → {f.SuggestionText}");
    }
    return 0;
}

// System-Check (liest nur): dotnet run --project CoreTests -- --syscheck
// Blacklist-Check: dotnet run --project CoreTests -- --blacklist it-stuff.at
if (args.Contains("--syscheck") || Array.IndexOf(args, "--blacklist") is >= 0)
{
    var sink = new CheckCollector();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var summary = args.Contains("--syscheck")
        ? await NetStuff.Services.SystemChecker.CheckAsync(sink, default)
        : await NetStuff.Services.BlacklistChecker.CheckAsync(args[Array.IndexOf(args, "--blacklist") + 1], sink, default);
    foreach (var sec in sink.Sections.Append(summary)) Console.Write(sec.ToText());
    Console.WriteLine($"{sw.Elapsed.TotalSeconds:0.0} s");
    return 0;
}

// Exif einer Datei anzeigen: dotnet run --project CoreTests -- --exif foto.heic
if (Array.IndexOf(args, "--exif") is var ei and >= 0 && ei + 1 < args.Length)
{
    var r = NetStuff.Services.ExifChecker.Analyze(File.ReadAllBytes(args[ei + 1]), Path.GetFileName(args[ei + 1]));
    foreach (var sec in r.Sections) Console.Write(sec.ToText());
    return 0;
}

var (part, parts) = CoreSelfTest.PartFrom(args);
var result = await CoreSelfTest.RunAsync(args.Contains("--live"), Console.WriteLine, part, parts);
var lines = result.Split('\n', StringSplitOptions.RemoveEmptyEntries);
int pass = lines.Count(l => l.StartsWith("PASS")), fail = lines.Count(l => l.StartsWith("FAIL"));
Console.WriteLine();
Console.WriteLine($"{pass} bestanden, {fail} fehlgeschlagen");
return fail == 0 ? 0 : 1;

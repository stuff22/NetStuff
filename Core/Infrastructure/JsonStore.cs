using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NetStuff.Infrastructure;

/// <summary>
/// Einfacher JSON-Speicher für Listen – im gemeinsamen Ordner (Cloud), siehe <see cref="CloudStorage"/>.
/// Überschreibt nie eine Datei, die er nicht lesen konnte:
/// beschädigt → Kopie nach DataDir/backup, weiter mit der letzten Sicherung;
/// gerade nicht lesbar (iCloud lädt noch, OneDrive offline, gesperrt) → Änderungen warten in DataDir/backup und werden später zusammengeführt.
/// </summary>
public static class JsonStore
{
    private enum State { Missing, Ok, Damaged, Unreadable }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static readonly object Gate = new();
    /// <summary>Dateien, deren Inhalt beim letzten Laden nicht (vollständig) bekannt war – vor dem Speichern erst nachsehen.</summary>
    private static readonly HashSet<string> Unsure = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, State> Problems = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Letzte lesbare Fassung jeder Datei, beschädigte Dateien und wartende Änderungen (nur auf diesem Gerät).</summary>
    public static string BackupDir => Path.Combine(Platform.DataDir, "backup");

    /// <summary>Hinweis für die Oberfläche, wenn eine Datei beschädigt oder nicht lesbar war; sonst leer.</summary>
    public static string Notice
    {
        get
        {
            lock (Problems)
                return string.Join("\n", Problems.Select(p => p.Value == State.Damaged
                    ? L.F("⚠ {0} war beschädigt. Geladen wurde die letzte Sicherung, falls vorhanden; die beschädigte Datei liegt in {1}.", p.Key, BackupDir)
                    : L.F("⚠ {0} ist gerade nicht lesbar – angezeigt wird die letzte Sicherung, Änderungen werden später übernommen.", p.Key)));
        }
    }

    public static List<T> LoadList<T>(string file)
    {
        TryLoadList<T>(file, out var items);
        return items;
    }

    /// <summary>false = Datei gerade nicht lesbar; <paramref name="items"/> ist dann die letzte Sicherung.</summary>
    public static bool TryLoadList<T>(string file, out List<T> items)
    {
        lock (Gate)
        {
            var path = Path.Combine(CloudStorage.Dir, file);
            switch (Read(path, out items))
            {
                case State.Ok:
                    Unsure.Remove(path);
                    SetProblem(file, null);
                    items = AddPending(path, items);
                    WriteBackup(file, JsonSerializer.Serialize(items, Indented));
                    return true;
                case State.Missing:
                    Unsure.Remove(path);
                    SetProblem(file, null);
                    items = AddPending(path, items);
                    return true;
                case State.Damaged:
                    Unsure.Add(path);
                    SetAside(path);
                    items = ReadBackup<List<T>>(file) ?? new();
                    return true;
                default:
                    Unsure.Add(path);
                    SetProblem(file, State.Unreadable);
                    items = ReadBackup<List<T>>(file) ?? new();
                    return false;
            }
        }
    }

    public static void SaveList<T>(string file, IEnumerable<T> items)
    {
        var list = items.ToList();
        lock (Gate)
        {
            try
            {
                var path = Path.Combine(CloudStorage.Dir, file);
                bool merged = false;
                if (Unsure.Contains(path))
                {
                    var state = Read<T>(path, out var existing);
                    if (state == State.Unreadable || (state == State.Damaged && !SetAside(path)))
                    {
                        Defer(path, JsonSerializer.Serialize(list, Indented));
                        return;
                    }
                    if (state == State.Ok)
                    {
                        // Inzwischen lesbar, aber der Aufrufer kennt den Inhalt nicht: zusammenführen. Bleibt „Unsure“, bis neu geladen wird –
                        // sonst würde das nächste Speichern die gerade geretteten Einträge wieder entfernen.
                        list = Merge(list, existing);
                        merged = true;
                    }
                }
                var json = JsonSerializer.Serialize(list, Indented);
                CloudStorage.WriteAllText(path, json);
                if (merged) CloudStorage.Forget(path);   // beim nächsten Refresh neu laden
                else Unsure.Remove(path);
                try { File.Delete(PendingPath(path)); } catch { }
                WriteBackup(file, json);
            }
            catch { }
        }
    }

    private static State Read<T>(string path, out List<T> items)
    {
        items = new();
        string text;
        try { text = CloudStorage.ReadAllText(path); }
        catch { return State.Unreadable; }
        if (text == null) return State.Missing;
        try
        {
            items = JsonSerializer.Deserialize<List<T>>(text) ?? new();
            items.RemoveAll(x => x == null);
            return State.Ok;
        }
        catch { return State.Damaged; }
    }

    /// <summary>Beide Listen ohne Doppelte (eigene zuerst); der Verlauf bleibt nach Zeit sortiert und auf 300 Einträge begrenzt.</summary>
    private static List<T> Merge<T>(IEnumerable<T> mine, IEnumerable<T> other)
    {
        var seen = new HashSet<string>();
        var result = mine.Concat(other).Where(x => x != null && seen.Add(JsonSerializer.Serialize(x))).ToList();
        return result is List<HistoryEntry> h ? (List<T>)(object)h.OrderByDescending(x => x.Time).Take(300).ToList() : result;
    }

    /* ------------------------------------------------------------------ wartende Änderungen */

    /// <summary>Je Speicherort eigene Datei: Änderungen für den Cloud-Ordner dürfen nicht im lokalen Ordner landen.</summary>
    private static string PendingPath(string path) =>
        Path.Combine(BackupDir, "pending-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..8] + "-" + Path.GetFileName(path));

    /// <summary>Liste vormerken, die beim nächsten erfolgreichen Laden von <paramref name="path"/> dazukommt.</summary>
    internal static void Defer(string path, string json) => WriteAtomic(PendingPath(path), json);

    private static List<T> AddPending<T>(string path, List<T> items)
    {
        var pending = PendingPath(path);
        if (!File.Exists(pending)) return items;
        try
        {
            var waiting = JsonSerializer.Deserialize<List<T>>(File.ReadAllText(pending)) ?? new();
            var merged = Merge(waiting, items);
            CloudStorage.WriteAllText(path, JsonSerializer.Serialize(merged, Indented));
            File.Delete(pending);
            return merged;
        }
        catch { return items; }
    }

    /* ------------------------------------------------------------------ Sicherungen */

    /// <summary>Beschädigte Datei nach DataDir/backup kopieren (je Stand nur einmal); false = Kopie nicht möglich.</summary>
    internal static bool SetAside(string path)
    {
        var file = Path.GetFileName(path);
        try
        {
            Directory.CreateDirectory(BackupDir);
            var copy = Path.Combine(BackupDir, $"{Path.GetFileNameWithoutExtension(file)}-beschaedigt-{File.GetLastWriteTime(path):yyyyMMdd-HHmmss}{Path.GetExtension(file)}");
            if (!File.Exists(copy)) File.Copy(path, copy);
            SetProblem(file, State.Damaged);
            return true;
        }
        catch { return false; }
    }

    internal static void WriteBackup(string file, string json)
    {
        try
        {
            var path = Path.Combine(BackupDir, file);
            if (!File.Exists(path) || File.ReadAllText(path) != json) WriteAtomic(path, json);
        }
        catch { }
    }

    internal static T ReadBackup<T>(string file) where T : class
    {
        try
        {
            var path = Path.Combine(BackupDir, file);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch { return null; }
    }

    private static void SetProblem(string file, State? state)
    {
        lock (Problems)
        {
            if (state is { } s) Problems[file] = s; else Problems.Remove(file);
        }
    }

    /// <summary>
    /// Schreibt erst in eine Hilfsdatei (bis auf den Datenträger) und ersetzt dann die Datei – nach einem Absturz oder
    /// Stromausfall ist immer entweder der alte oder der neue Stand vollständig da.
    /// </summary>
    internal static void WriteAtomic(string path, string text)
    {
        var dir = Path.GetDirectoryName(path);
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, "." + Path.GetFileName(path) + ".tmp");
        using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            s.Write(new UTF8Encoding(false).GetBytes(text));
            s.Flush(true);
        }
        for (int i = 0; ; i++)
        {
            try { File.Move(tmp, path, true); return; }
            catch (IOException) when (i < 3) { Thread.Sleep(150); }
        }
    }
}

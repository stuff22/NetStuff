namespace NetStuff.Infrastructure;

/// <summary>
/// Laufwerke abfragen, ohne an einem defekten oder schlafenden hängen zu bleiben: Bei einer ausfallenden Festplatte kehrt schon
/// <see cref="Directory.Exists"/> minutenlang nicht zurück. Jedes Laufwerk wird gleichzeitig und mit Zeitlimit gefragt;
/// eines, das noch nicht geantwortet hat, wird bis dahin übersprungen und nicht erneut belastet.
/// </summary>
public static class Drives
{
    private static readonly Dictionary<string, Task> Pending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Antworten aller Laufwerke, die rechtzeitig reagieren (null = Laufwerk uninteressant), in der Reihenfolge des Systems.</summary>
    public static List<T> Query<T>(Func<DriveInfo, T> read, int timeoutMs = 2000) where T : class
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); } catch { return new(); }
        return Query(drives.Select(d => d.Name), name => read(new DriveInfo(name)), timeoutMs);
    }

    internal static List<T> Query<T>(IEnumerable<string> names, Func<string, T> read, int timeoutMs) where T : class
    {
        var tasks = new List<Task<T>>();
        lock (Pending)
        {
            foreach (var name in names)
            {
                var key = typeof(T).Name + "|" + name;   // je Abfrageart: eine laufende Suche blockiert keine andere
                if (Pending.TryGetValue(key, out var old) && !old.IsCompleted) continue;
                // eigener Thread: hängende Zugriffe sollen den Threadpool nicht aufbrauchen
                var task = Task.Factory.StartNew(() => { try { return read(name); } catch { return null; } },
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                Pending[key] = task;
                tasks.Add(task);
            }
        }
        Task.WaitAll(tasks.ToArray(), timeoutMs);
        return tasks.Where(t => t.IsCompletedSuccessfully && t.Result != null).Select(t => t.Result).ToList();
    }
}

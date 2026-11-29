using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using NetStuff.Infrastructure;

namespace NetStuff.Services;

/// <summary>Was gelöscht werden soll – schon bereinigt (ohne Doppelte, ohne Einträge in mitgelöschten Ordnern, ohne Scan-Wurzel).</summary>
public sealed class DeletePlan
{
    public List<DiskNode> Items { get; init; }
    public long Bytes { get; init; }
    public long Files { get; init; }
    public long Folders { get; init; }
    /// <summary>Kein Papierkorb (Netzwerkfreigabe, unter Windows auch USB-Stick/Speicherkarte) – wird endgültig gelöscht.</summary>
    public bool Permanent { get; init; }
    /// <summary>Dateien, die nur in der Cloud liegen (OneDrive/iCloud) – Löschen entfernt sie auch dort.</summary>
    public long CloudFiles { get; init; }
    public bool IsEmpty => Items.Count == 0;
}

public sealed class DeleteResult
{
    public List<DiskNode> Deleted { get; } = new();
    public List<string> Errors { get; } = new();
    public long Bytes { get; set; }
    public bool Permanent { get; init; }
}

/// <summary>
/// Löschen aus dem Speicher-Checker: lokal immer in den Papierkorb (Windows) bzw. Papierkorb des Finders (macOS),
/// damit sich ein Fehlgriff rückgängig machen lässt. Wo es keinen Papierkorb gibt (Netzwerkfreigaben, unter Windows auch
/// Wechseldatenträger), wird nur nach ausdrücklicher Bestätigung endgültig gelöscht.
/// </summary>
public static class DiskCleaner
{
    /// <summary>Gibt es für diesen Pfad einen Papierkorb?</summary>
    public static bool HasTrash(string path)
    {
        if (string.IsNullOrEmpty(path) || DiskAnalyzer.IsNetworkPath(path)) return false;
        if (!OperatingSystem.IsWindows()) return OperatingSystem.IsMacOS();
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch { return false; }
    }

    /// <summary>Auswahl bereinigen: Scan-Wurzel nie, Einträge innerhalb ebenfalls gewählter Ordner nur einmal.</summary>
    public static DeletePlan Plan(IEnumerable<DiskNode> nodes)
    {
        var set = new HashSet<DiskNode>(nodes.Where(n => n != null && n.Parent != null && !n.IsRemoved));
        var items = set.Where(n => !HasAncestorIn(n, set)).OrderByDescending(n => n.Size).ToList();
        long cloud = 0;
        foreach (var n in items)
            cloud += n.IsDir ? n.AllFiles().LongCount(f => f.CloudOnly) : n.CloudOnly ? 1 : 0;
        return new DeletePlan
        {
            Items = items,
            Bytes = items.Sum(n => n.Size),
            Files = items.Sum(n => n.IsDir ? n.Files : 1),
            Folders = items.Count(n => n.IsDir) + items.Where(n => n.IsDir).Sum(n => n.Dirs),
            Permanent = items.Any(n => !HasTrash(n.FullPath)),
            CloudFiles = cloud,
        };

        static bool HasAncestorIn(DiskNode n, HashSet<DiskNode> s)
        {
            for (var a = n.Parent; a != null; a = a.Parent) if (s.Contains(a)) return true;
            return false;
        }
    }

    /// <summary>Duplikate: in jeder Gruppe bleibt die erste Datei (alphabetisch erster Pfad) erhalten.</summary>
    public static DeletePlan PlanDuplicates(IEnumerable<DuplicateGroup> groups) =>
        Plan(groups.Where(g => g.Files.Count > 1).SelectMany(g => g.Files.Skip(1)));

    /// <summary>Text für die Sicherheitsabfrage.</summary>
    public static string Prompt(DeletePlan plan, IEnumerable<DuplicateGroup> keepFrom = null)
    {
        var sb = new StringBuilder();
        string what = plan.Items.Count == 1
            ? (plan.Items[0].IsDir ? L.F("den Ordner „{0}“ mit {1:N0} Dateien", plan.Items[0].Name, plan.Files) : L.F("die Datei „{0}“", plan.Items[0].Name))
            : L.F("{0} ({1})", Count(plan.Items.Count, "Eintrag", "Einträge"), Count(plan.Files, "Datei", "Dateien"));
        sb.AppendLine(plan.Permanent
            ? L.F("{0} ENDGÜLTIG löschen? ({1})", what, DiskAnalyzer.FormatSize(plan.Bytes))
            : L.F("{0} in den Papierkorb verschieben? ({1})", what, DiskAnalyzer.FormatSize(plan.Bytes)));
        var root = plan.Items[0];
        while (root.Parent != null) root = root.Parent;
        string Rel(DiskNode n) => Path.GetRelativePath(root.FullPath, n.FullPath) + (n.IsDir ? Path.DirectorySeparatorChar.ToString() : "");
        sb.AppendLine();
        sb.AppendLine(L.F("Im Ordner {0}:", root.FullPath));
        foreach (var n in plan.Items.Take(8)) sb.AppendLine("• " + Rel(n) + "   " + n.SizeText);
        if (plan.Items.Count > 8) sb.AppendLine("• " + L.F("… und {0:N0} weitere", plan.Items.Count - 8));
        if (keepFrom != null)
        {
            var keep = keepFrom.Where(g => g.Files.Count > 1).Select(g => g.Files[0]).ToList();
            sb.AppendLine();
            sb.AppendLine(L.T("Erhalten bleibt in jeder Gruppe die erste Datei, z. B.:"));
            foreach (var n in keep.Take(3)) sb.AppendLine("✓ " + Rel(n));
        }
        if (plan.Permanent)
        {
            sb.AppendLine();
            sb.AppendLine(L.T("⚠ Hier gibt es keinen Papierkorb (Netzwerkfreigabe oder Wechseldatenträger). Die Dateien sind danach weg und lassen sich nicht wiederherstellen – außer über einen Netzwerk-Papierkorb oder Snapshots des NAS."));
        }
        if (plan.CloudFiles > 0)
        {
            sb.AppendLine();
            sb.AppendLine(L.F("⚠ {0:N0} Dateien liegen nur in der Cloud (OneDrive/iCloud). Löschen entfernt sie auch dort und auf allen anderen Geräten.", plan.CloudFiles));
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Löscht die Einträge des Plans (im Hintergrund aufrufen). Den Baum danach mit <see cref="ApplyToTree"/> im UI-Thread aktualisieren.</summary>
    public static DeleteResult Execute(DeletePlan plan, IProgress<string> progress, CancellationToken ct)
    {
        var result = new DeleteResult { Permanent = plan.Permanent };
        foreach (var n in plan.Items)
        {
            if (ct.IsCancellationRequested) break;
            var path = n.FullPath;
            progress?.Report(path);
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) { result.Deleted.Add(n); continue; }   // schon weg
                if (HasTrash(path)) MoveToTrash(path);
                else DeletePermanently(path, n.IsDir);
                if (File.Exists(path) || Directory.Exists(path)) result.Errors.Add(L.F("{0}: nicht gelöscht", path));
                else
                {
                    result.Deleted.Add(n);
                    result.Bytes += n.Size;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                result.Errors.Add($"{path}: {(ex is UnauthorizedAccessException ? L.T("Zugriff verweigert") : ex.Message)}");
            }
        }
        return result;
    }

    /// <summary>Statuszeile nach dem Löschen.</summary>
    public static string ResultText(DeleteResult r) =>
        (r.Permanent
            ? L.F("{0} gelöscht – {1} frei", Count(r.Deleted.Count, "Eintrag", "Einträge"), DiskAnalyzer.FormatSize(r.Bytes))
            : L.F("{0} in den Papierkorb verschoben – {1} werden frei, sobald der Papierkorb geleert ist", Count(r.Deleted.Count, "Eintrag", "Einträge"), DiskAnalyzer.FormatSize(r.Bytes)))
        + (r.Errors.Count > 0 ? " · " + L.F("{0:N0} nicht gelöscht", r.Errors.Count) : "");

    private static string Count(long n, string one, string many) => n.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " " + L.T(n == 1 ? one : many);

    public static string ErrorText(DeleteResult r) =>
        L.T("Nicht gelöscht:") + "\n\n" + string.Join("\n", r.Errors.Take(12)) + (r.Errors.Count > 12 ? "\n" + L.F("… und {0:N0} weitere", r.Errors.Count - 12) : "");

    /// <summary>Gelöschte Einträge aus dem Scan-Baum nehmen und Duplikat-Gruppen bereinigen (UI-Thread).</summary>
    public static void ApplyToTree(DeleteResult result, List<DuplicateGroup> groups = null)
    {
        foreach (var n in result.Deleted) n.Detach();
        if (groups == null) return;
        foreach (var g in groups) g.Files.RemoveAll(f => f.IsRemoved);
        groups.RemoveAll(g => g.Files.Count < 2);
    }

    /* ------------------------------------------------------------------ endgültig */

    private static void DeletePermanently(string path, bool isDir)
    {
        if (!isDir || File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return;
        }
        RemoveTree(new DirectoryInfo(path));
    }

    /// <summary>Ordner rekursiv löschen; schreibgeschützte Dateien vorher freigeben, Links/Junctions nur selbst entfernen (nie das Ziel).</summary>
    private static void RemoveTree(DirectoryInfo dir)
    {
        if (dir.LinkTarget == null)
            foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false }))
            {
                if (e is DirectoryInfo d) RemoveTree(d);
                else
                {
                    if ((e.Attributes & FileAttributes.ReadOnly) != 0) e.Attributes &= ~FileAttributes.ReadOnly;
                    e.Delete();
                }
            }
        if ((dir.Attributes & FileAttributes.ReadOnly) != 0) dir.Attributes &= ~FileAttributes.ReadOnly;
        dir.Delete(false);
    }

    /* ------------------------------------------------------------------ Papierkorb */

    private static void MoveToTrash(string path)
    {
        if (OperatingSystem.IsWindows()) WindowsRecycle(path);
        else if (OperatingSystem.IsMacOS()) MacTrash(path);
        else throw new PlatformNotSupportedException(L.T("Papierkorb wird auf diesem System nicht unterstützt."));
    }

    // Windows: Shell-Löschen mit „Rückgängig“ = Papierkorb. FOF_WANTNUKEWARNING: falls eine Datei zu groß für den Papierkorb ist,
    // fragt Windows nach, statt sie still endgültig zu löschen.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    [SupportedOSPlatform("windows")]
    private static void WindowsRecycle(string path)
    {
        int rc = 0;
        bool aborted = false;
        // Shell-Funktionen erwarten einen STA-Thread
        var t = new Thread(() =>
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = Path.GetFullPath(path) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
            };
            rc = SHFileOperation(ref op);
            aborted = op.fAnyOperationsAborted;
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (aborted) throw new OperationCanceledException();
        if (rc != 0) throw new IOException(rc switch
        {
            0x5 or 0x78 => L.T("Zugriff verweigert"),
            0x20 => L.T("Datei wird von einem anderen Programm verwendet"),
            0x7C or 0x7E or 0x402 => L.T("nicht gefunden"),
            _ => L.F("Windows-Fehler 0x{0:X}", rc),
        });
    }

    // macOS: -[NSFileManager trashItemAtURL:resultingItemURL:error:] – wie „In den Papierkorb legen“ im Finder (mit „Zurücklegen“).
    private const string ObjC = "/usr/lib/libobjc.dylib";

    [DllImport(ObjC)] private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr target, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr MsgPtr(IntPtr target, IntPtr sel, IntPtr arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr MsgStr(IntPtr target, IntPtr sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte MsgTrash(IntPtr target, IntPtr sel, IntPtr url, IntPtr resultingUrl, out IntPtr error);

    private static bool _foundation;

    private static void MacTrash(string path)
    {
        if (!_foundation)
        {
            NativeLibrary.TryLoad("/System/Library/Frameworks/Foundation.framework/Foundation", out _);
            _foundation = true;
        }
        var pool = objc_autoreleasePoolPush();
        try
        {
            var str = MsgStr(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), Path.GetFullPath(path));
            var url = MsgPtr(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), str);
            var fm = Msg(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
            if (str == IntPtr.Zero || url == IntPtr.Zero || fm == IntPtr.Zero) throw new IOException(L.T("Papierkorb nicht verfügbar"));
            if (MsgTrash(fm, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, IntPtr.Zero, out var error) != 0) return;
            string msg = null;
            if (error != IntPtr.Zero)
            {
                var desc = Msg(error, sel_registerName("localizedDescription"));
                if (desc != IntPtr.Zero) msg = Marshal.PtrToStringUTF8(Msg(desc, sel_registerName("UTF8String")));
            }
            throw new IOException(msg ?? L.T("Konnte nicht in den Papierkorb verschoben werden"));
        }
        finally { objc_autoreleasePoolPop(pool); }
    }
}

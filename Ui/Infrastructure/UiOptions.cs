namespace NetStuff.Ui.Infrastructure;

/// <summary>Startoptionen für automatisierte Läufe (wie die WPF-App): --page X --param Y --run --snapshot datei.png --snapdelay N --lang en --datadir ordner --report</summary>
public static class UiOptions
{
    public static string Page { get; private set; }
    public static string Param { get; private set; }
    public static bool Run { get; private set; }
    public static string Snapshot { get; private set; }
    public static int SnapDelay { get; private set; } = 3;
    public static string Lang { get; private set; }

    /// <summary>Eigener Datenordner (Tests, ohne die echten Projekte/Einstellungen zu berühren).</summary>
    public static string DataDir { get; private set; }

    /// <summary>Test: dieser Ordner gilt als einziges Cloud-Laufwerk („--cloud ordner“).</summary>
    public static string Cloud { get; private set; }

    /// <summary>Vor dem Screenshot das Ergebnis per „Zum Bericht“ ins aktive Projekt übernehmen.</summary>
    public static bool Report { get; private set; }

    /// <summary>Fenstergröße für Tests, z. B. „390x844“ (iPhone-Ansicht am Desktop).</summary>
    public static (int W, int H)? Size { get; private set; }

    /// <summary>Test der Kartenansicht: öffnet kurz vor dem Screenshot die Details der N-ten Karte (0 = erste), z. B. „--card 0“.</summary>
    public static int? Card { get; private set; }

    /// <summary>Test: Reiter Nr. N im Werkzeug auswählen, sobald es fertig ist (z. B. „--tab 1“).</summary>
    public static int? Tab { get; private set; }

    /// <summary>Test: Hinweistexte wie auf iPhone/iPad („--touch“).</summary>
    public static bool Touch { get; private set; }

    /// <summary>Test: Befehlszeile mit diesem Text öffnen („--command "ping nas"“); mit --run den ersten Vorschlag ausführen.</summary>
    public static string Command { get; private set; }

    /// <summary>Test: Beschriftungen für Screenreader prüfen und Ergebnis in diese Datei schreiben, dann beenden („--a11y datei.txt“).</summary>
    public static string A11y { get; private set; }

    /// <summary>Zu --command: sofort zuhören („--listen --wav datei.wav“ spielt unter Windows eine Aufnahme statt des Mikrofons ein).</summary>
    public static bool Listen { get; private set; }

    /// <summary>Zu --a11y: Speicher-Checker auslassen, weil er alle Laufwerke abfragt („--nodrives“, z. B. bei einer defekten Festplatte).</summary>
    public static bool NoDrives { get; private set; }

    /// <summary>Zu --a11y: nur Teil n von m („--part 1/4“).</summary>
    public static (int N, int Of) Part { get; private set; } = (1, 1);

    public static void Parse(string[] args)
    {
        string Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        Page = Arg("--page");
        Param = Arg("--param");
        Run = args.Contains("--run");
        Snapshot = Arg("--snapshot");
        if (int.TryParse(Arg("--snapdelay"), out var d)) SnapDelay = d;
        Lang = Arg("--lang");
        DataDir = Arg("--datadir");
        Cloud = Arg("--cloud");
        Command = Arg("--command");
        Listen = args.Contains("--listen");
        A11y = Arg("--a11y");
        Touch = args.Contains("--touch");
        NoDrives = args.Contains("--nodrives");
        var part = Arg("--part")?.Split('/');
        if (part?.Length == 2 && int.TryParse(part[0], out var n) && int.TryParse(part[1], out var of) && n >= 1 && n <= of) Part = (n, of);
        Report = args.Contains("--report");
        if (int.TryParse(Arg("--card"), out var card)) Card = card;
        if (int.TryParse(Arg("--tab"), out var tab)) Tab = tab;
        var size = Arg("--size")?.Split('x');
        if (size?.Length == 2 && int.TryParse(size[0], out var w) && int.TryParse(size[1], out var h)) Size = (w, h);
    }
}

namespace NetStuff.Ui.Infrastructure;

/// <summary>Gemeinsamer Start für alle Plattformen: Datenordner, Optionen, Sprache.</summary>
public static class Startup
{
    public static void Init(string[] args)
    {
        UiOptions.Parse(args ?? Array.Empty<string>());
        if (UiOptions.DataDir != null) Platform.DataDir = Path.GetFullPath(UiOptions.DataDir);
        // Testläufe (--datadir, --snapshot): nie automatisch ein echtes Cloud-Laufwerk verwenden
        if (UiOptions.DataDir != null || UiOptions.Snapshot != null) CloudStorage.AutoDetect = false;
        if (UiOptions.Cloud != null)
        {
            CloudStorage.TestRoot = Path.GetFullPath(UiOptions.Cloud);
            CloudStorage.AutoDetect = true;
        }
        Directory.CreateDirectory(Platform.DataDir);
        L.Init(UiOptions.Lang ?? AppSettings.Current.EffectiveLanguage);
        TaskScheduler.UnobservedTaskException += (_, a) => a.SetObserved();
    }
}

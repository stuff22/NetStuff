using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NetStuff.Services;
using Wpf.Ui.Tray.Controls;

namespace NetStuff.Infrastructure;

/// <summary>
/// Symbol im Infobereich, solange die Überwachung läuft: Farbpunkt = schlechtester Zustand. Ist es eingeschaltet, versteckt das
/// Schließen des Fensters Net-Stuff nur; beendet wird dann über das Menü des Symbols.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly MainWindow _window;
    private readonly BitmapImage _app = new(new Uri("pack://application:,,,/Assets/netstuff.png"));
    private readonly MenuItem _toggle = new();
    private NotifyIcon _icon;
    private Level? _shown;
    private bool _hintShown;

    /// <summary>Wirklich beenden (Menü, Abmelden, Herunterfahren) statt verstecken.</summary>
    public bool Exiting { get; set; }

    public TrayIcon(MainWindow window)
    {
        _window = window;
        MonitorService.Updated += (_, _) => window.Dispatcher.BeginInvoke(Update);
    }

    public void Update()
    {
        if (Exiting) return;
        // Bei verstecktem Fenster muss das Symbol bleiben, auch wenn die Überwachung über das Menü gestoppt wurde
        if (!MonitorService.IsRunning && _window.IsVisible) { Remove(); return; }
        _icon ??= Create();
        _toggle.Header = L.T(MonitorService.IsRunning ? "Überwachung stoppen" : "Überwachung starten");
        _icon.TooltipText = "Net-Stuff – " + MonitorService.Summary;
        if (_shown != MonitorService.Overall)
        {
            _shown = MonitorService.Overall;
            _icon.Icon = Draw(_shown.Value);
        }
        if (!_icon.IsRegistered) _icon.Register();
    }

    private NotifyIcon Create()
    {
        var open = new MenuItem { Header = L.T("Net-Stuff öffnen"), FontWeight = FontWeights.SemiBold };
        open.Click += (_, _) => ShowWindow();
        _toggle.Click -= Toggle;
        _toggle.Click += Toggle;
        var exit = new MenuItem { Header = L.T("Net-Stuff beenden") };
        exit.Click += (_, _) => { Exiting = true; _window.Close(); };
        (_toggle.Parent as ContextMenu)?.Items.Remove(_toggle);
        var menu = new ContextMenu();
        foreach (var i in new object[] { open, _toggle, new Separator(), exit }) menu.Items.Add(i);
        var icon = new NotifyIcon { Menu = menu, MenuOnRightClick = true, FocusOnLeftClick = false };
        icon.LeftClick += (_, _) => ShowWindow();
        return icon;
    }

    private static void Toggle(object sender, RoutedEventArgs e)
    {
        if (MonitorService.IsRunning) MonitorService.Stop(); else MonitorService.Start();
    }

    private BitmapSource Draw(Level level)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(_app, new Rect(0, 0, 32, 32));
            var color = level switch { Level.Ok => Palette.Ok, Level.Warn => Palette.Warn, Level.Bad => Palette.Bad, _ => Colors.Gray };
            dc.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 2), new Point(23, 23), 8, 8);
        }
        var bmp = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Beim Schließen des Fensters: true = nur versteckt, Überwachung läuft weiter.</summary>
    public bool HideInstead()
    {
        if (Exiting || !AppSettings.Current.MonitorTray || !MonitorService.IsRunning) return false;
        _window.Hide();
        Update();
        TrayInstance.Hidden(() => _window.Dispatcher.BeginInvoke(ShowWindow));
        if (!_hintShown) Notifier.Show(L.T("Net-Stuff überwacht weiter"), L.T("Das Fenster ist geschlossen. Öffnen oder beenden über das Symbol neben der Uhr."));
        _hintShown = true;
        return true;
    }

    public void ShowWindow()
    {
        TrayInstance.Visible();
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        Update();
    }

    private void Remove()
    {
        if (_icon == null) return;
        try { _icon.Unregister(); _icon.Dispose(); } catch { }
        _icon = null;
        _shown = null;
    }

    public void Dispose() => Remove();
}

/// <summary>
/// Wer Net-Stuff startet, während es versteckt im Infobereich läuft, will das vorhandene Fenster – sonst würde doppelt überwacht und gemeldet.
/// Mehrere sichtbare Fenster bleiben erlaubt.
/// </summary>
public static class TrayInstance
{
    private static EventWaitHandle _event;
    private static RegisteredWaitHandle _wait;

    private static string Name => @"Local\Net-Stuff-Tray-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Platform.DataDir.ToLowerInvariant())))[..16];

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);

    public static void Hidden(Action show)
    {
        Visible();
        _event = new EventWaitHandle(false, EventResetMode.AutoReset, Name);
        _wait = ThreadPool.RegisterWaitForSingleObject(_event, (_, _) => show(), null, Timeout.Infinite, true);
    }

    public static void Visible()
    {
        _wait?.Unregister(null);
        _event?.Dispose();
        (_wait, _event) = (null, null);
    }

    public static bool Exists
    {
        get
        {
            if (!EventWaitHandle.TryOpenExisting(Name, out var e)) return false;
            e.Dispose();
            return true;
        }
    }

    /// <summary>Verstecktes Fenster nach vorn holen; false = keines vorhanden.</summary>
    public static bool ShowExisting()
    {
        if (!EventWaitHandle.TryOpenExisting(Name, out var e)) return false;
        using (e)
        {
            AllowSetForegroundWindow(-1);
            return e.Set();
        }
    }
}

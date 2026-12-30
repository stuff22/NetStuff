using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using NetStuff.Services;

namespace NetStuff.Ui.Infrastructure;

/// <summary>
/// Symbol in der Menüleiste (Mac) bzw. im Infobereich, solange die Überwachung läuft. Ist es eingeschaltet, versteckt das Schließen
/// des Fensters Net-Stuff nur; beendet wird über das Menü oder ⌘Q. Nur am Desktop – iPhone und iPad halten Apps im Hintergrund an.
/// </summary>
public sealed class DesktopTray
{
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly Window _window;
    private readonly NativeMenuItem _toggle = new();
    private TrayIcon _icon;
    private Level? _shown;
    private bool _hintShown;

    public DesktopTray(IClassicDesktopStyleApplicationLifetime desktop, Window window)
    {
        (_desktop, _window) = (desktop, window);
        _toggle.Click += (_, _) => { if (MonitorService.IsRunning) MonitorService.Stop(); else MonitorService.Start(); };
        MonitorService.Updated += (_, _) => Dispatcher.UIThread.Post(Update);
        window.Closing += (_, e) =>
        {
            // Beenden (⌘Q), Abmelden und Herunterfahren nie aufhalten
            if (e.CloseReason != WindowCloseReason.WindowClosing || UiOptions.Snapshot != null || !AppSettings.Current.MonitorTray || !MonitorService.IsRunning) return;
            e.Cancel = true;
            window.Hide();
            Update();
            if (!_hintShown) Notifier.Show(L.T("Net-Stuff überwacht weiter"), L.T("Das Fenster ist geschlossen. Öffnen oder beenden über das Symbol neben der Uhr."));
            _hintShown = true;
        };
        // Klick auf das Dock-Symbol
        if (Application.Current?.TryGetFeature<IActivatableLifetime>() is { } a)
            a.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) ShowWindow(); };
        desktop.Exit += (_, _) => { MonitorService.Flush(); _icon?.Dispose(); };
    }

    private void ShowWindow()
    {
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        Update();
    }

    private void Update()
    {
        if (!MonitorService.IsRunning && _window.IsVisible) { if (_icon != null) _icon.IsVisible = false; return; }
        _icon ??= Create();
        _toggle.Header = L.T(MonitorService.IsRunning ? "Überwachung stoppen" : "Überwachung starten");
        _icon.ToolTipText = "Net-Stuff – " + MonitorService.Summary;
        if (_shown != MonitorService.Overall)
        {
            _shown = MonitorService.Overall;
            _icon.Icon = Draw(_shown.Value);
        }
        _icon.IsVisible = true;
    }

    private TrayIcon Create()
    {
        var open = new NativeMenuItem(L.T("Net-Stuff öffnen"));
        open.Click += (_, _) => ShowWindow();
        var exit = new NativeMenuItem(L.T("Net-Stuff beenden"));
        exit.Click += (_, _) => _desktop.Shutdown();
        var icon = new TrayIcon { Menu = new NativeMenu { open, _toggle, new NativeMenuItemSeparator(), exit } };
        icon.Clicked += (_, _) => ShowWindow();
        return icon;
    }

    private static WindowIcon Draw(Level level)
    {
        using var app = new Bitmap(AssetLoader.Open(new Uri("avares://NetStuff.Ui/Assets/netstuff.png")));
        var bmp = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var dc = bmp.CreateDrawingContext())
        {
            dc.DrawImage(app, new Rect(0, 0, 64, 64));
            dc.DrawEllipse(Palette.For(level), new Pen(Brushes.White, 4), new Point(46, 46), 16, 16);
        }
        return new WindowIcon(bmp);
    }
}

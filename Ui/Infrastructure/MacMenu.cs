using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using NetStuff.Ui.Views;

namespace NetStuff.Ui.Infrastructure;

/// <summary>
/// Menüleiste am Mac: App-Menü (Über, Einstellungen), Werkzeuge, Fenster, Hilfe. Ohne eigenes App-Menü zeigt Avalonia
/// „About Avalonia“. „Ausblenden“ und „Beenden“ ergänzt macOS bzw. Avalonia selbst.
/// </summary>
public static class MacMenu
{
    private const string SupportUrl = "https://www.it-stuff.at/apps/support/";

    /// <summary>App-Menü – vor dem ersten Fenster setzen.</summary>
    public static NativeMenu BuildAppMenu(Func<MainView> main)
    {
        var menu = new NativeMenu();
        menu.Add(Item(L.T("Über Net-Stuff"), () => _ = AboutAsync(main())));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item(L.T("Einstellungen …"), () => main()?.Open("settings"), new KeyGesture(Key.OemComma, KeyModifiers.Meta)));
        return menu;
    }

    /// <summary>Menüs des Hauptfensters: jedes Werkzeug ist auch über die Menüleiste erreichbar.</summary>
    public static NativeMenu BuildWindowMenu(Window window, Func<MainView> main)
    {
        var tools = new NativeMenu();
        tools.Add(Item(L.T("Befehl eingeben …"), () => main()?.OpenCommands(), new KeyGesture(Key.K, KeyModifiers.Meta)));
        tools.Add(new NativeMenuItemSeparator());
        foreach (var group in Tools.Visible.Where(t => t.Group != "App").GroupBy(t => t.Group))
        {
            var sub = new NativeMenu();
            foreach (var t in group) sub.Add(Item(L.T(t.Title), () => main()?.Open(t.Key)));
            tools.Add(new NativeMenuItem(L.T(group.Key)) { Menu = sub });
        }

        var win = new NativeMenu();
        win.Add(Item(L.T("Im Dock ablegen"), () => window.WindowState = WindowState.Minimized, new KeyGesture(Key.M, KeyModifiers.Meta)));
        win.Add(Item(L.T("Zoomen"), () => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));
        win.Add(new NativeMenuItemSeparator());
        win.Add(Item(L.T("Schließen"), window.Close, new KeyGesture(Key.W, KeyModifiers.Meta)));

        var help = new NativeMenu();
        help.Add(Item(L.T("Neues"), () => main()?.Open("news")));
        help.Add(Item(L.T("Net-Stuff-Support"), () => _ = window.Launcher.LaunchUriAsync(new Uri(SupportUrl))));

        var bar = new NativeMenu();
        bar.Add(new NativeMenuItem(L.T("Werkzeuge")) { Menu = tools });
        bar.Add(new NativeMenuItem(L.T("Fenster")) { Menu = win });
        bar.Add(new NativeMenuItem(L.T("Hilfe")) { Menu = help });
        return bar;
    }

    private static async Task AboutAsync(MainView main)
    {
        if (main == null) return;
        await ToolView.ConfirmAsync(main, "Net-Stuff",
            L.F("Version {0}", Services.Changelog.CurrentVersion) + "\n© 2026 iT-Stuff – Christoph Schlechta\nwww.it-stuff.at", "OK", false, null);
    }

    private static NativeMenuItem Item(string header, Action run, KeyGesture gesture = null)
    {
        var item = new NativeMenuItem(header) { Gesture = gesture };
        item.Click += (_, _) => run();
        return item;
    }
}

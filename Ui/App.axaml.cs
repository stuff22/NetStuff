using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using NetStuff.Ui.Views;

namespace NetStuff.Ui;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Infrastructure.ErrorGuard.Install();
        RequestedThemeVariant = AppSettings.Current.Theme switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainView Main() => desktop.MainWindow?.Content as MainView;
            if (OperatingSystem.IsMacOS()) NativeMenu.SetMenu(this, Infrastructure.MacMenu.BuildAppMenu(Main));
            var window = new MainWindow();
            if (OperatingSystem.IsMacOS()) NativeMenu.SetMenu(window, Infrastructure.MacMenu.BuildWindowMenu(window, Main));
            desktop.MainWindow = window;
            _tray = new Infrastructure.DesktopTray(desktop, window);
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new MainView();   // iPhone/iPad
        base.OnFrameworkInitializationCompleted();
        Avalonia.Threading.Dispatcher.UIThread.Post(Services.MonitorService.AutoStart);
    }

    private Infrastructure.DesktopTray _tray;
}

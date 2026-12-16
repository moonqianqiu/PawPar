using System.Windows;
using PawPar.Services;

namespace PawPar;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var settings = SettingsService.Load();
        Loc.Apply(settings.Language);
        ThemeManager.Apply(ParseTheme(settings.Theme));
        var window = new MainWindow(settings, e.Args);
        MainWindow = window;
        window.Show();
    }

    private static AppTheme ParseTheme(string? value) => value switch
    {
        "Light" => AppTheme.Light,
        "Dark" => AppTheme.Dark,
        _ => AppTheme.System
    };
}
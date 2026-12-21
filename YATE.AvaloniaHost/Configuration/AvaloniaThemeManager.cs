using System;
using Avalonia;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;

namespace YATE.AvaloniaHost.Configuration;

internal static class AvaloniaThemeManager
{
    private static readonly Uri ThemeBaseUri = new("avares://YATE.AvaloniaHost/App.axaml");

    private static StyleInclude? s_currentThemeInclude;

    public static void Apply(Application application, AvaloniaThemeMode mode)
    {
        if (s_currentThemeInclude is not null)
        {
            application.Styles.Remove(s_currentThemeInclude);
        }

        application.RequestedThemeVariant = mode == AvaloniaThemeMode.Light
            ? ThemeVariant.Light
            : ThemeVariant.Dark;

        s_currentThemeInclude = new StyleInclude(ThemeBaseUri)
        {
            Source = new Uri(mode == AvaloniaThemeMode.Light
                ? "avares://YATE.AvaloniaTheme.Dark/LightTheme.axaml"
                : "avares://YATE.AvaloniaTheme.Dark/DarkTheme.axaml")
        };

        application.Styles.Add(s_currentThemeInclude);
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using YATE.AvaloniaHost.Configuration;

namespace YATE.AvaloniaHost;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        var settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
        AvaloniaThemeManager.Apply(this, settings.LoadThemeMode());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose; // also if a pane floats in its own window
            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }
}

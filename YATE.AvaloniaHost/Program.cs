using Avalonia;
using System;
using System.Diagnostics;
using System.IO;

namespace YATE.AvaloniaHost;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Capture the full details of otherwise-opaque crashes (e.g. Dock host-window teardown) so the
        // real stack is available even when third-party frames have no debug symbols.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash(e.ExceptionObject as Exception, "AppDomain");
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) => LogCrash(e.Exception, "UnobservedTask");

        try
        {
            Configuration.AvaloniaSettingsPathProvider.Choose(args);
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            LogCrash(ex, "Main");
            throw;
        }
    }

    private static void LogCrash(Exception? exception, string source)
    {
        if (exception is null)
        {
            return;
        }

        string text = $"=== {DateTime.Now:O} [{source}] ==={Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}";
        Debug.WriteLine(text);

        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "yate-crash.log");
            File.AppendAllText(path, text);
        }
        catch
        {
            // Never let crash logging itself throw.
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}

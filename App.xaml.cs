using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace LaunchNow;

public partial class App : Application
{
    private Views.MainWindow? _mainWindow;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash("AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => LogCrash("TaskScheduler", e.Exception);
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        LogCrash("XamlUnhandled", e.Exception, e.Message);
    }

    private static void LogCrash(string source, Exception? ex, string? extra = null)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LaunchNow");
            Directory.CreateDirectory(dir);
            string log = $"[{DateTime.Now:O}] [{source}] {extra}\n{ex}\n\n";
            File.AppendAllText(Path.Combine(dir, "crash.log"), log);
        }
        catch { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        bool startInBackgroundArg = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));

        _mainWindow = new Views.MainWindow(startInBackgroundArg);
    }
}

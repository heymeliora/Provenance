using Microsoft.UI.Xaml;
using System.IO;
using Provenance.Common;
using Provenance.Common.Logging;
using Provenance.WinUI.Views.Main;
using Provenance.WinUI.Services;
using Serilog;
using Serilog.Events;
using Velopack;

namespace Provenance.WinUI;

public partial class App : Application
{
    private Window? _startupWindow;
    internal static Window? ActiveWindow { get; private set; }
    internal static string? LogsProblem { get; private set; }
    internal static string LogsFolder { get; private set; } = "";

    static App()
    {
        // Keep established account and settings data available to both app versions,
        // while isolating WinUI logs and runtime files under a separate user folder.
        var userDataRoot = AppPaths.Special(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(userDataRoot)) userDataRoot = AppPaths.LocalAppData;
        var winUiData = Path.Combine(userDataRoot, "Provenance.WinUI");
        AppPaths.SetLogsFolder(Path.Combine(winUiData, "logs"));
        var userRuntime = Path.Combine(winUiData, "runtime");
        AppPaths.SetRuntimeFolder(userRuntime);
    }

    public App()
    {
        AppCulture.Apply();
        InitializeComponent();

        UnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled WinUI exception");
            args.Handled = true;
            if (ActiveWindow is MainWindow main) main.ReportUnexpectedException(args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error(args.ExceptionObject as Exception, "Unhandled AppDomain exception");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.Information("Process exit");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var launch = new LaunchArgs(Environment.GetCommandLineArgs()[1..]);
        InitializeProcessServices();
        Log.Information("WinUI launch received; command-line={CommandLine}, after-update={AfterUpdate}",
            launch.FromCommandLine, launch.AfterUpdate);
        if (!launch.AfterUpdate && !launch.FromCommandLine && TrayCopy.ReuseRunning())
        {
            Exit();
            return;
        }

        var window = _startupWindow ??= new MainWindow(launch);
        ActiveWindow = window;
        window.Activate();

        Log.Information("WinUI main window constructed");
        Log.Information("WinUI main window activated");
        if (SelfUpdater.InstalledCopy)
        {
            try { VelopackApp.Build().SetAutoApplyOnStartup(false).SetLogger(new VelopackLog()).Run(); }
            catch (Exception ex) { Log.Warning(ex, "Velopack start-up failed"); }
        }

        if (SelfUpdater.InstalledCopy)
            CloseRequest.Listen(() => window.DispatcherQueue.TryEnqueue(window.Close));
    }

    private static void InitializeProcessServices()
    {
        var logs = AppPaths.Logs;
        var error = StartLogging(logs);
        if (error is null)
            LogsFolder = logs;
        else
        {
            LogsProblem = $"Provenance couldn't open its user log folder ({error.Message}).";
        }
    }

    private static Exception? StartLogging(string folder)
    {
        string? probe = null;
        try
        {
            Directory.CreateDirectory(folder);
            probe = Path.Combine(folder, ".provenance-log-write-test-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            File.Delete(probe);
            LogSetup.ToDailyFile(folder, "launcher-winui", 14, LogEventLevel.Debug, LogSetup.AppTemplate);
            return null;
        }
        catch (Exception ex)
        {
            if (probe is not null)
                try { File.Delete(probe); } catch { }
            return ex;
        }
    }
}

using Microsoft.UI.Xaml;
using Provenance.Common;
using Provenance.Common.Logging;
using Provenance.Common.Security;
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

    public App()
    {
        AppCulture.Apply();
        var ownsNewFiles = ProtectedFolders.OwnNewFilesAsAdministrators();
        if (LogSetup.ElevatedFolder(out var problem) is { } logs)
            LogSetup.ToDailyFile(logs, "launcher", 14, LogEventLevel.Debug, LogSetup.AppTemplate);
        else LogsProblem = problem;
        if (!ownsNewFiles) Log.Warning("New files won't be Administrators' if this PC's policy says otherwise");
        try { VelopackApp.Build().SetAutoApplyOnStartup(false).SetLogger(new VelopackLog()).Run(); }
        catch (Exception ex) { Log.Warning(ex, "Velopack start-up failed"); }
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = _startupWindow ??= new MainWindow(new LaunchArgs(Environment.GetCommandLineArgs()[1..]));
        ActiveWindow = window;
        if (SelfUpdater.InstalledCopy)
            CloseRequest.Listen(() => window.DispatcherQueue.TryEnqueue(window.Close));
        window.Activate();
    }
}

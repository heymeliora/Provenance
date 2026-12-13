using System.Diagnostics;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Game;
using Provenance.Common.Patcher;
using Provenance.Common.Security;
using Provenance.WinUI.Views.Dialogs;
using Serilog;
using Velopack;
using Velopack.Locators;

namespace Provenance.WinUI.Services;

internal static class SelfUpdater
{
    internal const string UpdateServer = "https://updates.provenancexi.app/";
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(30);
    private static readonly string[] InUseNames = ["Provenance", "Provenance Watcher", "pol"];
    private static string? _tag;
    internal static string? Tag => Volatile.Read(ref _tag);

    internal static bool InstalledCopy { get; } =
        File.Exists(Path.Combine(AppContext.BaseDirectory, "sq.version")) &&
        File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "Update.exe"));

    internal static async Task<bool> RunAsync(XamlRoot root, LaunchArgs args, bool shiftAtStart, CancellationToken appClosing)
    {
        if (!InstalledCopy || args.Restart is not null) return false;
        Log.Information("Checking for Provenance updates");
        while (!appClosing.IsCancellationRequested)
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(appClosing);
            bool closedByUser = false;
            var stage = new TextBlock { Text = "Checking for Provenance updates…", TextWrapping = TextWrapping.Wrap };
            var detail = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var progress = new ProgressBar { IsIndeterminate = true, MinWidth = 340, Visibility = Visibility.Collapsed };
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(stage);
            content.Children.Add(progress);
            content.Children.Add(detail);
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = "Provenance updates",
                Content = content,
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            dialog.CloseButtonClick += (_, _) => { closedByUser = true; cancel.Cancel(); };
            var shown = dialog.ShowAsync().AsTask();
            try
            {
                var locator = VelopackLocator.Current;
                var source = new ChannelSource(UpdateServer, locator.CurrentlyInstalledVersion, feedRead: NoteFeed);
                var updates = new UpdateManager(source, null, locator);
                if (!updates.IsInstalled)
                {
                    dialog.Hide();
                    await shown;
                    return false;
                }

                if (locator.RootAppDir is not { Length: > 0 } appRoot)
                {
                    Log.Warning("Velopack has no installation directory; skipping the update check");
                    dialog.Hide();
                    await shown;
                    return false;
                }

                if (RunningFrom(appRoot, "Update") is not null)
                {
                    Log.Information("Another Update.exe is installing Provenance; this copy closes");
                    dialog.Hide();
                    await shown;
                    return true;
                }
                if (RunningFrom(appRoot, InUseNames) is not null)
                {
                    Log.Information("Another Provenance or PlayOnline process is using this install folder; update check is deferred");
                    dialog.Hide();
                    await shown;
                    return false;
                }

                if (args.AfterUpdate && updates.UpdatePendingRestart?.Version is { } pending)
                    throw new UpdateFailure("Provenance couldn't install the update",
                        $"Version {pending} is still waiting to install. Restart your PC and try again.");

                var check = Task.Run(() => updates.CheckForUpdatesAsync());
                if (await Task.WhenAny(check, Task.Delay(CheckTimeout, cancel.Token)) != check)
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    _ = check.ContinueWith(t => Log.Debug(t.Exception, "The abandoned update check failed"), TaskContinuationOptions.OnlyOnFaulted);
                    throw new UpdateFailure("Provenance couldn't check for updates", "Check your internet connection and try again.");
                }
                var update = await check;
                cancel.Token.ThrowIfCancellationRequested();
                if (update is null)
                {
                    Log.Information("Provenance is up to date");
                    dialog.Hide();
                    await shown;
                    return false;
                }

                var target = update.TargetFullRelease;
                stage.Text = $"Downloading Provenance {target.Version}";
                progress.Visibility = Visibility.Visible;
                progress.IsIndeterminate = false;
                detail.Text = "0%";
                using (var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token))
                {
                    stall.CancelAfter(StallTimeout);
                    try
                    {
                        await Task.Run(() => updates.DownloadUpdatesAsync(update, percent =>
                        {
                            stall.CancelAfter(StallTimeout);
                            dialog.DispatcherQueue.TryEnqueue(() =>
                            {
                                progress.Value = Math.Clamp(percent, 0, 100);
                                detail.Text = $"{percent}%";
                            });
                        }, stall.Token));
                    }
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                    {
                        throw new UpdateFailure("Provenance couldn't download the update", "The download stopped responding. Check your internet connection and try again.");
                    }
                }

                cancel.Token.ThrowIfCancellationRequested();
                var package = locator.PackagesDir is { } packages ? Path.Combine(packages, target.FileName) : null;
                try { await source.RecheckAsync(target, package, cancel.Token); }
                catch (ReleaseRefusedException ex)
                {
                    Log.Warning("Provenance {Version} was refused: {Reason}", target.Version, ex.Message);
                    throw new UpdateFailure("Provenance couldn't verify the update", "The update didn't pass its security check, so it wasn't installed. Try again later.");
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    Log.Warning(ex, "The update statement couldn't be checked before installation");
                    throw new UpdateFailure("Provenance couldn't download the update", "The update couldn't be verified before installation. Check your internet connection and try again.");
                }

                if (!await CloseOtherCopiesAsync(appRoot, cancel.Token))
                    throw new UpdateFailure("Provenance couldn't close", "Another copy of Provenance is still open. Close it and try the update again.");

                if (RunningFrom(appRoot, InUseNames) is not null)
                {
                    dialog.Hide();
                    await shown;
                    return false;
                }
                stage.Text = "Installing the update…";
                detail.Text = "Provenance will restart when the update is installed.";
                progress.IsIndeterminate = true;
                dialog.Hide();
                await shown;
                Log.Information("Starting Update.exe for Provenance {Version}", target.Version);
                UpdateExe.Apply(locator, target, silent: false, waitPid: checked((uint)Environment.ProcessId), restart: true, args.ForRestart(shiftAtStart));
                return true;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                dialog.Hide();
                await shown;
                if (closedByUser || appClosing.IsCancellationRequested) return true;
            }
            catch (UpdateFailure problem)
            {
                Log.Warning("{Title}: {Detail}", problem.Title, problem.Detail);
                dialog.Hide();
                await shown;
                if (!await MessageDialog.ConfirmAsync(root, problem.Title, problem.Detail, "Try again", safeDefault: true))
                    return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Provenance couldn't check or install updates");
                dialog.Hide();
                await shown;
                if (!await MessageDialog.ConfirmAsync(root, "Provenance couldn't update", "Check your internet connection and try again.", "Try again", safeDefault: true))
                    return true;
            }
        }
        return true;
    }

    internal static async Task<bool> UpdateWaitingAsync()
    {
        if (!InstalledCopy) return false;
        try
        {
            var locator = VelopackLocator.Current;
            var updates = new UpdateManager(new ChannelSource(UpdateServer, locator.CurrentlyInstalledVersion, feedRead: NoteFeed), null, locator);
            if (!updates.IsInstalled) return false;
            var check = Task.Run(() => updates.CheckForUpdatesAsync());
            if (await Task.WhenAny(check, Task.Delay(CheckTimeout)) != check)
            {
                _ = check.ContinueWith(t => Log.Debug(t.Exception, "The background update check failed"), TaskContinuationOptions.OnlyOnFaulted);
                return false;
            }
            return await check is not null;
        }
        catch (Exception ex)
        {
            Log.Information(ex, "The background update check failed; leaving it for the next start");
            return false;
        }
    }

    internal static async Task RestartNowAsync(bool shiftAtStart, CancellationToken cancellationToken)
    {
        var locator = VelopackLocator.Current;
        if (locator.RootAppDir is not { Length: > 0 } appRoot)
            throw new UpdateFailure("Provenance couldn't restart", "Windows couldn't locate the installed app directory.");
        var source = new ChannelSource(UpdateServer, locator.CurrentlyInstalledVersion, feedRead: NoteFeed);
        var updates = new UpdateManager(source, null, locator);
        var check = Task.Run(() => updates.CheckForUpdatesAsync(), cancellationToken);
        if (await Task.WhenAny(check, Task.Delay(CheckTimeout, cancellationToken)) != check)
            throw new UpdateFailure("Provenance couldn't restart", "The update check took too long. Try again.");
        var update = await check;
        if (update is null)
            throw new UpdateFailure("Provenance couldn't restart", "The update is no longer available. Try again later.");
        var target = update.TargetFullRelease;
        var package = locator.PackagesDir is { } packages ? Path.Combine(packages, target.FileName) : null;
        await source.RecheckAsync(target, package, cancellationToken);
        if (!await CloseOtherCopiesAsync(appRoot, cancellationToken))
            throw new UpdateFailure("Provenance couldn't close", "Another copy of Provenance is still open. Close it and try again.");
        UpdateExe.Apply(locator, target, silent: false, waitPid: checked((uint)Environment.ProcessId), restart: true, LaunchArgs.ForRestartNow());
    }

    private static void NoteFeed(IReadOnlyList<SemanticVersion> feed)
    {
        if (VersionTag.Own() is not { } own) return;
        Volatile.Write(ref _tag, VersionTag.For(own, feed));
    }

    private static string? RunningFrom(string? root, params string[] names)
    {
        if (root is null) return null;
        foreach (var name in names)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId) continue;
                    string? path;
                    try
                    {
                        path = name.Equals("pol", StringComparison.OrdinalIgnoreCase)
                            ? process.Modules.Cast<ProcessModule>().Select(m => m.FileName).FirstOrDefault(p => p is not null && PathInside.IsUnder(root, p))
                            : ProcessTree.ImagePath(process.Id);
                    }
                    catch { return $"{name}.exe ({process.Id})"; }
                    if (path is not null && PathInside.IsUnder(root, path)) return $"{name}.exe ({process.Id})";
                }
            }
        }
        return null;
    }

    private static async Task<bool> CloseOtherCopiesAsync(string root, CancellationToken cancellationToken)
    {
        bool hadOthers = RunningFrom(root, "Provenance") is not null;
        CloseRequest.AskOthers();
        if (!hadOthers)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            return true;
        }

        long until = Environment.TickCount64 + (long)RestartWait.TotalMilliseconds;
        while (RunningFrom(root, "Provenance") is not null)
        {
            if (Environment.TickCount64 >= until) return false;
            await Task.Delay(100, cancellationToken);
        }
        return true;
    }

    private sealed class UpdateFailure(string title, string detail) : Exception(title)
    {
        internal string Title { get; } = title;
        internal string Detail { get; } = detail;
    }
}

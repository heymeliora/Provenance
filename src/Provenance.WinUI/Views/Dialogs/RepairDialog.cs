using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common;
using Provenance.Common.Install;
using Provenance.Common.Mirror;
using Provenance.Common.Patcher;
using Provenance.Common.PolFormat;
using Provenance.Common.Progress;
using Provenance.Common.Security;
using Serilog;

namespace Provenance.WinUI.Views.Dialogs;

internal static class RepairDialog
{
    internal static async Task ShowAsync(XamlRoot root, PolRegion region, CancellationToken windowClosing)
    {
        if (PolPaths.TryGetInstallFolder(region, GameProduct.Viewer) is not { } viewer
            || PolPaths.TryGetInstallFolder(region, GameProduct.Game) is not { } game)
        {
            await MessageDialog.ShowNoticeAsync(root, "Nothing to repair",
                "Provenance couldn't find both the PlayOnline Viewer and FINAL FANTASY XI on this PC.");
            return;
        }

        var status = new TextBlock { Text = "Checking game files", TextWrapping = TextWrapping.Wrap };
        var meter = new ProgressBar { IsIndeterminate = true };
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(status);
        panel.Children.Add(meter);
        panel.Children.Add(new ScrollViewer { Content = details, MaxHeight = 280 });
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Repair game files",
            Content = panel,
            CloseButtonText = "Stop",
            DefaultButton = ContentDialogButton.Close,
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(windowClosing);
        var token = stop.Token;
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = true;
        var asking = false;
        int changed = 0;
        var dispatcher = panel.DispatcherQueue;

        void Report(string text) => dispatcher.TryEnqueue(() =>
        {
            if (running && !asking && !token.IsCancellationRequested)
                status.Text = text;
        });

        bool Confirm(RepairPlan plan)
        {
            var size = ByteText.Size(plan.Bytes, kb: true);
            var prompt = plan.Count == 0 ? "Repair can finish an interrupted PlayOnline Viewer update."
                : $"Repair found {plan.Count} {(plan.Count == 1 ? "file" : "files")} that need replacement ({size}). Download and replace them?";
            if (plan.Work[GameProduct.Game.Slug].Count > 0)
                prompt += " This will remove any DAT modifications applied directly to those game files.";

            if (!dispatcher.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested) return;
                    asking = true;
                    status.Text = prompt;
                    meter.Visibility = Visibility.Collapsed;
                    dialog.PrimaryButtonText = "Repair";
                    dialog.CloseButtonText = "Cancel";
                })) return false;
            return confirmation.Task.WaitAsync(token).GetAwaiter().GetResult();
        }

        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            if (!asking) return;
            asking = false;
            dialog.PrimaryButtonText = "";
            dialog.CloseButtonText = "Stop";
            status.Text = "Repairing game files";
            meter.Visibility = Visibility.Visible;
            confirmation.TrySetResult(true);
        };
        dialog.Closing += (_, args) =>
        {
            if (!running) return;
            args.Cancel = true;
            if (asking)
            {
                asking = false;
                dialog.PrimaryButtonText = "";
                confirmation.TrySetResult(false);
            }
            else
            {
                stop.Cancel();
                status.Text = "Stopping repair";
            }
        };

        async void Run(ContentDialog sender, ContentDialogOpenedEventArgs args)
        {
            sender.Opened -= Run;
            try
            {
                var result = await Task.Run(() => GameFilesLock.Locked(GameFilesLock.Job.Repair, token,
                    new InlineProgress<PatchProgress>(progress => Report(progress.Text)), () =>
                    {
                        EnsureGameClosed();
                        var staging = Path.Combine(AppPaths.RuntimeSubDir("repair"), Guid.NewGuid().ToString("N"));
                        var repair = new GameRepair(MirrorClient.Shared, MirrorLayout.RegionFolder(region))
                        {
                            StagingDir = staging,
                            Status = Report,
                            Changing = () => Interlocked.Exchange(ref changed, 1),
                            Fixed = () => Interlocked.Exchange(ref changed, 1),
                        };
                        try
                        {
                            var progress = new InlineProgress<ByteProgress>(bytes => dispatcher.TryEnqueue(() =>
                            {
                                if (!running || asking || token.IsCancellationRequested) return;
                                meter.IsIndeterminate = bytes.Total <= 0;
                                if (bytes.Total > 0) meter.Value = 100.0 * bytes.Done / bytes.Total;
                            }));
                            var plan = repair.PlanAsync(viewer, game, progress, token).GetAwaiter().GetResult();
                            if (plan is null) return (Result: (RepairResult?)null, Message: "Repair can't check the latest game update yet. Try again later.");
                            if ((plan.Count > 0 || plan.QueuePending) && !Confirm(plan))
                                return (Result: (RepairResult?)null, Message: "Repair was cancelled before any files were changed.");
                            token.ThrowIfCancellationRequested();
                            EnsureGameClosed();
                            var installRoot = Directory.GetParent(Path.TrimEndingDirectorySeparator(viewer))?.Parent?.FullName
                                ?? Path.GetPathRoot(Path.GetFullPath(viewer))!;
                            return (Result: (RepairResult?)repair.ApplyAsync(plan, viewer, game, installRoot, progress, token).GetAwaiter().GetResult(),
                                Message: "");
                        }
                        finally
                        {
                            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                Log.Warning(ex, "Couldn't remove repair staging folder");
                            }
                        }
                    }), token);
                status.Text = result.Result is { } repaired
                    ? repaired.FilesReplaced > 0 || repaired.OtherFixes > 0 ? "Repair finished." : "Repair found no issues."
                    : result.Message;
                if (result.Result is { } changes)
                    details.Text = string.Join(Environment.NewLine, changes.Replaced
                        .SelectMany(product => new[] { product.Product }.Concat(product.Files)).Concat(changes.Fixes));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                status.Text = Volatile.Read(ref changed) != 0
                    ? "Repair stopped. Some files or fixes may already have been applied. Run repair again to finish."
                    : "Repair stopped before any files were changed.";
            }
            catch (RepairBlockedException ex) { status.Text = ex.Message; }
            catch (Exception ex)
            {
                Log.Error(ex, "Repair failed");
                status.Text = "Repair didn't finish. Run repair again to complete it.";
            }
            finally
            {
                running = false;
                meter.Visibility = Visibility.Collapsed;
                dialog.PrimaryButtonText = "";
                dialog.CloseButtonText = "Close";
            }
        }

        dialog.Opened += Run;
        try { await dialog.ShowAsync(); }
        finally { if (running) stop.Cancel(); }
    }

    private static void EnsureGameClosed()
    {
        if (PolUpdates.GameRunning()) throw new RepairBlockedException("Close FINAL FANTASY XI before running repair.");
        if (PolUpdates.ViewerRunning()) throw new RepairBlockedException("Close PlayOnline Viewer before running repair.");
    }

    private sealed class RepairBlockedException(string message) : Exception(message);
}

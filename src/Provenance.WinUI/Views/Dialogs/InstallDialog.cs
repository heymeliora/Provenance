using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common;
using Provenance.Common.Game;
using Provenance.Common.Install;
using Provenance.Common.Mirror;
using Provenance.Common.Patcher;
using Provenance.Common.PolFormat;
using Provenance.Common.Progress;
using Provenance.Common.Security;
using Provenance.Common.Settings;
using Serilog;

namespace Provenance.WinUI.Views.Dialogs;

internal static class InstallDialog
{
    internal static async Task ShowAsync(XamlRoot root, SettingsService settings, CancellationToken windowClosing)
    {
        PolRegion[] regions = [PolRegion.UnitedStates, PolRegion.Europe, PolRegion.Japan];
        regions = regions.Where(r => GameInstaller.CanInstall(r) && PolPaths.Supported(r)).ToArray();
        var region = new ComboBox
        {
            Header = "Region",
            ItemsSource = regions.Select(r => r switch
            {
                PolRegion.UnitedStates => "North America",
                PolRegion.Europe => "Europe",
                _ => "Japan",
            }).ToArray(),
            SelectedIndex = settings.DetectedRegion is { } detected ? Math.Max(0, Array.IndexOf(regions, detected)) : 0,
        };
        var install = new TextBox { Header = "Installation folder", Text = Path.Combine(AppPaths.ProgramFilesX86, "PlayOnline") };
        var download = new TextBox { Header = "Download folder", Text = AppPaths.ProgramData };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var meter = new ProgressBar { Visibility = Visibility.Collapsed };
        var form = new StackPanel { Spacing = 8 };
        foreach (var element in new UIElement[] { region, install, download, status, meter })
            form.Children.Add(element);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Install FINAL FANTASY XI",
            Content = form,
            PrimaryButtonText = "Install",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        CancellationTokenSource? operation = null;
        bool finished = false;

        void Report(string text, double fraction = -1)
        {
            status.Text = text;
            meter.IsIndeterminate = fraction < 0;
            if (fraction >= 0) meter.Value = 100 * Math.Clamp(fraction, 0, 1);
        }

        dialog.Closing += (_, args) =>
        {
            if (operation is null) return;
            args.Cancel = true;
            operation.Cancel();
            Report("Stopping after the current installation step");
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (operation is not null || finished || region.SelectedIndex < 0) return;
            using var stop = operation = CancellationTokenSource.CreateLinkedTokenSource(windowClosing);
            var token = stop.Token;
            var selected = regions[region.SelectedIndex];
            try
            {
                if (!Path.IsPathFullyQualified(install.Text.Trim()) || !Path.IsPathFullyQualified(download.Text.Trim()))
                {
                    status.Text = "Enter full paths for the installation and download folders.";
                    return;
                }
                var target = Path.GetFullPath(install.Text.Trim());
                var cache = Path.GetFullPath(download.Text.Trim());
                if (!PathSafety.OnLocalFixedDrive(cache) || !PathSafety.OnLocalFixedDrive(target))
                {
                    status.Text = "Choose folders on a local fixed drive.";
                    return;
                }
                region.IsEnabled = install.IsEnabled = download.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
                dialog.CloseButtonText = "Stop";
                meter.Visibility = Visibility.Visible;
                Report("Checking installation folders");
                var progress = new Progress<InstallProgress>(p =>
                {
                    if (operation == stop && !token.IsCancellationRequested) Report(p.Detail, p.Fraction);
                });
                var warnings = await Task.Run(() =>
                {
                    KeepAwake.Hold();
                    try { return Install(selected, target, cache, progress, token); }
                    finally { KeepAwake.Release(); }
                }, token);
                settings.RedetectRegion();
                finished = true;
                status.Text = string.Join(Environment.NewLine, new[] { "Installation finished." }.Concat(warnings));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                status.Text = "Installation stopped. The download can be resumed.";
            }
            catch (Exception ex)
            {
                Log.Error(ex, "FINAL FANTASY XI installation failed");
                status.Text = Shown.Is(ex) ? ex.Message : "Installation didn't finish. Try again or check the logs.";
            }
            finally
            {
                operation = null;
                meter.Visibility = Visibility.Collapsed;
                region.IsEnabled = install.IsEnabled = download.IsEnabled = dialog.IsPrimaryButtonEnabled = !finished;
                dialog.CloseButtonText = finished ? "Close" : "Cancel";
                if (finished) dialog.PrimaryButtonText = "";
            }
        };
        try { await dialog.ShowAsync(); }
        finally { operation?.Cancel(); }
    }

    private static IReadOnlyList<string> Install(PolRegion region, string target, string cache,
        IProgress<InstallProgress> progress, CancellationToken token)
    {
        CheckReady();
        if (InstallFolderCheck.OtherVersionIn(target, region, PolPaths.TryGetInstallFolder) is { } clash)
            throw Shown.Mark(new InvalidOperationException(clash));

        var parts = GameInstaller.PartsFor(region);
        var names = parts.SelectMany(p => new[] { p.FileName, p.FileName + ".part" }).Concat(new[] { "unpacked", "logs", "mirror" }).ToArray();
        using var work = InstallWorkFolder.HoldWorkFolder(cache, names, PathSafety.AdminOnlyProblem)
            ?? throw Shown.Mark(new IOException("Provenance couldn't create a protected download folder."));
        var installer = new GameInstaller();
        void Say(string text, double fraction = -1) => progress.Report(new InstallProgress("Installing", text, fraction, 0, 0));
        using var gate = GameFilesLock.Lock(GameFilesLock.Job.Install, token, new InlineProgress<PatchProgress>(p => Say(p.Text)));
        CheckReady();
        var staging = Path.Combine(work.Path, "mirror");
        var mirror = new InstallFromMirror(MirrorClient.Shared, MirrorLayout.RegionFolder(region));
        string? staged;
        try
        {
            staged = mirror.StageAsync(staging, target, progress, token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or MirrorUnusableException
                                   || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            Log.Information("Installing from Square Enix instead of the Provenance mirror: {Reason}", ex.Message);
            staged = null;
        }
        if (staged is not null)
        {
            CheckReady();
            var installed = installer.RunInstallAsync(staged, target, Path.Combine(work.Path, "logs"), region, progress, token, payloadInPlace: true)
                .GetAwaiter().GetResult().ToList();
            FfxiSettings.WriteFirstStartSettings(region);
            mirror.WriteVersions();
            InstallParts.RemoveDir(staged);
            InstallParts.RemoveParts(work.Path, region);
            if (mirror.Staged.Any(product => !product.Current))
                installed.Add("PlayOnline and the game finish updating the first time you log in and press Play.");
            return installed;
        }

        if (Directory.Exists(staging)) InstallParts.RemoveDir(staging);
        var unpacked = Path.Combine(work.Path, "unpacked");
        var root = installer.DownloadAndExtractAsync(region, work.Path, unpacked, new DownloadSteps
        {
            Downloading = () => Say("Downloading the installer"),
            Unpacking = () => Say("Unpacking the installer"),
            Part = part => new InlineProgress<long>(bytes =>
                Say($"Downloading part {part.Index + 1} of {part.Count}", (double)(part.DoneBefore + bytes) / part.Total)),
        }, token).GetAwaiter().GetResult();

        CheckReady();
        var warnings = installer.RunInstallAsync(root, target, Path.Combine(work.Path, "logs"), region, progress, token)
            .GetAwaiter().GetResult();
        FfxiSettings.WriteFirstStartSettings(region);
        InstallParts.RemoveParts(work.Path, region);
        return warnings;
    }

    private static void CheckReady()
    {
        if (PolUpdates.GameRunning() || PolUpdates.ViewerRunning())
            throw Shown.Mark(new InvalidOperationException("Close PlayOnline and FINAL FANTASY XI before installing."));
    }
}

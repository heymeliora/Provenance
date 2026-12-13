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
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Provenance.WinUI.Views.Dialogs;

internal static class InstallDialog
{
    internal static async Task ShowAsync(XamlRoot root, SettingsService settings, CancellationToken windowClosing)
    {
        PolRegion[] regions = [PolRegion.UnitedStates, PolRegion.Europe, PolRegion.Japan];
        regions = regions.Where(r => GameInstaller.CanInstall(r) && PolPaths.Supported(r)).ToArray();
        if (regions.Length == 0)
        {
            await MessageDialog.ShowNoticeAsync(root, "Install FINAL FANTASY XI", "There isn't a supported FINAL FANTASY XI region available to install on this version of Windows.");
            return;
        }
        var knownRegion = settings.DetectedRegion;
        var autoRegion = PolLocale.FromWindows();
        if (!regions.Contains(autoRegion)) autoRegion = regions[0];
        var selectedRegion = knownRegion is { } known && regions.Contains(known) ? known : autoRegion;
        var region = new ComboBox
        {
            Header = "Region",
            ItemsSource = regions.Select(r => r switch
            {
                PolRegion.UnitedStates => "North America",
                PolRegion.Europe => "Europe",
                _ => "Japan",
            }).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(regions, selectedRegion)),
            IsEnabled = knownRegion is null || !regions.Contains(knownRegion.Value),
        };
        var install = new TextBox { Header = "Installation folder", Text = Path.Combine(AppPaths.ProgramFilesX86, "PlayOnline") };
        var download = new TextBox
        {
            Header = "Download folder",
            Text = Path.Combine(AppPaths.LocalAppData, "Provenance.WinUI", "downloads"),
        };
        var installBrowse = new Button { Content = "Browse for installation folder" };
        var downloadBrowse = new Button { Content = "Browse for download folder" };
        var total = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var gameFolder = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var freeSpace = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var slideshow = new ZoneSlideshow { Height = 224, Visibility = Visibility.Collapsed };
        var meter = new ProgressBar { Visibility = Visibility.Collapsed };
        var transfer = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
        var timeLeft = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
        var transferRate = new TransferRate(TimeSpan.FromSeconds(5));
        var remaining = new TimeLeft();
        var transferTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        long progressDone = 0;
        var progressStep = (Stage: "", Total: 0L, Product: (GameProduct?)null);
        bool isDownload = false;
        var form = new StackPanel { Spacing = 8 };
        form.Children.Add(new TextBlock { Text = "This downloads the official game and installs it the way Square Enix's installer does.", TextWrapping = TextWrapping.Wrap });
        foreach (var element in new UIElement[] { region, install, installBrowse, gameFolder, download, downloadBrowse, total, freeSpace, slideshow, status, meter, transfer, timeLeft })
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
        bool enoughSpace = true;

        void CheckSpace()
        {
            if (region.SelectedIndex < 0 || region.SelectedIndex >= regions.Length)
            {
                total.Text = "Choose an install region to check the download size.";
                freeSpace.Text = "The install can't start until a supported region is selected.";
                enoughSpace = false;
                dialog.IsPrimaryButtonEnabled = false;
                return;
            }
            gameFolder.Text = string.IsNullOrWhiteSpace(install.Text) ? ""
                : $"The game will be installed in {Path.Combine(install.Text.Trim(), "SquareEnix")}.";
            total.Text = $"The download is about {ByteText.Gb(GameInstaller.TotalBytes(regions[region.SelectedIndex]))}.";
            var installPath = install.Text.Trim();
            var downloadPath = download.Text.Trim();
            enoughSpace = false;
            if (!Path.IsPathFullyQualified(installPath) || !Path.IsPathFullyQualified(downloadPath))
            {
                freeSpace.Text = "Choose full folder paths, such as C:\\Program Files (x86)\\PlayOnline.";
                dialog.IsPrimaryButtonEnabled = false;
                return;
            }
            try
            {
                if (!PathSafety.OnLocalFixedDrive(downloadPath))
                {
                    freeSpace.Text = "The download folder has to be on a fixed drive in this PC.";
                    dialog.IsPrimaryButtonEnabled = false;
                    return;
                }
                var installRoot = Path.GetPathRoot(Path.GetFullPath(installPath))!;
                var downloadRoot = Path.GetPathRoot(Path.GetFullPath(downloadPath))!;
                if (installRoot.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    enoughSpace = true;
                    freeSpace.Text = "Provenance can't check the free space on a network folder.";
                }
                else
                {
                    var gameDrive = new DriveInfo(installRoot);
                    var split = !downloadRoot.StartsWith(@"\\", StringComparison.Ordinal)
                        && !string.Equals(downloadRoot, installRoot, StringComparison.OrdinalIgnoreCase);
                    if (!split)
                    {
                        enoughSpace = gameDrive.AvailableFreeSpace >= GameInstaller.RequiredFreeBytes;
                        freeSpace.Text = $"There's {ByteText.Gb(gameDrive.AvailableFreeSpace)} free on {installRoot}, and the install needs about {ByteText.Gb(GameInstaller.RequiredFreeBytes, 0)}.";
                    }
                    else
                    {
                        const long gameDriveBytes = 16_500_000_000;
                        const long downloadDriveBytes = 15_500_000_000;
                        var downloadFree = new DriveInfo(downloadRoot).AvailableFreeSpace;
                        enoughSpace = gameDrive.AvailableFreeSpace >= gameDriveBytes && downloadFree >= downloadDriveBytes;
                        freeSpace.Text = $"There's {ByteText.Gb(gameDrive.AvailableFreeSpace)} free on {installRoot} for the game, which needs about {ByteText.Gb(gameDriveBytes)}. " +
                                         $"There's {ByteText.Gb(downloadFree)} free on {downloadRoot} for the download, which needs about {ByteText.Gb(downloadDriveBytes)}.";
                    }
                }
            }
            catch
            {
                freeSpace.Text = "Provenance can't read how much space is free on that drive.";
            }
            dialog.IsPrimaryButtonEnabled = enoughSpace;
        }

        region.SelectionChanged += (_, _) => { if (region.SelectedIndex >= 0) CheckSpace(); };
        install.TextChanged += (_, _) => CheckSpace();
        download.TextChanged += (_, _) => CheckSpace();
        installBrowse.Click += async (_, _) => await PickFolderAsync(install);
        downloadBrowse.Click += async (_, _) => await PickFolderAsync(download);

        void ClearTransfer()
        {
            transferRate.Reset();
            remaining.Clear();
            transfer.Text = timeLeft.Text = "";
        }

        void UpdateTransfer()
        {
            var now = Environment.TickCount64;
            if (isDownload) transferRate.Add(now, progressDone);
            remaining.Add(now, progressDone, progressStep.Total);
            transfer.Text = isDownload && progressStep.Total > 0
                ? TransferRate.BarText(progressDone, progressStep.Total, transferRate.BytesPerSecond) : "";
            timeLeft.Text = remaining.Text;
        }

        void Report(InstallProgress progress)
        {
            status.Text = progress.Detail;
            meter.IsIndeterminate = progress.Fraction < 0;
            if (progress.Fraction >= 0) meter.Value = 100 * Math.Clamp(progress.Fraction, 0, 1);
            var nextStep = (progress.Stage, progress.TotalBytes, progress.Product);
            if (progress.Fraction < 0 || progress.TotalBytes <= 0)
            {
                transferTimer.Stop();
                ClearTransfer();
                return;
            }
            if (progressStep != nextStep || isDownload != progress.Download)
            {
                transferRate.Reset();
                remaining.Reset();
            }
            progressStep = nextStep;
            isDownload = progress.Download;
            progressDone = progress.DoneBytes;
            UpdateTransfer();
            if (progress.Download && !transferTimer.IsEnabled) transferTimer.Start();
            if (!progress.Download) transferTimer.Stop();
        }
        transferTimer.Tick += (_, _) => UpdateTransfer();

        dialog.Closing += (_, args) =>
        {
            if (operation is null) return;
            args.Cancel = true;
            operation.Cancel();
            status.Text = "Stopping after the current installation step";
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (operation is not null || finished || region.SelectedIndex < 0 || !enoughSpace) return;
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
                if (!PathSafety.OnLocalFixedDrive(cache))
                {
                    status.Text = "The download folder has to be on a fixed drive in this PC.";
                    return;
                }
                region.IsEnabled = install.IsEnabled = download.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
                dialog.CloseButtonText = "Stop";
                slideshow.Visibility = Visibility.Visible;
                slideshow.StartCycling();
                meter.Visibility = Visibility.Visible;
                status.Text = "Checking installation folders";
                var progress = new Progress<InstallProgress>(p =>
                {
                    if (operation == stop && !token.IsCancellationRequested) Report(p);
                });
                var warnings = await Task.Run(() =>
                {
                    KeepAwake.Hold();
                    try { return Install(selected, target, cache, progress, token); }
                    finally { KeepAwake.Release(); }
                }, token);
                settings.RedetectRegion();
                settings.SaveChange(PolOptions.NewInstall);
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
                transferTimer.Stop();
                ClearTransfer();
                meter.Visibility = Visibility.Collapsed;
                slideshow.Visibility = Visibility.Collapsed;
                slideshow.StopCycling();
                region.IsEnabled = install.IsEnabled = download.IsEnabled = !finished;
                dialog.IsPrimaryButtonEnabled = !finished && enoughSpace;
                dialog.CloseButtonText = finished ? "Close" : "Cancel";
                if (finished) dialog.PrimaryButtonText = "";
            }
        };
        CheckSpace();
        try { await dialog.ShowAsync(); }
        finally { operation?.Cancel(); }
    }

    private static async Task PickFolderAsync(TextBox target)
    {
        if (App.ActiveWindow is not { } window) return;
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder, CommitButtonText = "Choose folder" };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        if (await picker.PickSingleFolderAsync() is { } folder) target.Text = folder.Path;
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

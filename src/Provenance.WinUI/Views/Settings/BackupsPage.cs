using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Game;
using Provenance.Common.Install;
using Provenance.Common.Patcher;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Services;
using Serilog;
using Windows.Storage.Pickers;

namespace Provenance.WinUI.Views.Settings;

internal sealed class BackupsPage : UserControl
{
    private readonly SettingsService _settings;
    private readonly Func<bool> _loggedIn;
    private readonly Func<bool> _multiRunning;
    private readonly ToggleSwitch _automatic = new() { Header = "Back up game settings before starting the game" };
    private readonly TextBox _folder = new() { Header = "Backup folder" };
    private readonly Button _openFolder = new() { Content = "Open folder" };
    private readonly Button _backup = new() { Content = "Back up now" };
    private readonly Button _restore = new() { Content = "Restore selected backup" };
    private readonly Button _restoreFile = new() { Content = "Restore from file…" };
    private readonly Button _refresh = new() { Content = "Refresh" };
    private readonly ListView _list = new() { DisplayMemberPath = "Label", Height = 220 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private bool _busy;
    private int _load;

    internal BackupsPage(SettingsService settings, Func<bool> loggedIn, Func<bool> multiRunning)
    {
        _settings = settings;
        _loggedIn = loggedIn;
        _multiRunning = multiRunning;
        AutomationProperties.SetName(_list, "Game settings backups");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_backup);
        actions.Children.Add(_restore);
        actions.Children.Add(_restoreFile);
        actions.Children.Add(_refresh);
        var layout = new StackPanel { Spacing = 12, Padding = new Thickness(20) };
        layout.Children.Add(new TextBlock { Text = "Backups", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] });
        layout.Children.Add(new TextBlock { Text = "Back up character settings and macros, then restore them later. Restoring replaces the saved files for characters included in that backup.", TextWrapping = TextWrapping.Wrap });
        layout.Children.Add(_automatic);
        layout.Children.Add(_folder);
        layout.Children.Add(_openFolder);
        layout.Children.Add(new TextBlock { Text = "Available backups" });
        layout.Children.Add(_list);
        layout.Children.Add(actions);
        layout.Children.Add(_status);
        Content = new ScrollViewer { Content = layout };

        _automatic.IsOn = settings.Current.BackupGameSettings;
        _folder.Text = settings.Current.BackupFolder;
        _automatic.Toggled += (_, _) => settings.SaveChange(s => s.BackupGameSettings = _automatic.IsOn);
        _folder.LostFocus += (_, _) => SaveFolder();
        _folder.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; SaveFolder(); } };
        _openFolder.Click += (_, _) => OpenFolder();
        _backup.Click += async (_, _) => await BackUpAsync();
        _restore.Click += async (_, _) => await RestoreAsync();
        _restoreFile.Click += async (_, _) => await PickAndRestoreAsync();
        _refresh.Click += async (_, _) => await ReloadAsync();
        _list.SelectionChanged += (_, _) => RefreshActions();
        Loaded += async (_, _) => await ReloadAsync();
        RefreshActions();
    }

    private string Folder => GameSettingsBackup.FolderOrDefault(_settings.Current.BackupFolder);

    private void SaveFolder()
    {
        var chosen = _folder.Text.Trim();
        if (chosen.Length > 0 && !Path.IsPathFullyQualified(chosen))
        {
            _status.Text = @"Enter the full path of a folder, such as D:\FFXI backups.";
            return;
        }
        _status.Text = "";
        _settings.SaveChange(s => s.BackupFolder = chosen);
        _ = ReloadAsync();
    }

    private void OpenFolder()
    {
        try
        {
            using (GameSettingsBackup.HoldFolder(Folder) ?? throw new BackupFolderLinkedException(Folder)) { }
            Explorer.ShowFolder(Folder);
        }
        catch (BackupFolderLinkedException) { _status.Text = "The backup folder points through a link. Choose a different folder."; }
        catch (Exception ex) { Log.Warning(ex, "Couldn't open game backup folder {Folder}", Folder); _status.Text = "Windows couldn't open the backup folder."; }
    }

    private async Task ReloadAsync()
    {
        var mine = ++_load;
        var selected = (_list.SelectedItem as BackupRow)?.Info.Path;
        try
        {
            var backups = await Task.Run(() => GameSettingsBackup.List(Folder));
            if (mine != _load) return;
            _list.ItemsSource = backups.Select(info => new BackupRow(info)).ToArray();
            if (selected is not null) _list.SelectedItem = (_list.ItemsSource as BackupRow[])?.FirstOrDefault(row => row.Info.Path == selected);
            if (backups.Count == 0) _status.Text = "There aren't any backups in this folder yet.";
            RefreshActions();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't list game settings backups");
            _status.Text = "Windows couldn't list the backups in that folder.";
        }
    }

    private string? RestoreBlocked() => PolUpdates.GameRunning() ? "FINAL FANTASY XI is running. Close the game before restoring a backup."
        : _loggedIn() ? "Log out of PlayOnline before restoring a backup."
        : _multiRunning() ? "Wait for Provenance to finish starting your accounts before restoring a backup."
        : null;

    private BackupSources? Sources() => _settings.DetectedRegion is { } region
        ? GameBackupPolicy.SourcesFor(_settings.Current, region, null)
        : null;

    private void RefreshActions()
    {
        var blocked = RestoreBlocked();
        _backup.IsEnabled = !_busy && !_multiRunning();
        _restore.IsEnabled = !_busy && blocked is null && _list.SelectedItem is BackupRow;
        _restoreFile.IsEnabled = !_busy && blocked is null;
        _openFolder.IsEnabled = !_busy;
        _refresh.IsEnabled = !_busy;
    }

    private async Task BackUpAsync()
    {
        if (_busy) return;
        if (_multiRunning()) { _status.Text = "Wait for Provenance to finish starting your accounts."; return; }
        if (Sources() is not { } sources) { _status.Text = "FINAL FANTASY XI isn't installed on this PC, so there is nothing to back up."; return; }
        _busy = true;
        RefreshActions();
        _status.Text = GameBackupPolicy.WorkingText;
        try
        {
            var result = await Task.Run(() => GameBackupPolicy.BackUpNow(sources, Folder));
            _status.Text = result.Text;
            await ReloadAsync();
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't back up game settings"); _status.Text = "Windows couldn't back up the game settings."; }
        finally { _busy = false; RefreshActions(); }
    }

    private async Task RestoreAsync()
    {
        if (_busy || (_list.SelectedItem as BackupRow)?.Info is not { } info) return;
        await RestoreFileAsync(info.Path);
    }

    private async Task PickAndRestoreAsync()
    {
        if (_busy || RestoreBlocked() is not null || App.ActiveWindow is not { } window) return;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".zip");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        var file = await picker.PickSingleFileAsync();
        if (file is not null) await RestoreFileAsync(file.Path);
    }

    private async Task RestoreFileAsync(string path)
    {
        if (_busy) return;
        if (RestoreBlocked() is { } blocked) { _status.Text = blocked; RefreshActions(); return; }
        if (Sources() is not { } sources) { _status.Text = "FINAL FANTASY XI isn't installed on this PC, so there is nowhere to restore the backup."; return; }
        BackupInfo checkedInfo;
        try { checkedInfo = await Task.Run(() => GameSettingsBackup.Check(path)); }
        catch (Exception ex)
        {
            Log.Warning(ex, "Game settings backup can't be restored: {Backup}", path);
            _status.Text = ex is NotABackupException ? GameBackupPolicy.NotOursText : "That backup is no longer available or can't be restored.";
            await ReloadAsync();
            return;
        }
        if (!await MessageDialog.ConfirmAsync(XamlRoot, "Restore game settings",
            $"Restore the backup made on {GameBackupPolicy.When(checkedInfo)}? Characters in this backup will get their saved settings and macros back. Provenance will back up the current settings first.", "Restore", safeDefault: true)) return;
        if (RestoreBlocked() is { } nowBlocked) { _status.Text = nowBlocked; return; }
        _busy = true;
        RefreshActions();
        _status.Text = "Restoring game settings...";
        try
        {
            var result = await Task.Run(() => GameBackupPolicy.Restore(path, checkedInfo, sources, Folder, RestoreBlocked));
            _status.Text = result.Text;
            if (result.Done) await MessageDialog.ShowNoticeAsync(XamlRoot, "Restore game settings", result.Text);
            else await MessageDialog.ShowNoticeAsync(XamlRoot, "Couldn't restore the backup", result.Text);
            await ReloadAsync();
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't restore game settings"); _status.Text = "Windows couldn't restore that game settings backup."; }
        finally { _busy = false; RefreshActions(); }
    }

    private sealed record BackupRow(BackupInfo Info)
    {
        public string Label => $"{GameBackupPolicy.When(Info)} · {Info.Characters} {(Info.Characters == 1 ? "character" : "characters")} · {Info.Files} files";
    }
}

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
using WinRT.Interop;
using Provenance.WinUI.Controls;

namespace Provenance.WinUI.Views.Settings;

internal sealed class BackupsPage : UserControl
{
    private readonly SettingsService _settings;
    private readonly Func<bool> _loggedIn;
    private readonly Func<bool> _multiRunning;
    private readonly ToggleSwitch _automatic = new() { Header = "Back up game settings before starting the game" };
    private readonly TextBox _folder = new() { Header = "Backup folder" };
    private readonly Button _openFolder = new() { Content = "Open folder" };
    private readonly Button _chooseFolder = new() { Content = "Choose folder…" };
    private readonly AppBarButton _backup = new() { Label = "Back up now", Icon = new SymbolIcon(Symbol.Save) };
    private readonly AppBarButton _restore = new() { Label = "Restore selected", Icon = new SymbolIcon(Symbol.Undo) };
    private readonly AppBarButton _restoreFile = new() { Label = "Restore from file", Icon = new SymbolIcon(Symbol.OpenLocal) };
    private readonly AppBarButton _refresh = new() { Label = "Refresh", Icon = new SymbolIcon(Symbol.Refresh) };
    private readonly ListView _list = new() { DisplayMemberPath = "Label", Height = 280 };
    private readonly TextBlock _emptyBackups = new() { Text = "No backups yet. Choose Back up now to create your first copy of the game settings.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 440, Padding = new Thickness(24), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private bool _busy;
    private int _load;

    internal BackupsPage(SettingsService settings, Func<bool> loggedIn, Func<bool> multiRunning)
    {
        _settings = settings;
        _loggedIn = loggedIn;
        _multiRunning = multiRunning;
        AutomationProperties.SetName(_list, "Game settings backups");
        var preferences = new StackPanel { Spacing = 12 };
        preferences.Children.Add(new TextBlock { Text = "Backup settings", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        preferences.Children.Add(new TextBlock { Text = "Choose where Provenance stores copies of your character settings and macros.", TextWrapping = TextWrapping.Wrap });
        preferences.Children.Add(_automatic);
        preferences.Children.Add(_folder);
        var folderActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        folderActions.Children.Add(_chooseFolder);
        folderActions.Children.Add(_openFolder);
        preferences.Children.Add(folderActions);

        var library = new StackPanel { Spacing = 8 };
        library.Children.Add(new TextBlock { Text = "Available backups", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        var backupListHost = new Grid { Height = 280 };
        backupListHost.Children.Add(_list);
        backupListHost.Children.Add(_emptyBackups);
        library.Children.Add(backupListHost);
        var actions = new CommandBar { IsDynamicOverflowEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        actions.PrimaryCommands.Add(_backup);
        actions.PrimaryCommands.Add(_restore);
        actions.PrimaryCommands.Add(_restoreFile);
        actions.PrimaryCommands.Add(_refresh);
        library.Children.Add(actions);
        library.Children.Add(_status);

        var layout = new Grid { Padding = new Thickness(16), ColumnSpacing = 16, RowSpacing = 16, MaxWidth = 1120, HorizontalAlignment = HorizontalAlignment.Center };
        var preferencesCard = FluentSurface.Card(preferences);
        var libraryCard = FluentSurface.Card(library);
        layout.Children.Add(preferencesCard);
        layout.Children.Add(libraryCard);
        bool? wideLayout = null;
        void SetLayout(double width)
        {
            var wide = width >= 920;
            if (wideLayout == wide) return;
            wideLayout = wide;
            layout.ColumnDefinitions.Clear();
            layout.RowDefinitions.Clear();
            if (wide)
            {
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(preferencesCard, 0);
                Grid.SetRow(preferencesCard, 0);
                Grid.SetColumn(libraryCard, 1);
                Grid.SetRow(libraryCard, 0);
            }
            else
            {
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(preferencesCard, 0);
                Grid.SetRow(preferencesCard, 0);
                Grid.SetColumn(libraryCard, 0);
                Grid.SetRow(libraryCard, 1);
            }
        }
        layout.SizeChanged += (_, args) => SetLayout(args.NewSize.Width);
        SetLayout(ActualWidth);
        Content = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        _automatic.IsOn = settings.Current.BackupGameSettings;
        _folder.Text = settings.Current.BackupFolder;
        _automatic.Toggled += (_, _) => settings.SaveChange(s => s.BackupGameSettings = _automatic.IsOn);
        _folder.LostFocus += (_, _) => SaveFolder();
        _chooseFolder.Click += async (_, _) => await PickFolderAsync();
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

    internal void RefreshPage() => _ = ReloadAsync();

    private async Task PickFolderAsync()
    {
        if (App.ActiveWindow is not { } window) return;
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        if (await picker.PickSingleFolderAsync() is { } folder)
        {
            _folder.Text = folder.Path;
            SaveFolder();
        }
    }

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
            _emptyBackups.Visibility = backups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (backups.Count == 0) _status.Text = "";
            RefreshActions();
        }
        catch (Exception ex)
        {
            _emptyBackups.Visibility = Visibility.Collapsed;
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

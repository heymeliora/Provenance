using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Provenance.Common.Credentials;
using Provenance.Common.Game;
using Provenance.Common.Game.ThirdParty;
using Provenance.Common.Hook;
using Provenance.Common.Login;
using Provenance.Common.Otp;
using Provenance.Common.Patcher;
using Provenance.Common.PolFormat;
using Provenance.Common.Install;
using Provenance.Common.Progress;
using Provenance.Common.Settings;
using Provenance.Common.Social;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Services;
using Provenance.WinUI.Views.Social;
using Serilog;

namespace Provenance.WinUI.Views.Main;

internal sealed class PlayOnlinePanel : StackPanel
{
    private static readonly PolStatus[] StatusChoices = [PolStatus.Online, PolStatus.Away, PolStatus.AppearOffline];
    private readonly SettingsService _settings;
    private readonly ICredentialService _credentials;
    private readonly PolSession _session;
    private readonly GameLaunch _launch;
    private readonly SocialEnrichment _enrichment;
    private readonly RefusedPasswords _refused;
    private readonly ListView _friendList = new() { MinHeight = 160, MaxHeight = 300 };
    private readonly Button _login = new() { Content = "Log in to PlayOnline" };
    private readonly Button _play = new() { Content = "Play FINAL FANTASY XI" };
    private readonly Button _startAll = new() { Content = "Start all accounts" };
    private readonly Button _handles = new() { Content = "Handle List" };
    private readonly Button _manageAccounts = new() { Content = "Manage accounts" };
    private readonly Button _logout = new() { Content = "Log out" };
    private readonly Button _cancel = new() { Content = "Cancel", IsEnabled = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _accountNotice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _identity = new() { TextWrapping = TextWrapping.Wrap, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _sessionStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly PersonPicture _myPicture = new() { Width = 40, Height = 40 };
    private readonly InfoBar _playNotice = new() { Severity = InfoBarSeverity.Warning, IsClosable = false, IsOpen = false };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true };
    private readonly TextBlock _elapsed = new();
    private readonly DispatcherTimer _elapsedTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CheckBox _useOtp = new() { Content = "This account uses a one-time password" };
    private readonly ComboBox _presence = new() { Header = "Your status", ItemsSource = StatusChoices.Select(PolStatusText.Label).ToArray() };
    private readonly Button _editProfile = new() { Content = "Edit profile" };
    private readonly Button _picture = new() { Content = "Change profile picture" };
    private readonly Button _switchHandle = new() { Content = "Switch handle" };
    private readonly TextBlock _socialStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _friendsSection = new() { Spacing = 8 };
    private Border? _friendsCard;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ToggleSwitch _autoLogin = new() { Header = "Log in automatically" };
    private readonly ToggleSwitch _startGame = new() { Header = "Start game immediately" };
    private CancellationTokenSource? _operation;
    private CancellationTokenSource? _multi;
    private bool _closed;
    private bool _playing;
    private bool _loggingIn;
    private (int Pid, PolStatus Status, DateTime Until)? _pendingPresence;
    private DateTime _presenceRequestedAt;
    private string? _handleToken;
    private DateTime _handleStartedAt;
    private DateTime? _handleTakenAt;
    private bool _checkingAccount;
    private PolSocialSnapshot? _checkSnapshot;
    private bool _canPlay = true;
    private string? _sessionAccountId;
    private DateTime _operationStarted;

    internal event Action? CloseRequested;
    internal event Action? GameStarted;
    internal event Action? GameReturned;
    internal event Action? ManageAccountsRequested;
    internal event Action? StateChanged;
    internal event Action? AccountIdentityChanged;
    internal event Action<string>? StatusChanged;
    internal event Action<int?, string?, PolSocialSnapshot?>? SocialChanged;
    internal bool CanChangeAccounts => _multi is null && _operation is null && _session.Pid is null;
    internal bool IsLoggedIn => _session.Pid is not null;
    internal bool CanRunPrimaryAction => _multi is null && _operation is null && !_closed
        && (_session.Pid is null ? _settings.Current.Profiles.Count > 0 : _canPlay && !GameRunning);
    internal bool CanStartAllAccounts => _startAll.IsEnabled;
    internal string PrimaryActionText => _session.Pid is null ? "Log in to PlayOnline" : "Play FINAL FANTASY XI";
    internal bool PolInUse => _session.Pid is not null || _operation is not null;
    internal string? LargeAddressAwareBlocked => PolInUse ? LargeAddressAwareSwitch.LoggedInText
        : _multi is not null ? LargeAddressAwareSwitch.MultiRunText : null;
    internal IDisposable HoldPrestarts() => _session.Prestarter.HoldPrestarts();
    internal void StartEarly(bool loginComing) => _session.Prestarter.StartEarly(loginComing);
    internal int? CurrentPid => _session.Pid;
    internal bool IsMultiRunning => _multi is not null;
    internal bool IsLoggingIn => _loggingIn;
    internal bool GameRunning => _playing || PolUpdates.GameRunning();
    internal bool SaveChatPassword(string token, string password) => _session.Credentials.SaveChatPassword(token, password);
    internal void DropChatPassword() => _session.Credentials.DropChatPassword();
    internal void EndOrphans() => _session.Records.EndOrphans();

    internal PlayOnlinePanel(SettingsService settings, ICredentialService credentials, SocialEnrichment enrichment)
    {
        _settings = settings;
        _credentials = credentials;
        _enrichment = enrichment;
        _sessionStatus.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        FluentSurface.Accent(_play);
        _refused = new RefusedPasswords(settings);
        _session = new PolSession(settings);
        _launch = new GameLaunch(_session, settings);
        Spacing = 8;
        var friendHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        friendHeader.Children.Add(_myPicture);
        friendHeader.Children.Add(new TextBlock { Text = "Friends", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center });
        _friendsSection.Children.Add(friendHeader);
        _friendList.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid ColumnSpacing="10" Padding="4">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="Auto" />
                        <ColumnDefinition Width="*" />
                    </Grid.ColumnDefinitions>
                    <PersonPicture DisplayName="{Binding Friend.Name}" ProfilePicture="{Binding Avatar}" Width="32" Height="32" />
                    <TextBlock Grid.Column="1" Text="{Binding Label}" TextWrapping="Wrap" VerticalAlignment="Center" />
                </Grid>
            </DataTemplate>
            """);
        var socialActions = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        var socialActionControls = new FrameworkElement[] { _presence, _editProfile, _picture, _switchHandle };
        foreach (var control in socialActionControls)
        {
            Grid.SetRow(control, 0);
            Grid.SetColumn(control, 0);
            if (control is Button button) button.HorizontalAlignment = HorizontalAlignment.Stretch;
            socialActions.Children.Add(control);
        }
        bool? socialActionsWide = null;
        void SetSocialActionsLayout(double width)
        {
            var wide = width >= 520;
            if (socialActionsWide == wide) return;
            socialActionsWide = wide;
            socialActions.ColumnDefinitions.Clear();
            socialActions.RowDefinitions.Clear();
            if (wide)
            {
                for (var i = 0; i < 2; i++) socialActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (var i = 0; i < 2; i++) socialActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(_presence, 0);
                Grid.SetRow(_presence, 0);
                Grid.SetColumn(_editProfile, 1);
                Grid.SetRow(_editProfile, 0);
                Grid.SetColumn(_picture, 0);
                Grid.SetRow(_picture, 1);
                Grid.SetColumn(_switchHandle, 1);
                Grid.SetRow(_switchHandle, 1);
            }
            else
            {
                socialActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (var i = 0; i < 4; i++) socialActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (var i = 0; i < socialActionControls.Length; i++)
                {
                    Grid.SetColumn(socialActionControls[i], 0);
                    Grid.SetRow(socialActionControls[i], i);
                }
            }
        }
        socialActions.SizeChanged += (_, args) => SetSocialActionsLayout(args.NewSize.Width);
        SetSocialActionsLayout(socialActions.ActualWidth);
        _friendsSection.Children.Add(socialActions);
        _friendsSection.Children.Add(_socialStatus);
        _friendsSection.Children.Add(_friendList);
        _friendsSection.Children.Add(_accountNotice);
        var actions = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        var launchActionButtons = new FrameworkElement[] { _login, _play, _handles, _manageAccounts, _logout, _startAll, _cancel };
        foreach (var button in launchActionButtons)
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            actions.Children.Add(button);
        }
        bool? launchActionsWide = null;
        void SetLaunchActionsLayout(double width)
        {
            var wide = width >= 540;
            if (launchActionsWide == wide) return;
            launchActionsWide = wide;
            actions.ColumnDefinitions.Clear();
            actions.RowDefinitions.Clear();
            if (wide)
            {
                for (var i = 0; i < 2; i++) actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (var i = 0; i < 4; i++) actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(_login, 0); Grid.SetRow(_login, 0);
                Grid.SetColumn(_play, 1); Grid.SetRow(_play, 0);
                Grid.SetColumn(_handles, 0); Grid.SetRow(_handles, 1);
                Grid.SetColumn(_manageAccounts, 1); Grid.SetRow(_manageAccounts, 1);
                Grid.SetColumn(_logout, 0); Grid.SetRow(_logout, 2);
                Grid.SetColumn(_startAll, 1); Grid.SetRow(_startAll, 2);
                Grid.SetColumn(_cancel, 0); Grid.SetRow(_cancel, 3); Grid.SetColumnSpan(_cancel, 2);
            }
            else
            {
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (var i = 0; i < launchActionButtons.Length; i++) actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (var i = 0; i < launchActionButtons.Length; i++)
                {
                    Grid.SetColumn(launchActionButtons[i], 0);
                    Grid.SetRow(launchActionButtons[i], i);
                    Grid.SetColumnSpan(launchActionButtons[i], 1);
                }
            }
        }
        actions.SizeChanged += (_, args) => SetLaunchActionsLayout(args.NewSize.Width);
        SetLaunchActionsLayout(actions.ActualWidth);
        var sessionPanel = new StackPanel { Spacing = 12 };
        sessionPanel.Children.Add(new TextBlock { Text = "PlayOnline", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        sessionPanel.Children.Add(_identity);
        sessionPanel.Children.Add(_sessionStatus);
        sessionPanel.Children.Add(_playNotice);
        sessionPanel.Children.Add(_useOtp);
        sessionPanel.Children.Add(actions);
        sessionPanel.Children.Add(_status);
        sessionPanel.Children.Add(_progress);
        sessionPanel.Children.Add(_elapsed);
        var layout = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        var sessionCard = FluentSurface.Card(sessionPanel);
        layout.Children.Add(sessionCard);
        _autoLogin.IsOn = settings.Current.AutoLogin;
        _startGame.IsOn = settings.Current.StartGameImmediately;
        _autoLogin.Toggled += (_, _) => settings.SaveChange(s => s.AutoLogin = _autoLogin.IsOn);
        _startGame.Toggled += (_, _) => settings.SaveChange(s => s.StartGameImmediately = _startGame.IsOn);
        _useOtp.Checked += (_, _) => SetOtp(true);
        _useOtp.Unchecked += (_, _) => SetOtp(false);
        var preferenceContent = new StackPanel { Spacing = 8 };
        preferenceContent.Children.Add(new TextBlock { Text = "Startup preferences", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        var preferences = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 32 };
        preferences.Children.Add(_autoLogin);
        preferences.Children.Add(_startGame);
        preferences.SizeChanged += (_, args) =>
        {
            var sideBySide = args.NewSize.Width >= 460;
            preferences.Orientation = sideBySide ? Orientation.Horizontal : Orientation.Vertical;
            preferences.Spacing = sideBySide ? 24 : 8;
        };
        preferenceContent.Children.Add(preferences);
        var preferencesCard = FluentSurface.Card(preferenceContent);
        _friendsCard = FluentSurface.Card(_friendsSection);
        var supportingContent = new StackPanel { Spacing = 12 };
        supportingContent.Children.Add(preferencesCard);
        supportingContent.Children.Add(_friendsCard);
        layout.Children.Add(supportingContent);
        bool? supportingLayoutWide = null;
        void SetLayout(double width)
        {
            var wide = width >= 720;
            if (supportingLayoutWide == wide) return;
            supportingLayoutWide = wide;
            layout.ColumnDefinitions.Clear();
            layout.RowDefinitions.Clear();
            if (wide)
            {
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                Grid.SetColumn(sessionCard, 0);
                Grid.SetRow(sessionCard, 0);
                Grid.SetColumn(supportingContent, 1);
                Grid.SetRow(supportingContent, 0);
            }
            else
            {
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(sessionCard, 0);
                Grid.SetRow(sessionCard, 0);
                Grid.SetColumn(supportingContent, 0);
                Grid.SetRow(supportingContent, 1);
            }
        }
        layout.SizeChanged += (_, args) => SetLayout(args.NewSize.Width);
        SetLayout(ActualWidth);
        Children.Add(layout);

        _login.Click += async (_, _) => await LoginAsync();
        _cancel.Click += (_, _) => (_multi ?? _operation)?.Cancel();
        _startAll.Click += async (_, _) => await StartAllAsync();
        _play.Click += async (_, _) => await PlayAsync();
        _handles.Click += async (_, _) => await ShowHandlesAsync();
        _manageAccounts.Click += (_, _) => ManageAccountsRequested?.Invoke();
        _presence.SelectionChanged += (_, _) => SetPresence();
        _editProfile.Click += async (_, _) => await EditProfileAsync();
        _picture.Click += async (_, _) => await ChangePictureAsync();
        _switchHandle.Click += async (_, _) => await SwitchHandleAsync();
        _logout.Click += async (_, _) => await LogoutAsync();
        _session.SnapshotUpdated += snapshot =>
        {
            if (_checkingAccount)
            {
                _checkSnapshot = snapshot;
                return;
            }
            var pid = _session.Pid;
            if (pid is null) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_closed && _session.Pid == pid) ApplySocial(pid.Value, snapshot);
            });
        };
        _enrichment.Changed += RefreshFriendList;
        _session.PidChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closed && _session.Pid is null)
            {
                _pendingPresence = null;
                _handleToken = null;
                _handleTakenAt = null;
                SocialChanged?.Invoke(null, null, null);
            }
        });
        _poll.Tick += (_, _) => { _session.Poll(); CheckSocialChanges(); };
        _elapsedTimer.Tick += (_, _) => UpdateElapsed();
        _session.SessionEnded += text =>
        {
            StatusText = text;
            Refresh();
        };
        _session.PidChanged += () => DispatcherQueue.TryEnqueue(RefreshIdentity);
        SocialChanged += (_, _, snapshot) =>
        {
            _latestSocial = snapshot;
            UpdateMyPicture(snapshot);
            UpdatePresence(snapshot);
            RefreshFriendList();
            _accountNotice.Text = snapshot is null ? "Log in to PlayOnline to see your friends."
                : snapshot.FriendsLoaded ? $"{snapshot.Friends.Count(friend => friend.Online)} online · {snapshot.Friends.Count} friends"
                : "Loading friends…";
            var region = _settings.DetectedRegion ?? PolRegion.UnitedStates;
            var notice = snapshot is null ? null : PolAccountNotices.For(snapshot.Notice, region, snapshot.NoticeDays);
            var accountBlock = snapshot is null ? null : PolAccountNotices.PlayBlockedReason(snapshot);
            _canPlay = accountBlock is null;
            var lines = new List<string>();
            if (snapshot is not null)
            {
                if (accountBlock is { } blocked) lines.Add(blocked);
                if (snapshot.BadPassword) lines.Add(PolAccountNotices.BadPassword);
                else if (notice is { Blocks: false }) lines.Add($"{notice.Text} ({notice.Code})");
            }
            _playNotice.Message = string.Join("\n\n", lines);
            _playNotice.Severity = accountBlock is not null || snapshot?.BadPassword == true
                ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
            _playNotice.IsOpen = lines.Count > 0;
            Refresh();
        };
        _friendList.DoubleTapped += (_, _) =>
        {
            if (_friendList.SelectedItem is FriendListRow selected) FriendActivated?.Invoke(selected.Friend);
        };
        Refresh();
    }

    internal sealed record FriendListRow(PolFriend Friend, string Label, ImageSource? Avatar = null);
    internal event Action<PolFriend>? FriendActivated;
    private PolSocialSnapshot? _latestSocial;

    private void RefreshFriendList()
    {
        var oldRows = _friendList.ItemsSource as FriendListRow[] ?? [];
        var rows = _latestSocial?.Friends.Select(friend =>
        {
            var old = oldRows.FirstOrDefault(row => SameFriend(row.Friend, friend));
            var avatar = old?.Friend.ProfilePictureId == friend.ProfilePictureId ? old.Avatar : null;
            return new FriendListRow(friend, _enrichment.FriendLabel(friend), avatar);
        }).ToArray() ?? [];
        _friendList.ItemsSource = rows;
        if (rows.Any(row => row.Avatar is null) && _settings.DetectedRegion is { } region
            && PolPaths.TryGetInstallFolder(region, GameProduct.Viewer) is { } viewer)
            _ = LoadFriendAvatarsAsync(rows, viewer);
    }

    private async Task LoadFriendAvatarsAsync(FriendListRow[] rows, string viewer)
    {
        var updated = await Task.WhenAll(rows.Select(async row => row with
        {
            Avatar = row.Avatar ?? await ProfilePictureLoader.LoadAsync(viewer, row.Friend.ProfilePictureId),
        }));
        if (_friendList.ItemsSource is not FriendListRow[] current || !current.SequenceEqual(rows)) return;
        _friendList.ItemsSource = updated;
    }

    private static bool SameFriend(PolFriend left, PolFriend right) => left.Key.Length > 0 && right.Key.Length > 0
        ? left.Key == right.Key
        : left.Row == right.Row && string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);

    private void UpdateMyPicture(PolSocialSnapshot? snapshot)
    {
        _myPicture.DisplayName = snapshot?.MyHandle ?? ActiveAccount()?.DisplayName ?? "PlayOnline";
        _myPicture.ProfilePicture = null;
        if (snapshot is not { MyProfilePictureId: >= 0 } current || _session.Pid is not { } pid
            || _settings.DetectedRegion is not { } region
            || PolPaths.TryGetInstallFolder(region, GameProduct.Viewer) is not { } viewer) return;
        _ = LoadMyPictureAsync(pid, current.MyProfilePictureId, viewer);
    }

    private async Task LoadMyPictureAsync(int pid, int pictureId, string viewer)
    {
        var picture = await ProfilePictureLoader.LoadAsync(viewer, pictureId);
        if (!_closed && _session.Pid == pid && _latestSocial?.MyProfilePictureId == pictureId)
            _myPicture.ProfilePicture = picture;
    }

    private void UpdatePresence(PolSocialSnapshot? snapshot)
    {
        var status = _pendingPresence is { } pending && pending.Pid == _session.Pid
            ? pending.Status
            : snapshot?.MyStatus is PolStatus.Busy ? PolStatus.Online : snapshot?.MyStatus;
        _presence.SelectedIndex = status is { } value ? Array.IndexOf(StatusChoices, value) : -1;
        _presence.IsEnabled = _session.Pid is not null && snapshot is { StatusBusy: false }
            && _multi is null && _operation is null && !_enrichment.FriendsLocked && _enrichment.CanChangeStatus(snapshot)
            && snapshot.HandleJob.State != "working" && _pendingPresence is null;
    }

    private void SetPresence()
    {
        if (!_presence.IsEnabled || _presence.SelectedIndex < 0 || _session.Pid is not { } pid) return;
        var status = StatusChoices[_presence.SelectedIndex];
        if (status == _latestSocial?.MyStatus) return;
        try
        {
            _settings.SaveChange(s => s.PlayOnlineStatus = PolStatusText.Code(status));
            if (SocialRequests.SetStatus(pid, status))
            {
                _presenceRequestedAt = DateTime.UtcNow;
                _pendingPresence = (pid, status, _presenceRequestedAt + HookLimits.Status);
                _socialStatus.Text = "Changing your status...";
                UpdatePresence(_latestSocial);
            }
            else
            {
                _socialStatus.Text = "Provenance couldn't pass the status change to PlayOnline.";
                UpdatePresence(_latestSocial);
            }
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't change PlayOnline status"); _socialStatus.Text = "Provenance couldn't change your PlayOnline status."; }
    }

    private async Task EditProfileAsync()
    {
        if (_session.Pid is not { } pid) return;
        await MyProfileDialog.ShowAsync(XamlRoot, pid, () => !_closed && _session.Pid == pid,
            () => _latestSocial, () => GameRunning);
    }

    private async Task ChangePictureAsync()
    {
        if (_session.Pid is not { } pid) return;
        await MyProfileDialog.ChangePictureAsync(XamlRoot, pid, () => !_closed && _session.Pid == pid,
            () => _latestSocial, () => GameRunning, _settings.DetectedRegion ?? PolRegion.UnitedStates);
    }

    private async Task SwitchHandleAsync()
    {
        if (_session.Pid is not { } pid || _latestSocial is not { } snapshot) return;
        var handles = snapshot.Handles.Where(handle => !handle.Active).ToArray();
        if (handles.Length == 0) return;
        var picker = new ComboBox { Header = "Handle", ItemsSource = handles.Select(handle => handle.Name).ToArray(), SelectedIndex = 0 };
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Switch handle", Content = picker,
            PrimaryButtonText = "Switch", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || picker.SelectedIndex < 0) return;
        if (_latestSocial?.Chat is { RoomJob.State: "in" or "entering" })
        {
            if (!await MessageDialog.ConfirmAsync(XamlRoot, "Switch handle", HandleList.SwitchQuestion(handles[picker.SelectedIndex], true), "Switch")) return;
        }
        else if (!await MessageDialog.ConfirmAsync(XamlRoot, "Switch handle", HandleList.SwitchQuestion(handles[picker.SelectedIndex], false), "Switch")) return;
        var token = HookFiles.NewToken();
        if (!SocialRequests.SwitchHandle(pid, token, handles[picker.SelectedIndex]))
        {
            _socialStatus.Text = HookFailures.RequestWriteFailed;
            return;
        }
        _handleToken = token;
        _handleStartedAt = DateTime.UtcNow;
        _handleTakenAt = null;
        _socialStatus.Text = $"Switching to {handles[picker.SelectedIndex].Name}...";
    }

    private void CheckSocialChanges()
    {
        if (_session.Pid is not { } pid || _latestSocial is not { } snapshot) return;
        if (_pendingPresence is { } pending && pending.Pid == pid)
        {
            if (snapshot.MyStatus == pending.Status)
            {
                _pendingPresence = null;
                _socialStatus.Text = "Your PlayOnline status was updated.";
            }
            else if (DateTime.UtcNow >= pending.Until)
            {
                _pendingPresence = null;
                _socialStatus.Text = HookFailures.Friends.StatusNoAnswer(PolStatusText.Label(pending.Status));
                UpdatePresence(snapshot);
            }
            else if (!snapshot.StatusBusy && DateTime.UtcNow - _presenceRequestedAt >= HookLimits.StatusRefused)
            {
                _pendingPresence = null;
                _socialStatus.Text = HookFailures.Friends.StatusRefused(PolStatusText.Label(pending.Status));
                UpdatePresence(snapshot);
            }
        }
        if (_handleToken is { } token)
        {
            var state = snapshot.HandleJob.StateFor(token);
            if (state == "saved")
            {
                _handleToken = null;
                _handleTakenAt = null;
                _socialStatus.Text = "The active handle was changed.";
            }
            else if (state?.StartsWith("failed", StringComparison.Ordinal) == true)
            {
                _handleToken = null;
                _handleTakenAt = null;
                _socialStatus.Text = HandleList.Failed(HandleChange.Switch, state);
            }
            else
            {
                var now = DateTime.UtcNow;
                if (state == "working") _handleTakenAt ??= now;
                if (_handleTakenAt is null && now - _handleStartedAt >= HookLimits.HandleUntaken)
                {
                    if (HookFiles.Withdraw(pid, HookContract.Requests.Handle) == Withdrawal.Withdrawn)
                    {
                        _handleToken = null;
                        _socialStatus.Text = HandleList.Failed(HandleChange.Switch, "timeout");
                    }
                    else _handleTakenAt = now;
                }
                else if (_handleTakenAt is { } taken && now - taken >= HookLimits.HandleWorking)
                {
                    HookFiles.Discard(pid, HookContract.Requests.Handle);
                    _handleToken = null;
                    _handleTakenAt = null;
                    _socialStatus.Text = HandleList.Failed(HandleChange.Switch, "timeout");
                }
            }
        }
    }

    internal void Refresh()
    {
        var idle = _multi is null && _operation is null && !_closed;
        _friendsSection.Visibility = _session.Pid is null ? Visibility.Collapsed : Visibility.Visible;
        if (_friendsCard is not null) _friendsCard.Visibility = _friendsSection.Visibility;
        _progress.Visibility = _operation is null && _multi is null ? Visibility.Collapsed : Visibility.Visible;
        _elapsed.Visibility = _operation is null && _multi is null ? Visibility.Collapsed : Visibility.Visible;
        _login.IsEnabled = idle && _session.Pid is null && _settings.Current.Profiles.Count > 0;
        _play.IsEnabled = idle && _session.Pid is not null && _canPlay && !GameRunning;
        _handles.IsEnabled = _logout.IsEnabled = idle && _session.Pid is not null;
        _manageAccounts.IsEnabled = idle;
        _startAll.IsEnabled = idle && _session.Pid is null && _settings.Current.Profiles.Count > 0;
        _presence.IsEnabled = _session.Pid is not null && _latestSocial is { StatusBusy: false } social
            && _multi is null && _operation is null && !_enrichment.FriendsLocked && _enrichment.CanChangeStatus(social)
            && social.HandleJob.State != "working" && _pendingPresence is null;
        var socialBusy = _latestSocial is { } current && (current.ProfileServerBusy || current.HandleJob.State == "working"
            || current.StatusBusy || current.EditJob.State == "working" || current.SearchJob.State == "searching"
            || current.GroupJob.State == "working" || current.SendQueue.Count > 0
            || current.GroupChat is { SendJob.State: "working" });
        _editProfile.IsEnabled = _picture.IsEnabled = _switchHandle.IsEnabled = idle && _session.Pid is not null
            && !GameRunning && !socialBusy;
        RefreshIdentity();
        StateChanged?.Invoke();
    }

    private void BeginProgress()
    {
        _operationStarted = DateTime.UtcNow;
        _progress.IsIndeterminate = true;
        _progress.Value = 0;
        _elapsed.Text = "Elapsed: 0s";
        _elapsedTimer.Start();
    }

    private void EndProgress()
    {
        _elapsedTimer.Stop();
    }

    private void UpdateElapsed() => _elapsed.Text = $"Elapsed: {(DateTime.UtcNow - _operationStarted).ToString("m\\:ss", System.Globalization.CultureInfo.InvariantCulture)}";

    private void ReportProgress(PatchProgress progress)
    {
        StatusText = progress.Text;
        if (progress.Fraction < 0) return;
        _progress.IsIndeterminate = false;
        _progress.Value = Math.Clamp(progress.Fraction * 100, 0, 100);
    }

    private void RefreshIdentity()
    {
        var account = ActiveAccount();
        _identity.Visibility = account is null ? Visibility.Collapsed : Visibility.Visible;
        if (account is not null)
            _identity.Text = $"{account.DisplayName}{(string.IsNullOrWhiteSpace(account.HandleName) ? "" : " · " + account.HandleName)}";
        _sessionStatus.Visibility = account is null ? Visibility.Collapsed : Visibility.Visible;
        _sessionStatus.Text = account is null ? "Add an account to start a PlayOnline session."
            : _session.Pid is null ? "Not logged in" : "Logged in to PlayOnline";
        _useOtp.IsChecked = account?.UseOtp == true;
        _useOtp.IsEnabled = CanChangeAccounts;
    }

    private void SetOtp(bool enabled)
    {
        if (ActiveAccount() is not { } account || account.UseOtp == enabled) return;
        _settings.SaveChange(settings =>
        {
            if (settings.Profiles.FirstOrDefault(profile => profile.Id == account.Id) is { } current)
                current.UseOtp = enabled;
        });
    }

    internal void Close()
    {
        _closed = true;
        _multi?.Cancel();
        _poll.Stop();
        if (_playing) _session.ReleasePlayedSession();
        if (_operation is { } operation) operation.Cancel();
        else _session.Dispose();
    }

    internal void CancelCurrent() => (_multi ?? _operation)?.Cancel();

    internal bool CanAutoLogin
    {
        get
        {
            var settings = _settings.Current;
            if (!settings.AutoLogin || MultiAccountRules.StartsAtOpen(settings, suppressed: false)) return false;
            if (settings.SetupPending && _launch.GameFolders() is not null) return false;
            var account = ActiveAccount();
            return account is not null && _credentials.HasUsableDetails(account.Id);
        }
    }

    internal bool CanAutoStartLean => _settings.Current.StartGameImmediately && CanAutoLogin && _launch.GameFolders() is not null;

    private string StatusText
    {
        set
        {
            _status.Text = value;
            StatusChanged?.Invoke(value);
        }
    }

    private Account? ActiveAccount()
    {
        var settings = _settings.Current;
        return settings.Profiles.FirstOrDefault(p => p.Id == settings.ActiveProfileId) ?? settings.Profiles.FirstOrDefault();
    }

    internal async Task<AccountEditor.CheckOutcome> CheckNewAccountAsync(AccountDialogResult typed,
        bool lockoutConfirmed, string? verificationCode, CancellationToken cancellationToken)
    {
        var settings = _settings.Current;
        if (_closed || !settings.AcceptedMemberAgreement || !CanChangeAccounts || _launch.GameFolders() is null)
            return new(true);

        if (!lockoutConfirmed)
        {
            try
            {
                if (AccountCheckRules.LockoutQuestion(_refused.Count(typed.PolId)) is { } question)
                    return new(false, question, ConfirmLockout: true);
            }
            catch (Exception ex) { Log.Warning(ex, "Could not check the saved PlayOnline password refusal count"); }
        }

        var otp = new string((verificationCode ?? "").Where(char.IsAsciiDigit).ToArray());
        if (typed.UseOtp && otp.Length != 6 && string.IsNullOrWhiteSpace(verificationCode) && typed.OtpSource.Length > 0)
        {
            var fetched = await OtpSources.FetchAsync(typed.OtpSource, typed.OtpItem, typed.OtpAccount, typed.SeaId,
                bitwardenPassword: null, ct: cancellationToken);
            otp = fetched.Code ?? "";
            if (otp.Length != 6)
                return new(false, fetched.Problem ?? "Enter the six-digit one-time code to verify this account.", NeedOtp: true);
        }
        if (typed.UseOtp && otp.Length != 6)
            return new(false, "Enter the six-digit one-time code to verify this account.", NeedOtp: true);
        var otpReuseKey = "sea:" + typed.SeaId.Trim().ToLowerInvariant();
        if (typed.UseOtp)
        {
            if (await OtpReuse.WasUsedAsync(otpReuseKey, otp))
                return new(false, "That code was just used for another account. Wait for the next one and enter it here.", NeedOtp: true);
            await OtpReuse.MarkUsedAsync(otpReuseKey, otp);
        }

        var profile = new Account
        {
            DisplayName = AccountRules.MaskedId(typed.PolId),
            UseOtp = typed.UseOtp,
            OtpSource = typed.OtpSource,
            OtpItem = typed.OtpItem,
            OtpAccount = typed.OtpAccount,
        };
        if (!_session.Records.TryClaimAccount(profile.Id, out _)) return new(true);

        using var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = operation.Token;
        _loggingIn = true;
        _checkingAccount = true;
        _checkSnapshot = null;
        BeginProgress();
        Refresh();
        string? failure = null;
        PolSocialSnapshot? snapshot = null;
        try
        {
            if (AccountCheckRules.LockoutQuestion(_refused.Count(typed.PolId)) is { } question
                && !lockoutConfirmed)
                return new(false, question, ConfirmLockout: true);

            var squareEnix = new SquareEnixAccount(typed.SeaId, typed.SeaPassword);
            token.ThrowIfCancellationRequested();

            var progress = new InlineProgress<LaunchProgress>(step =>
            {
                if (step.Kind is LaunchProgressKind.Failed or LaunchProgressKind.Stopped) failure = step.Detail;
            });
            var result = await _launch.LogInAsync(new LaunchLogin(profile,
                new PolAccount(typed.PolId, typed.PolPassword), squareEnix, otp, 0, true, null,
                progress, () => null, Plain: true), token);
            var verdict = AccountCheckRules.Judge(result.Code, result.Refusal);
            try
            {
                if (verdict == AccountCheckVerdict.Accepted) _refused.Clear(typed.PolId);
                else if (verdict == AccountCheckVerdict.Refused) _refused.Add(typed.PolId);
                else if (verdict == AccountCheckVerdict.Locked) _refused.MarkLocked(typed.PolId);
            }
            catch (Exception ex) { Log.Warning(ex, "Could not update the count of refused PlayOnline passwords"); }

            if (token.IsCancellationRequested || verdict == AccountCheckVerdict.Cancelled) return new(false);
            if (verdict == AccountCheckVerdict.Accepted)
            {
                snapshot = _checkSnapshot ?? (_session.Pid is { } pid ? SocialSnapshotFiles.TryRead(pid) : null);
                return new(true, Snapshot: snapshot);
            }
            if (verdict == AccountCheckVerdict.Refused)
                return new(false, failure ?? HookExitText.RefusedText);
            if (verdict == AccountCheckVerdict.Locked)
                return new(false, failure ?? PolAccountNotices.LogInRefused(-205), AddAnyway: true);
            return new(false, failure ?? $"Provenance couldn't log in to PlayOnline (code {result.Code}).", AddAnyway: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(false); }
        catch (Exception ex)
        {
            Log.Error(ex, "Checking the details of a new account failed");
            return new(false, "Provenance ran into a problem while logging in to check these details. You can try again or add the account anyway.", AddAnyway: true);
        }
        finally
        {
            try
            {
                await Task.Run(() =>
                {
                    if (_closed) _session.Dispose();
                    else
                    {
                        _session.StopHold();
                        _session.Prestarter.Prestart();
                    }
                });
            }
            catch (Exception ex) { Log.Warning(ex, "Couldn't stop the temporary account check session"); }
            _checkingAccount = false;
            _checkSnapshot = null;
            _loggingIn = false;
            _operation = null;
            EndProgress();
            if (!_closed) Refresh();
        }
    }

    internal async Task LoginAsync(CommandLineTarget? target = null, bool automatic = false, RestartTarget? restart = null, bool multi = false)
    {
        var settings = _settings.Current;
        var account = target?.Account ?? ActiveAccount();
        if (account is null || _operation is not null) return;

        _loggingIn = true;
        using var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(_multi?.Token ?? CancellationToken.None);
        var token = operation.Token;
        if (_multi is null) BeginProgress();
        Refresh();
        var claimed = false;
        var loggedIn = false;
        try
        {
            if (settings.SetupPending && _launch.GameFolders() is not null
                && !await SetupDialog.ShowAsync(XamlRoot, _settings)) return;
            token.ThrowIfCancellationRequested();
            if (restart is not null)
            {
                _session.QuickDrops = restart.QuickDrops;
                _session.SkipMovie = true;
                var wait = Restart.Delay(restart.QuickDrops);
                if (wait > TimeSpan.Zero)
                {
                    RestartStart.Done(restart.PolPid);
                    _cancel.IsEnabled = true;
                    StatusText = $"Logging back in at {DateTime.Now + wait:HH:mm}";
                    await Task.Delay(wait, token);
                }
                if (RestartStart.StillWanted(_settings.ReadSaved() ?? settings, account.Id, SessionRecords.GameRunningFor) is { } why)
                {
                    StatusText = why;
                    return;
                }
                if (account.UseOtp || !settings.AcceptedMemberAgreement) RestartStart.Done(restart.PolPid);
            }

            if (!settings.AcceptedMemberAgreement)
            {
                var region = _settings.DetectedRegion ?? PolRegion.UnitedStates;
                if (!await AgreementDialog.AskAsync(XamlRoot, region))
                {
                    StatusText = "PlayOnline sign-in was cancelled because the member agreement was declined.";
                    return;
                }
                _settings.SaveChange(s => s.AcceptedMemberAgreement = true);
            }
            token.ThrowIfCancellationRequested();
            var details = AccountRules.PrepareLogIn(_credentials, account.Id);
            if (details.Pol is not { } pol || details.SquareEnix is not { } sea)
            {
                StatusText = details.Problem ?? AccountRules.MissingDetailsText(_credentials.HasEntries(account.Id));
                return;
            }
            var retries = 0;
            while (true)
            {
                if (!_session.Records.TryClaimAccount(account.Id, out var inUse))
                {
                    StatusText = inUse ?? "This account is in use in another copy of Provenance.";
                    return;
                }
                claimed = true;

                var otp = account.UseOtp
                    ? await OtpDialog.AskAsync(XamlRoot, account.OtpSource, account.OtpItem, account.OtpAccount,
                        "sea:" + sea.Username.Trim().ToLowerInvariant(), sea.Username)
                    : "";
                if (_closed || otp is null) return;

                string? lastFailure = null;
                var progress = new Progress<LaunchProgress>(message =>
                {
                    if (!_closed && _operation == operation)
                        StatusText = string.IsNullOrEmpty(message.Detail) ? message.Stage : message.Detail;
                    if (message.Kind is LaunchProgressKind.Failed or LaunchProgressKind.Stopped) lastFailure = message.Detail;
                });
                _cancel.IsEnabled = true;
                StatusText = "Logging in to PlayOnline";
                var result = await _launch.LogInAsync(new LaunchLogin(account, pol, sea, otp, account.HomeSlot,
                    false, target?.Profile, progress, () => AskHandleName(token), Platform: target?.Platform,
                    Character: target?.Character, World: target?.World), token);
                if (!multi) NoteLogin(pol.PolId, result);
                loggedIn = result.Code == 0;
                if (loggedIn && restart is null && target is null) Restart.Clear(account.Id);
                if (restart is not null)
                {
                    var outcome = Restart.Judge(result.Code, result.Refusal, lastFailure);
                    RestartStart.Done(restart.PolPid);
                    if (outcome == RestartEnd.GiveAndStop) Restart.Stop(account.Id);
                    if (outcome == RestartEnd.TryAgain && !token.IsCancellationRequested)
                    {
                        _session.Records.ReleaseClaim();
                        claimed = false;
                        var wait = Restart.Delay(++retries);
                        StatusText = $"PlayOnline is unavailable. Trying again at {DateTime.Now + wait:HH:mm}.";
                        await Task.Delay(wait, token);
                        if (RestartStart.StillWanted(_settings.ReadSaved() ?? settings, account.Id, SessionRecords.GameRunningFor) is { } why)
                        {
                            StatusText = why;
                            return;
                        }
                        continue;
                    }
                }
                if (_closed) return;
                if (multi && !loggedIn && AccountFailures.Classify(result.Code, result.Refusal, account.UseOtp) == AccountFailureKind.Credential)
                    _settings.SaveChange(s =>
                    {
                        if (s.MultiAccounts.FirstOrDefault(e => e.ProfileId == account.Id) is not { } entry) return;
                        entry.Enabled = false;
                        entry.CredentialsRefused = true;
                        entry.Problem = lastFailure ?? "The saved login details were refused.";
                    });
                var failure = AccountRules.LoginFailure(result.Code, lastFailure, automatic);
                if (!loggedIn && failure.AutoOff) _autoLogin.IsOn = false;
                StatusText = loggedIn ? "Logged in to PlayOnline"
                    : result.Code == LoginCodes.Cancelled ? "The login was cancelled."
                    : failure.Text;
                if (loggedIn)
                {
                    _sessionAccountId = account.Id;
                    if (_session.Pid is { } pid && SocialSnapshotFiles.TryRead(pid) is { } snapshot)
                        ApplySocial(pid, snapshot);
                    _poll.Start();
                }
                break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed) StatusText = "The login was cancelled.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "PlayOnline login failed");
            if (!_closed) StatusText = "Provenance couldn't log in to PlayOnline.";
        }
        finally
        {
            if (restart is not null) RestartStart.Done(restart.PolPid);
            if (claimed && !loggedIn) _session.Records.ReleaseClaim();
            _loggingIn = false;
            _operation = null;
            if (_multi is null) EndProgress();
            if (_closed) _session.Dispose();
            else
            {
                _cancel.IsEnabled = false;
                Refresh();
            }
        }
        if (loggedIn && !_closed && !multi && (target is not null || settings.StartGameImmediately))
            await PlayAsync();
    }

    internal async Task RunPrimaryActionAsync()
    {
        if (!CanRunPrimaryAction) return;
        if (_session.Pid is null) await LoginAsync();
        else await PlayAsync();
    }

    private void ApplySocial(int pid, PolSocialSnapshot snapshot)
    {
        if (_sessionAccountId is null) return;
        UpdatePresence(snapshot);
        Refresh();
        LearnAccountIdentity(snapshot);
        SocialChanged?.Invoke(pid, _sessionAccountId, snapshot);
    }

    private void LearnAccountIdentity(PolSocialSnapshot snapshot)
    {
        var settings = _settings.Current;
        if (settings.Profiles.FirstOrDefault(p => p.Id == _sessionAccountId) is not { } account) return;
        LearnAccountIdentity(account, snapshot);
    }

    internal void LearnNewIdentity(string profileId, PolSocialSnapshot snapshot)
    {
        if (_settings.Current.Profiles.FirstOrDefault(profile => profile.Id == profileId) is { } account)
            LearnAccountIdentity(account, snapshot);
    }

    private void LearnAccountIdentity(Account account, PolSocialSnapshot snapshot)
    {
        var settings = _settings.Current;
        var changed = AutoLogin.Learn(account, snapshot);
        if (!string.IsNullOrWhiteSpace(snapshot.MyHandle))
        {
            var key = snapshot.Handles.FirstOrDefault(handle => handle.Active)?.Key;
            if (account.HandleName != snapshot.MyHandle || account.DisplayName != snapshot.MyHandle
                || !string.IsNullOrEmpty(key) && account.HandleKey != key
                || snapshot.MyProfilePictureId >= 0 && account.ProfilePictureId != snapshot.MyProfilePictureId)
            {
                account.HandleName = account.DisplayName = snapshot.MyHandle;
                if (!string.IsNullOrEmpty(key)) account.HandleKey = key;
                if (snapshot.MyProfilePictureId >= 0) account.ProfilePictureId = snapshot.MyProfilePictureId;
                changed = true;
            }
        }
        if (!changed) return;
        _settings.Save(settings);
        AccountIdentityChanged?.Invoke();
    }

    private string? AskHandleName(CancellationToken token)
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
            {
                if (_closed || token.IsCancellationRequested)
                {
                    completion.TrySetResult(null);
                    return;
                }
                try
                {
                    var name = new TextBox { Header = "PlayOnline handle name" };
                    var dialog = new ContentDialog
                    {
                        XamlRoot = XamlRoot,
                        Title = "Create a PlayOnline handle",
                        Content = name,
                        PrimaryButtonText = "Continue",
                        CloseButtonText = "Cancel",
                    };
                    completion.TrySetResult(await dialog.ShowAsync() == ContentDialogResult.Primary ? name.Text.Trim() : null);
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            }))
            return null;

        try { return completion.Task.WaitAsync(token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
    }

    private async Task<bool> PlayAsync(bool detach = false)
    {
        if (_closed || _operation is not null || _session.Pid is not { } pid) return false;
        using var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(_multi?.Token ?? CancellationToken.None);
        var token = operation.Token;
        if (_multi is null) BeginProgress();
        Refresh();
        _cancel.IsEnabled = true;
        try
        {
            if (_launch.GameFolders() is null)
            {
                StatusText = "Provenance couldn't find the FINAL FANTASY XI installation.";
                return false;
            }
            if (AccountBlock(pid) is { } blocked)
            {
                StatusText = blocked;
                return false;
            }

            StatusText = "Checking for FINAL FANTASY XI updates";
            var playSwitch = await _launch.PlaySwitchAsync(token, fresh: true);
            if (!playSwitch.PlayOn && !playSwitch.PatchOn)
            {
                StatusText = PlaySwitch.Text(playSwitch);
                return false;
            }
            var progress = new Progress<PatchProgress>(patch =>
            {
                if (!_closed && _operation == operation) ReportProgress(patch);
            });
            var update = await _launch.UpdateGameAsync(progress, token);
            if (!update.Done)
            {
                if (update.Error is { } ex && !update.Cancelled) Log.Error(ex, "FINAL FANTASY XI update failed");
                StatusText = update.Cancelled ? "The FINAL FANTASY XI update was stopped."
                    : "The FINAL FANTASY XI update didn't finish.";
                return false;
            }
            if (!playSwitch.PlayOn)
            {
                StatusText = PlaySwitch.Text(playSwitch);
                return false;
            }

            string? linkFailure = null;
            var linked = await _launch.LinkAsync(_ => false, text => linkFailure = text, text => StatusText = text,
                () => null, null, SocialSnapshotFiles.TryRead,
                text => MessageDialog.ConfirmAsync(XamlRoot, PreLaunchLink.Title, text, "Continue"));
            if (linked != PreLaunchResult.Play)
            {
                if (linked == PreLaunchResult.ShowHandles) await ShowHandlesAsync();
                StatusText = linkFailure ?? "Link the remaining Content IDs before starting FINAL FANTASY XI.";
                return false;
            }
            if (AccountBlock(pid) is { } held)
            {
                StatusText = held;
                return false;
            }

            var notice = await _launch.FinishWindowerUpdateAsync(text => StatusText = text, token);
            if (notice is not null) StatusText = notice;
            _launch.WriteOptions(_sessionAccountId);
            var backup = await _launch.BackUpAsync(null, text => StatusText = text);
            if (backup is not null) Log.Warning("FINAL FANTASY XI settings backup: {Problem}", backup);
            token.ThrowIfCancellationRequested();
            _cancel.IsEnabled = false;
            if (_closed || _session.Pid != pid) return false;
            StatusText = "Starting FINAL FANTASY XI";
            var signal = _launch.SignalPlay();
            if (!signal.Sent)
            {
                Log.Error(signal.Error, "Could not signal Play");
                StatusText = signal.KeyProblem ?? "Provenance couldn't tell PlayOnline to start the game.";
                return false;
            }

            _session.WatchGame();
            if (await _launch.WaitForPlayAnswerAsync() is { } failed)
            {
                StatusText = failed;
                return false;
            }
            if (_closed)
            {
                _session.ReleasePlayedSession();
                return false;
            }
            if (detach)
            {
                try { await GameWindow.WaitUntilUpAsync(pid, MultiAccountRules.GameUpLimit, token); }
                finally
                {
                    _session.ReleasePlayedSession();
                    _sessionAccountId = null;
                }
                return true;
            }
            _playing = true;
            StatusText = "FINAL FANTASY XI is running";
            try
            {
                await GameWindow.BringForwardWhenUpAsync(pid);
            }
            catch (Exception ex) { Log.Warning(ex, "Could not bring the game window to the front"); }
            if (!_closed) GameStarted?.Invoke();
            var exit = await _session.WaitForExitAsync();
            _playing = false;
            _session.GameExited();
            _sessionAccountId = null;
            if (_closed) return false;
            var ended = HookExitText.GameEndedText(exit);
            StatusText = ended ?? "FINAL FANTASY XI closed";
            if (ended is null && (exit == (int)HookExit.Dropped || _settings.Current.ExitAfterGameExits))
                CloseRequested?.Invoke();
            else GameReturned?.Invoke();
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed) StatusText = "Starting FINAL FANTASY XI was cancelled.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't start FINAL FANTASY XI");
            if (!_closed) StatusText = "Provenance couldn't start FINAL FANTASY XI.";
        }
        finally
        {
            _operation = null;
            if (_multi is null) EndProgress();
            if (_closed) _session.Dispose();
            else
            {
                _cancel.IsEnabled = false;
                Refresh();
            }
        }
        return false;
    }

    internal async Task StartAllAsync()
    {
        if (_closed || !CanChangeAccounts) return;
        var settings = _settings.Current;
        var platform = settings.ThirdPartyHookPlatform;
        if (platform is not (ThirdPartyHook.Windower or ThirdPartyHook.Ashita))
        {
            StatusText = "Choose Windower or Ashita in Settings before starting all accounts.";
            return;
        }
        var entries = MultiAccountRules.RunEntries(settings.MultiAccounts, settings.Profiles.Select(p => p.Id));
        if (entries.Count == 0)
        {
            StatusText = "Turn on at least one account in Multi-account settings.";
            return;
        }
        var missing = MultiAccountRules.WithoutProfile(entries);
        if (missing.Count > 0)
        {
            StatusText = MultiAccountRules.NoProfileText(platform, missing.Select(e =>
                AccountNames.Of(settings.Profiles, settings.Profiles.First(p => p.Id == e.ProfileId))).ToArray());
            return;
        }

        using var run = _multi = new CancellationTokenSource();
        var token = run.Token;
        BeginProgress();
        Refresh();
        var started = 0;
        var failed = false;
        var closeWhenDone = false;
        try
        {
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (SessionRecords.GameRunningFor(entry.ProfileId)) continue;
                if (settings.Profiles.FirstOrDefault(p => p.Id == entry.ProfileId) is not { } profile) continue;
                _cancel.IsEnabled = true;
                var target = new CommandLineTarget(profile, platform, entry.ThirdPartyHookProfile);
                await LoginAsync(target, multi: true);
                var played = false;
                if (!token.IsCancellationRequested && _session.Pid is not null)
                    played = await PlayAsync(detach: true);
                if (played) started++;
                if (!played && _session.Pid is not null) await Task.Run(_session.StopHold);
                token.ThrowIfCancellationRequested();
                if (played) continue;
                failed = true;
                if (!settings.MultiContinueOnError) return;
            }
            StatusText = failed ? $"Started {started} account(s). Some accounts couldn't start."
                : $"Started {started} account(s).";
            closeWhenDone = !failed && settings.MultiCloseWhenFinished;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed) StatusText = "Stopped starting accounts.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't start all accounts");
            if (!_closed) StatusText = "Provenance couldn't finish starting all accounts.";
        }
        finally
        {
            _multi = null;
            EndProgress();
            if (!_closed)
            {
                _cancel.IsEnabled = false;
                Refresh();
            }
            if (closeWhenDone) CloseRequested?.Invoke();
        }
    }

    private Task ShowHandlesAsync() => _session.Pid is { } pid
        ? HandlesDialog.ShowAsync(XamlRoot, pid, () => !_closed && _session.Pid == pid)
        : Task.CompletedTask;

    internal Task OpenHandlesAsync() => ShowHandlesAsync();

    private static string? AccountBlock(int pid) =>
        SocialSnapshotFiles.TryRead(pid) is { } snapshot ? PolAccountNotices.PlayBlockedReason(snapshot) : null;

    private void NoteLogin(string polId, LogInResult result)
    {
        try
        {
            switch (AccountCheckRules.Judge(result.Code, result.Refusal))
            {
                case AccountCheckVerdict.Accepted: _refused.Clear(polId); break;
                case AccountCheckVerdict.Refused: _refused.Add(polId); break;
                case AccountCheckVerdict.Locked: _refused.MarkLocked(polId); break;
            }
        }
        catch (Exception ex) { Log.Warning(ex, "Could not update the count of refused PlayOnline passwords"); }
    }

    internal async Task LogoutAsync()
    {
        using var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(_multi?.Token ?? CancellationToken.None);
        if (_multi is null) BeginProgress();
        _poll.Stop();
        Refresh();
        try
        {
            await Task.Run(_session.StopHold);
            if (!_closed) StatusText = "Logged out of PlayOnline";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "PlayOnline logout failed");
            if (!_closed) StatusText = "Provenance couldn't log out of PlayOnline.";
        }
        finally
        {
            _operation = null;
            if (_multi is null) EndProgress();
            if (_closed) _session.Dispose();
            else
            {
                if (_session.Pid is not null) _poll.Start();
                Refresh();
            }
        }
    }
}

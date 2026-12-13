using System.Runtime.InteropServices;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Windowing;
using Provenance.Common;
using Provenance.Common.Feeds;
using Provenance.Common.Game;
using Provenance.Common.Game.Windower;
using Provenance.Common.Credentials;
using Provenance.Common.Hook;
using Provenance.Common.Install;
using Provenance.Common.Login;
using Provenance.Common.Logging;
using Provenance.Common.Mirror;
using Provenance.Common.Otp;
using Provenance.Common.Patcher;
using Provenance.Common.PolFormat;
using Provenance.Common.Social;
using Provenance.Common.Security;
using Provenance.Common.Settings;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Views.Settings;
using Provenance.WinUI.Views.Social;
using Provenance.WinUI.Win32;
using Provenance.WinUI.Services;
using Provenance.WinUI.ViewModels.Settings;
using Serilog;
using Velopack.Locators;

namespace Provenance.WinUI.Views.Main;

public sealed partial class MainWindow : Window
{
    private readonly BusyCard _busy = new() { Text = "Starting Provenance" };
    private readonly CancellationTokenSource _closing = new();

    private int _feedRequest;
    private readonly LaunchArgs _launchArgs;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _feedTimer;
    private readonly bool _shiftAtStart;
    private TrayManager? _tray;
    private LeanStartWindow? _leanStart;
    private AccountsPage? _accounts;
    private FriendsPage? _friends;
    private RequestsPage? _requests;
    private GroupsPage? _groups;
    private MessagesPage? _messages;
    private SettingsService? _settings;
    private BackupsPage? _backups;
    private HookProfilesPage? _hookProfiles;
    private AddonsPluginsPage? _addonsPlugins;
    private MultiAccountPage? _multiAccount;
    private HandlesPage? _handlesPage;
    private InstallHomePage? _installPage;
    private HomePage? _homePage;
    private Action? _openNotification;
    private PolSocialSnapshot? _latestSocial;
    private bool _allowClose;
    private bool _handlingClose;
    private bool _sessionEnding;
    private int _showingUnexpected;
    private NewsPage News { get; set; } = null!;
    private ListView Status { get; set; } = null!;
    private InfoBar StatusEmpty { get; set; } = null!;
    private ListView Worlds { get; set; } = null!;
    private TextBlock WorldSummary { get; set; } = null!;
    private TextBlock WorldTotal { get; set; } = null!;
    private TextBlock WorldChecked { get; set; } = null!;

    internal MainWindow(LaunchArgs launchArgs)
    {
        _launchArgs = launchArgs;
        Log.Information("Constructing WinUI main window");
        _shiftAtStart = !launchArgs.FromCommandLine && (launchArgs.ShiftHeld || Keyboard.ShiftDown);
        InitializeComponent();
        if (DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary) is { } display)
        {
            var work = display.WorkArea;
            var width = Math.Min(1440, work.Width);
            var height = Math.Min(900, work.Height);
            if (width > 0 && height > 0)
                AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                    work.X + (work.Width - width) / 2,
                    work.Y + (work.Height - height) / 2,
                    width,
                    height), display);
        }
        _feedTimer = DispatcherQueue.CreateTimer();
        _feedTimer.Interval = TimeSpan.FromMinutes(10);
        _feedTimer.Tick += (_, _) => { if (_settings is { } current) _ = ReloadFeeds(current); };
        AppWindow.Closing += HandleClosing;
        News = new NewsPage();
        News.RefreshRequested += () => { if (_settings is { } settings) _ = ReloadFeeds(settings); };
        Status = MakeFeedList("StatusTemplate", "PlayOnline service status", articles: true);
        Status.MaxHeight = 680;
        Status.MinHeight = 180;
        StatusEmpty = new InfoBar
        {
            Title = "Loading announcements",
            Message = "PlayOnline service announcements will appear here shortly.",
            Severity = InfoBarSeverity.Informational,
            IsOpen = true,
            IsClosable = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusList = new Grid();
        statusList.Children.Add(Status);
        statusList.Children.Add(StatusEmpty);
        var statusHeader = new Grid { ColumnSpacing = 12 };
        statusHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        statusHeader.Children.Add(new TextBlock
        {
            Text = "PlayOnline service announcements",
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        var refreshStatus = new Button { Content = "Refresh" };
        refreshStatus.Click += (_, _) => { if (_settings is { } settings) _ = ReloadFeeds(settings); };
        Grid.SetColumn(refreshStatus, 1);
        statusHeader.Children.Add(refreshStatus);
        var statusPage = new StackPanel { Spacing = 12, Padding = new Thickness(12), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Center };
        statusPage.Children.Add(FluentSurface.Card(statusHeader));
        statusPage.Children.Add(FluentSurface.Card(statusList, new Thickness(0)));
        Status.Tag = FluentSurface.Card(statusPage, new Thickness(0));
        Worlds = MakeFeedList("WorldTemplate", "FINAL FANTASY XI world status");
        WorldSummary = new TextBlock { Text = "Checking server status...", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
        WorldTotal = new TextBlock { FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        WorldChecked = new TextBlock { Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };
        var worldSummary = new StackPanel { Spacing = 8 };
        worldSummary.Children.Add(WorldSummary);
        worldSummary.Children.Add(WorldTotal);
        worldSummary.Children.Add(WorldChecked);
        var worldHeader = new Grid { ColumnSpacing = 16 };
        worldHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        worldHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        worldHeader.Children.Add(worldSummary);
        var worldActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var refreshWorlds = new Button { Content = "Refresh" };
        refreshWorlds.Click += (_, _) => { if (_settings is { } current) _ = ReloadFeeds(current); };
        worldActions.Children.Add(refreshWorlds);
        var openStatus = new Button { Content = "PlayOnline status" };
        openStatus.Click += (_, _) =>
        {
            if (_settings is { } current) Explorer.OpenLink(new Uri(new FeedService(current).ServicePageUrl));
        };
        worldActions.Children.Add(openStatus);
        Grid.SetColumn(worldActions, 1);
        worldHeader.Children.Add(worldActions);
        bool? worldHeaderWide = null;
        void SetWorldHeaderLayout(double width)
        {
            var wide = width >= 700;
            if (worldHeaderWide == wide) return;
            worldHeaderWide = wide;
            worldHeader.ColumnDefinitions.Clear();
            worldHeader.RowDefinitions.Clear();
            worldHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (wide)
            {
                worldHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(worldActions, 1);
                Grid.SetRow(worldActions, 0);
            }
            else
            {
                worldHeader.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                worldHeader.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(worldActions, 0);
                Grid.SetRow(worldActions, 1);
            }
        }
        worldHeader.SizeChanged += (_, e) => SetWorldHeaderLayout(e.NewSize.Width);
        SetWorldHeaderLayout(worldHeader.ActualWidth);
        var worldPage = new StackPanel { Spacing = 12, Padding = new Thickness(12), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Center };
        worldPage.Children.Add(FluentSurface.Card(worldHeader));
        worldPage.Children.Add(new TextBlock { Text = "All worlds", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(4, 4, 0, 0) });
        Worlds.Height = 520;
        worldPage.Children.Add(FluentSurface.Card(Worlds, new Thickness(0)));
        Worlds.Tag = new ScrollViewer { Content = worldPage, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Root.Children.Add(_busy);
        Root.Loaded += Start;
        Closed += (_, _) =>
        {
            Log.Warning("WinUI main window Closed event fired");
            _closing.Cancel();
            _feedTimer.Stop();
            _leanStart?.Complete();
            GroupChatDialog.CloseAll();
            WindowerLauncher.StopBackgroundUpdates(TimeSpan.FromSeconds(3));
        };
    }

    private async void HandleClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;
        if (_sessionEnding)
        {
            _allowClose = true;
            return;
        }
        args.Cancel = true;
        if (_handlingClose) return;
        _handlingClose = true;
        try
        {
            if (_accounts?.IsMultiRunning == true
                && !await MessageDialog.ConfirmAsync(Root.XamlRoot, "Starting multiple accounts",
                    "Provenance is starting multiple accounts. Stop the remaining launches and close Provenance?",
                    "Stop and close", safeDefault: true))
                return;

            if (_accounts is { IsLoggingIn: true } loggingIn)
                loggingIn.CancelCurrent();
            if (_accounts is { IsMultiRunning: true } multi)
                multi.CancelCurrent();

            while (_accounts is { } active && (active.IsLoggingIn || active.IsMultiRunning))
                await Task.Delay(100, _closing.Token);

            _allowClose = true;
            Close();
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't finish closing Provenance");
            await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance is still running", "The current operation hasn't stopped yet. Try closing Provenance again.");
        }
        finally { _handlingClose = false; }
    }

    internal bool ExitWaitsForAnswer => _accounts is { IsLoggingIn: true, IsMultiRunning: false };

    internal void OnSessionEnding(uint reason)
    {
        _sessionEnding = true;
        Log.Information("Windows session ending (reason {Reason})", reason);
        _ = FinishSessionEndingAsync();
    }

    private async Task FinishSessionEndingAsync()
    {
        if (_accounts is { } accounts)
            await accounts.CancelCurrentAndWaitAsync(TimeSpan.FromSeconds(15));
        _allowClose = true;
        Close();
    }

    private ListView MakeFeedList(string templateKey, string name, bool articles = false)
    {
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            ItemTemplate = (DataTemplate)Root.Resources[templateKey],
            IsItemClickEnabled = articles,
        };
        AutomationProperties.SetName(list, name);
        if (articles) list.ItemClick += OpenArticle;
        return list;
    }

    private async Task CheckUpdateNoticeAsync()
    {
        if (!await SelfUpdater.UpdateWaitingAsync() || _closing.IsCancellationRequested) return;
        DispatcherQueue.TryEnqueue(() => UpdateNotice.IsOpen = true);
    }

    private void Start(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= Start;
        if (!DispatcherQueue.TryEnqueue(() => _ = StartAsync()))
            Log.Error("Couldn't queue Provenance startup after the main window loaded");
    }

    private async Task StartAsync()
    {
        Log.Information("WinUI main window Loaded event fired");
        var cancellation = _closing.Token;
        var startupStage = "checking for updates";
        try
        {
            if (await SelfUpdater.RunAsync(Root.XamlRoot, _launchArgs, _shiftAtStart, cancellation))
            {
                Application.Current.Exit();
                return;
            }
            var owner = SynchronizationContext.Current;
            startupStage = "preparing app data";
            HookFiles.Dir = AppPaths.RuntimeSubDir("hook");
            AdminLock.Dir = AppPaths.RuntimeSubDir("locks");
            startupStage = "loading settings";
            var settings = await Task.Run(() => new SettingsService(SettingsService.DefaultPath, owner), cancellation);
            _settings = settings;
            if (cancellation.IsCancellationRequested) return;
            WindowPlacement.RestoreAndTrack(this, settings, "winui-main", 960, 640);
            LogStartupLine(settings);
            startupStage = "initializing startup services";
            SweepOldHookFiles();
            ScreenSaver.Note(settings);
            _ = CredentialKey.WarmUp();
            _ = OtpReuse.OpenKeyInBackground();
            MirrorCheck.StartAtOpen(settings);
            WindowerLauncher.CheckAtOpen(settings, _launchArgs.Play?.Platform ?? settings.Current.ThirdPartyHookPlatform);
            Title = VersionTag.TitleBarText(VersionTag.OwnText(), SelfUpdater.Tag);
            _ = CheckUpdateNoticeAsync();

            if (App.LogsProblem is { } logsProblem)
                await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance logs", logsProblem, offerLogs: true);

            if (settings.LoadProblem is { } problem)
                await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance settings", problem);
            if (cancellation.IsCancellationRequested) return;

            var suppressAutomatic = _launchArgs.NoAutoLogin;
            var shiftSuppressed = false;
            if (!_launchArgs.FromCommandLine && (_shiftAtStart || Keyboard.ShiftDown))
            {
                settings.SaveChange(s => { s.AutoLogin = false; s.MultiStartAtOpen = false; });
                suppressAutomatic = true;
                shiftSuppressed = true;
            }
            startupStage = "constructing account and setup pages";
            var enrichment = new SocialEnrichment(DispatcherQueue);
            Closed += (_, _) => enrichment.Dispose();
            var accounts = new AccountsPage(settings, enrichment);
            _accounts = accounts;
            accounts.ManageAccountsRequested += () => SelectPage("Accounts");
            accounts.EndOrphans();
            CatchUpHookLogs();
            if (!_launchArgs.FromCommandLine)
                accounts.StartEarly(loginComing: !suppressAutomatic && accounts.CanAutoLogin);
            var installed = IsGameInstalled(settings);
            var showSetup = installed && settings.Current.SetupPending && settings.Current.Profiles.Count > 0;
            _homePage = new HomePage(settings, accounts, SelectPage, installed, () => RepairAsync(settings, accounts));
            _homePage.NewsArticleRequested += News.SelectArticle;
            _installPage = new InstallHomePage(settings, _closing.Token, () => accounts.CanRepair, RefreshInstallState);
            _setupPage = new SetupHomePage(settings, RefreshInstallState);
            UpdateSetupNavigation(settings, installed);
            _handlesPage = new HandlesPage(accounts);
            _tray = new TrayManager(this, settings, () => accounts.IsLoggedIn, () => accounts.IdleForTrayReuse,
                () => SelectPage("Friends"), () => accounts.LogoutAsync());
            var tabs = _settingsTabs;
            startupStage = "constructing settings pages";
            var hookProfilesPage = new HookProfilesPage(settings);
            _hookProfiles = hookProfilesPage;
            var addonsPluginsPage = new AddonsPluginsPage(settings);
            _addonsPlugins = addonsPluginsPage;
            tabs.TabItems.Add(new TabViewItem { Header = "General", Content = new GeneralPage(settings, () => ReloadFeeds(settings), () => RepairAsync(settings, accounts), () => InstallAsync(settings, accounts)) });
            var gameSettings = new GameSettingsPage(settings, accounts);
            accounts.StateChanged += gameSettings.RefreshLargeAddressAwareAvailability;
            Closed += (_, _) => accounts.StateChanged -= gameSettings.RefreshLargeAddressAwareAvailability;
            tabs.TabItems.Add(new TabViewItem { Header = "Game", Content = gameSettings });
            var hookProfilesTab = new TabViewItem { Header = "Windower/Ashita", Content = hookProfilesPage };
            tabs.TabItems.Add(hookProfilesTab);
            var addonsPluginsTab = new TabViewItem { Header = "Addons and plugins", Content = addonsPluginsPage };
            tabs.TabItems.Add(addonsPluginsTab);
            tabs.TabItems.Add(new TabViewItem { Header = "Notifications", Content = new NotificationsPage(new NotificationSettings(settings)) });
            var autoLoginPage = new AutoLoginPage(settings);
            tabs.TabItems.Add(new TabViewItem { Header = "Auto-login", Content = autoLoginPage });
            accounts.AccountsChanged += autoLoginPage.Refresh;
            var multiAccountPage = new MultiAccountPage(settings);
            _multiAccount = multiAccountPage;
            var multiAccountTab = new TabViewItem { Header = "Multi-account", Content = multiAccountPage };
            tabs.TabItems.Add(multiAccountTab);
            tabs.TabItems.Add(new TabViewItem { Header = "Handles", Content = _handlesPage });
            accounts.AccountsChanged += multiAccountPage.Refresh;
            _backups = new BackupsPage(settings, () => accounts.IsLoggedIn, () => accounts.IsMultiRunning);
            tabs.TabItems.Add(new TabViewItem { Header = "Backups", Content = _backups });
            PolSocialSnapshot? latestSocial = null;
            int? latestPid = null;
            startupStage = "constructing social pages";
            var messages = new MessagesPage(settings, enrichment);
            messages.NewsReceived += news => ShowSocialNotice(settings, news);
            var friends = new FriendsPage(settings, () => settings.DetectedRegion ?? PolRegion.UnitedStates,
                () => accounts.GameRunning, () => latestPid, () => latestSocial,
                friend => { SelectPage("Messages"); messages.OpenConversation(friend); }, enrichment,
                friend => messages.UnreadCount(friend));
            messages.UnreadChanged += friends.RefreshUnread;
            messages.UnreadTotalChanged += count => UpdateNavigationBadges(count);
            _friends = friends;
            accounts.FriendActivated += friend =>
            {
                SelectPage("Messages");
                messages.OpenConversation(friend);
            };
            accounts.SocialChanged += (pid, _, snapshot) =>
            {
                if (pid is null) GroupChatDialog.CloseAll();
                enrichment.Apply(pid, snapshot, accounts.GameRunning);
                if (latestPid == pid) ShowFriendOnline(settings, accounts.GameRunning, latestSocial, snapshot);
                latestPid = pid;
                latestSocial = snapshot;
                _latestSocial = snapshot;
                friends.Apply(pid, snapshot);
                UpdateNavigationBadges(messages.TotalUnread);
            };
            var requests = new RequestsPage(enrichment);
            _requests = requests;
            requests.PendingCountChanged += () => UpdateNavigationBadges(messages.TotalUnread);
            accounts.SocialChanged += requests.Apply;
            var groups = new GroupsPage(settings, () => accounts.GameRunning, () => accounts.IsMultiRunning, () => latestPid,
                friend => { SelectPage("Messages"); messages.OpenConversation(friend); });
            groups.PendingInvitationCountChanged += () => UpdateNavigationBadges(messages.TotalUnread);
            groups.GroupChatLineReceived += (group, line) => ShowGroupChatNotice(settings, group, line);
            _groups = groups;
            accounts.SocialChanged += groups.Apply;
            var chatRooms = _chatRooms = new ChatRoomsPage(settings, accounts.SaveChatPassword, accounts.DropChatPassword);
            accounts.SocialChanged += (pid, _, snapshot) => chatRooms.Apply(pid, snapshot, accounts.GameRunning);
            _messages = messages;
            accounts.SocialChanged += messages.Apply;
            SelectPage(installed && !showSetup ? "Home" : "Setup");
            Closed += (_, _) => messages.EndSession();
            Closed += (_, _) => chatRooms.Close();
            accounts.CloseRequested += Close;
            accounts.GameStarted += () => _tray?.HideForGame();
            accounts.GameReturned += () => _tray?.ShowAfterGame();
            Closed += (_, _) => accounts.Close();
            startupStage = "showing the main page";
            Root.Children.Remove(_busy);
            SelectPage(installed && !showSetup ? "Home" : "Setup");
            Navigation.Visibility = Visibility.Visible;
            if (_launchArgs.Restart is { } dropped)
            {
                startupStage = "resuming the requested game session";
                await RunRestartAsync(settings, accounts, dropped);
                if (cancellation.IsCancellationRequested) return;
            }
            else if (_launchArgs.Play is not null || _launchArgs.Problem is not null)
            {
                startupStage = "running the requested launch command";
                await RunCommandLineAsync(settings, accounts);
                if (cancellation.IsCancellationRequested) return;
            }
            if (!_launchArgs.FromCommandLine && !shiftSuppressed && Keyboard.ShiftDown)
            {
                settings.SaveChange(s => { s.AutoLogin = false; s.MultiStartAtOpen = false; });
                suppressAutomatic = true;
            }
            if (installed && !_launchArgs.FromCommandLine && MultiAccountRules.StartsAtOpen(settings.Current, suppressAutomatic))
            {
                SelectPage("Accounts");
                startupStage = "starting the configured accounts";
                await accounts.RunMultiAccountAsync();
                if (cancellation.IsCancellationRequested) return;
            }
            else if (installed && !_launchArgs.FromCommandLine && !suppressAutomatic && accounts.CanAutoLogin)
            {
                SelectPage("Accounts");
                if (accounts.CanAutoStartLean)
                {
                    startupStage = "starting automatic login";
                    var lean = _leanStart = new LeanStartWindow(accounts.CancelCurrent);
                    accounts.StatusChanged += lean.SetStatus;
                    _tray?.HideForLeanStart();
                    lean.Activate();
                    try { await accounts.RunAutomaticLoginAsync(); }
                    finally
                    {
                        accounts.StatusChanged -= lean.SetStatus;
                        lean.Complete();
                        _leanStart = null;
                        if (!cancellation.IsCancellationRequested) _tray?.RestoreFromLeanStart();
                    }
                }
                else
                {
                    startupStage = "starting automatic login";
                    await accounts.RunAutomaticLoginAsync();
                }
                if (cancellation.IsCancellationRequested) return;
            }
            startupStage = "loading news and server status";
            await ReloadFeeds(settings);
            _feedTimer.Start();
            Log.Information("WinUI startup completed; main window should remain open");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (startupStage == "preparing app data")
        {
            Log.Error(ex, "Couldn't prepare the WinUI app data folder");
            Root.Children.Remove(_busy);
            Navigation.Visibility = Visibility.Collapsed;
            if (!cancellation.IsCancellationRequested
                && await MessageDialog.ConfirmAppDataRetryAsync(Root.XamlRoot,
                    $"The WinUI runtime folder at {AppPaths.RuntimeFolder} couldn't be prepared. Choose Try again. If it still fails, check that your user account can write to this folder.")
                    == ContentDialogResult.Primary)
            {
                Root.Children.Add(_busy);
                if (!DispatcherQueue.TryEnqueue(() => _ = StartAsync()))
                {
                    Root.Children.Remove(_busy);
                    Log.Error("Couldn't queue Provenance startup retry");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't load the Provenance home window during startup stage: {StartupStage}", startupStage);
            Root.Children.Remove(_busy);
            Navigation.Visibility = Visibility.Collapsed;
            if (!cancellation.IsCancellationRequested)
                await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance couldn't start",
                    "Provenance hit an error while opening its main window. Select Open logs for details, then close and reopen Provenance.",
                    offerLogs: true);
        }
    }

    private void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string tag) SelectPage(tag);
    }

    private void UpdateNavigationBadges(int unread)
    {
        SetNavigationBadge(MessagesNavItem, "Messages", unread);
        SetNavigationBadge(RequestsNavItem, "Requests", _requests?.PendingCount ?? 0);
        SetNavigationBadge(GroupsNavItem, "Groups", _groups?.PendingInvitationCount ?? 0);
    }

    private static void SetNavigationBadge(NavigationViewItem item, string label, int count)
    {
        item.Content = count > 0 ? $"{label} ({NotificationBadge.Label(count)})" : label;
        AutomationProperties.SetName(item, count > 0
            ? $"{label}, {NotificationBadge.Description(count)}" : label);
    }

    private void SelectPage(string tag)
    {
        if (_accounts is null || _settings is null) return;
        PageHeading.Text = tag.StartsWith("Settings:", StringComparison.Ordinal) ? "Settings" : tag switch
        {
            "Home" => "Home",
            "Accounts" => "Manage accounts",
            "Setup" => "Setup",
            "News" => "PlayOnline news",
            "Status" => "Server announcements",
            "Worlds" => "World status",
            "Friends" => "Friends",
            "Requests" => "Requests",
            "Groups" => "Groups",
            "Messages" => "Messages",
            "ChatRooms" => "Chat rooms",
            "Settings" => "Settings",
            _ => "Provenance",
        };
        PageDescription.Text = tag.StartsWith("Settings:", StringComparison.Ordinal) || tag == "Settings"
            ? "Configure game behavior, saved profiles, backups, notifications, and integrations."
            : tag switch
            {
                "Home" => "Your PlayOnline account, FINAL FANTASY XI, news, and world status in one place.",
                "Accounts" => "Manage PlayOnline accounts and start FINAL FANTASY XI.",
                "Setup" => "Connect Provenance to your existing PlayOnline, Windower, or Ashita installation.",
                "News" => "Read the latest PlayOnline announcements and service updates.",
                "Status" => "Check current PlayOnline service announcements.",
                "Worlds" => "View the current status of FINAL FANTASY XI worlds.",
                "Friends" => "Manage your PlayOnline friend list and profile.",
                "Requests" => "Review incoming PlayOnline friend requests.",
                "Groups" => "Manage friend groups, invitations, and group chat.",
                "Messages" => "Read and send PlayOnline messages.",
                "ChatRooms" => "Browse and join PlayOnline chat rooms.",
                _ => "",
            };
        var navigationItem = Navigation.MenuItems.Concat(Navigation.FooterMenuItems)
            .OfType<NavigationViewItem>().FirstOrDefault(item => Equals(item.Tag, tag));
        if (navigationItem is not null && !ReferenceEquals(Navigation.SelectedItem, navigationItem))
            Navigation.SelectedItem = navigationItem;

        var settingsTag = tag.StartsWith("Settings:", StringComparison.Ordinal);
        switch (tag)
        {
            case "Home": ContentFrame.Content = _homePage; break;
            case "Accounts": ContentFrame.Content = _accounts; break;
            case "Setup": ContentFrame.Content = IsGameInstalled(_settings) ? _setupPage : _installPage; break;
            case "News": ContentFrame.Content = News; break;
            case "Status": ContentFrame.Content = Status.Tag as Border; break;
            case "Worlds": ContentFrame.Content = Worlds.Tag as ScrollViewer; break;
            case "Friends": ContentFrame.Content = _friends; break;
            case "Requests": ContentFrame.Content = _requests; break;
            case "Groups": ContentFrame.Content = _groups; break;
            case "Messages": ContentFrame.Content = _messages; break;
            case "ChatRooms":
                ContentFrame.Content = _chatRooms;
                _chatRooms?.RefreshTimestamps();
                break;
            case "Settings":
            case "Settings:General":
            case "Settings:Game":
            case "Settings:Windower/Ashita":
            case "Settings:Addons and plugins":
            case "Settings:Notifications":
            case "Settings:Auto-login":
            case "Settings:Multi-account":
            case "Settings:Handles":
            case "Settings:Backups":
                ContentFrame.Content = _settingsTabs;
                if (settingsTag)
                {
                    var header = tag["Settings:".Length..];
                    _settingsTabs.SelectedItem = _settingsTabs.TabItems.OfType<TabViewItem>().FirstOrDefault(item => Equals(item.Header, header));
                    if (header == "Multi-account") _multiAccount?.Refresh();
                    if (header == "Handles") _handlesPage?.RefreshPage();
                    if (header == "Backups") _backups?.RefreshPage();
                    if (header == "Windower/Ashita") _hookProfiles?.Refresh();
                    if (header == "Addons and plugins" && _addonsPlugins is not null) _ = _addonsPlugins.RefreshAsync();
                }
                break;
        }
        News.SetActive(tag == "News");
        _messages?.SetActive(tag == "Messages");
    }

    private static bool IsGameInstalled(SettingsService settings) => settings.DetectedRegion is { } region
        && PolPaths.TryGetInstallFolder(region, GameProduct.Game) is { } folder
        && File.Exists(Path.Combine(folder, GameProduct.Game.KeyFile));

    private void UpdateSetupNavigation(SettingsService settings, bool installed)
    {
        var item = Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(entry => Equals(entry.Tag, "Setup"));
        if (item is null) return;
        item.Content = !installed ? "Install FINAL FANTASY XI" : settings.Current.SetupPending ? "First-run setup" : "Windower and Ashita setup";
        item.Visibility = !installed || settings.Current.SetupPending ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshInstallState()
    {
        if (_settings is not { } settings) return;
        var installed = IsGameInstalled(settings);
        _homePage?.SetInstalled(installed);
        UpdateSetupNavigation(settings, installed);
        if (ReferenceEquals(ContentFrame.Content, _installPage))
            ContentFrame.Content = installed
                ? settings.Current.SetupPending ? _setupPage : _homePage
                : _installPage;
        else if (ReferenceEquals(ContentFrame.Content, _setupPage) && !settings.Current.SetupPending)
            ContentFrame.Content = _homePage;
    }

    private readonly TabView _settingsTabs = new();
    private UserControl? _setupPage;
    private ChatRoomsPage? _chatRooms;

    private async Task RunRestartAsync(SettingsService settings, AccountsPage accounts, int dropped)
    {
        var restart = RestartStart.Resolve(settings.Current, dropped, SessionRecords.GameRunningFor, DateTime.UtcNow, out var why);
        var region = settings.DetectedRegion ?? PolRegion.UnitedStates;
        if (restart is not null && !settings.Current.SetupPending && PolPaths.TryGetInstallFolder(region, GameProduct.Game) is not null)
        {
            SelectPage("Accounts");
            await accounts.RunRestartAsync(restart);
        }
        else
        {
            Log.Information("Not restarting PlayOnline process {Pid}: {Reason}", dropped, why ?? "the game is not ready");
            RestartStart.Done(dropped);
            Close();
        }
    }

    private async Task RunCommandLineAsync(SettingsService settings, AccountsPage accounts)
    {
        var problem = _launchArgs.Problem;
        var target = _launchArgs.Play is { } play ? CommandLineLaunch.Resolve(settings.Current, play, out problem) : null;
        if (target is not null)
        {
            var region = settings.DetectedRegion ?? PolRegion.UnitedStates;
            if (PolPaths.TryGetInstallFolder(region, GameProduct.Game) is null)
                problem = "FINAL FANTASY XI isn't installed yet. Open Provenance to install it.";
            else if (settings.Current.SetupPending)
                problem = "Provenance needs setting up first. Open it and finish the setup, then try again.";
        }
        if (problem is not null || target is null)
        {
            await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance", problem ?? "Couldn't resolve the requested account.");
            Environment.ExitCode = 1;
            Close();
            return;
        }

        SelectPage("Accounts");
        await accounts.RunCommandLineAsync(target);
    }

    private void ShowSocialNotice(SettingsService settings, ChatNews news)
    {
        var kind = news.Kind switch
        {
            ChatNewsKind.Message => NoticeKind.Message,
            ChatNewsKind.FriendRequest => NoticeKind.FriendRequest,
            ChatNewsKind.GroupInvite => NoticeKind.GroupInvite,
            _ => NoticeKind.Answer,
        };
        if (settings.Current.Shows(kind))
        {
            Notification.Title = kind switch
            {
                NoticeKind.Message => "New message",
                NoticeKind.FriendRequest => "Friend request",
                NoticeKind.GroupInvite => "Friend group invitation",
                _ => "PlayOnline update",
            };
            Notification.Message = kind switch
            {
                NoticeKind.Message => $"New message from {news.From}: {Preview(news.Text)}",
                NoticeKind.FriendRequest => $"{news.From} sent you a friend request. Open Requests to answer it.",
                NoticeKind.GroupInvite => $"{news.From} invited you to a friend group. Open Groups to answer it.",
                _ => news.Text,
            };
            var from = news.From;
            Action open = kind switch
            {
                NoticeKind.Message => () =>
                {
                    SelectPage("Messages");
                    if (_latestSocial?.Friends.FirstOrDefault(friend => string.Equals(friend.Name, from, StringComparison.OrdinalIgnoreCase)) is { } friend)
                        _messages?.OpenConversation(friend);
                },
                NoticeKind.FriendRequest => () => SelectPage("Requests"),
                NoticeKind.GroupInvite => () => SelectPage("Groups"),
                _ => () => SelectPage("Requests"),
            };
            ShowNotification(Notification.Title, Notification.Message, open);
        }
        if (settings.Current.Flashes(kind)) FlashTaskbar();
    }

    private void ShowGroupChatNotice(SettingsService settings, string group, GroupChatEntry line)
    {
        if (settings.Current.Shows(NoticeKind.GroupChat))
        {
            ShowNotification("Group chat", $"{line.Name} in {group}: {Preview(line.Text)}", () =>
            {
                SelectPage("Groups");
                if (_groups is not null) _ = _groups.OpenChat(group);
            });
        }
        if (settings.Current.Flashes(NoticeKind.GroupChat)) FlashTaskbar();
    }

    private void ShowFriendOnline(SettingsService settings, bool gameRunning, PolSocialSnapshot? previous, PolSocialSnapshot? current)
    {
        if (gameRunning || Notification.IsOpen || !settings.Current.Shows(NoticeKind.FriendOnline)
            || previous is not { FriendsLoaded: true } before || current is not { FriendsLoaded: true } now) return;
        foreach (var friend in now.Friends.Where(friend => friend.Online && !friend.Pending && !friend.IsMe))
        {
            var old = before.Friends.FirstOrDefault(candidate => friend.Key.Length > 0 && candidate.Key.Length > 0
                ? candidate.Key == friend.Key
                : string.Equals(candidate.Name, friend.Name, StringComparison.OrdinalIgnoreCase));
            if (old is not { Online: false, Pending: false }) continue;
            ShowNotification("Friend online", $"{friend.Name} is online now.", () => SelectPage("Friends"));
            break;
        }
    }

    private static string Preview(string text) => text.Length <= 60 ? text : text[..57] + "…";

    private void ShowNotification(string title, string message, Action open)
    {
        Notification.Title = title;
        Notification.Message = message;
        Notification.Severity = InfoBarSeverity.Informational;
        _openNotification = open;
        NotificationAction.Visibility = Visibility.Visible;
        Notification.IsOpen = true;
        _tray?.ShowNotice(title, message, () => OpenNotificationClick(this, new RoutedEventArgs()));
    }

    private void OpenNotificationClick(object sender, RoutedEventArgs args)
    {
        var open = _openNotification;
        _openNotification = null;
        Notification.IsOpen = false;
        NotificationAction.Visibility = Visibility.Collapsed;
        open?.Invoke();
    }

    private async void RestartForUpdateClick(object sender, RoutedEventArgs args)
    {
        try
        {
            UpdateNotice.IsOpen = false;
            await SelfUpdater.RestartNowAsync(_shiftAtStart, _closing.Token);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Warning(ex, "Provenance couldn't restart to install its update");
            await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance couldn't restart", "Check your internet connection and try again.");
        }
    }

    private void FlashTaskbar()
    {
        try
        {
            var info = new TrayApi.FlashInfo
            {
                Size = (uint)Marshal.SizeOf<TrayApi.FlashInfo>(),
                Window = WinRT.Interop.WindowNative.GetWindowHandle(this),
                Flags = 0x2 | 0xC,
                Count = 3,
            };
            TrayApi.FlashWindow(ref info);
        }
        catch (Exception ex) { Log.Debug(ex, "Couldn't flash the Provenance taskbar button"); }
    }

    private async Task InstallAsync(SettingsService settings, AccountsPage accounts)
    {
        if (!accounts.CanRepair)
        {
            await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Install FINAL FANTASY XI", "Log out of PlayOnline before installing.");
            return;
        }
        await InstallDialog.ShowAsync(Root.XamlRoot, settings, _closing.Token);
    }

    private async Task RepairAsync(SettingsService settings, AccountsPage accounts)
    {
        if (!accounts.CanRepair)
        {
            await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Repair game files", "Log out of PlayOnline before running repair.");
            return;
        }
        await RepairDialog.ShowAsync(Root.XamlRoot, settings.DetectedRegion ?? PolRegion.UnitedStates, _closing.Token);
    }

    private async Task ReloadFeeds(SettingsService settings)
    {
        var request = ++_feedRequest;
        var cancellation = _closing.Token;
        try
        {
            var feeds = new FeedService(settings);
            var articles = feeds.LoadAsync(cancellation);
            var worlds = feeds.LoadWorldsAsync(cancellation);
            // Each feed is useful on its own. Wait for both, but don't discard a
            // successful result when the other endpoint is temporarily down.
            try { await Task.WhenAll(articles, worlds); }
            catch { /* Handle each task independently below. */ }
            if (request != _feedRequest || cancellation.IsCancellationRequested) return;

            if (articles.IsCompletedSuccessfully)
            {
                var (news, status) = await articles;
                Log.Debug("WinUI feed fetch completed with {ArticleCount} articles and {StatusCount} status items; updating news page", news.Items.Count, status.Items.Count);
                News.SetItems(news.Items);
                _homePage?.SetNews(news.Items);
                _homePage?.SetAnnouncements(status.Items);
                Log.Debug("WinUI news page updated; applying service status feed");
                Status.ItemsSource = status.Items;
                StatusEmpty.IsOpen = status.Items.Count == 0;
                StatusEmpty.Severity = InfoBarSeverity.Informational;
                if (status.Items.Count == 0)
                {
                    StatusEmpty.Title = "No current announcements";
                    StatusEmpty.Message = "There are no PlayOnline service announcements to show right now.";
                }
            }
            else
            {
                Log.Warning(articles.Exception, "Couldn't load PlayOnline news feed");
                News.SetUnavailableIfEmpty();
                _homePage?.MarkInitialFeedsUnavailable();
                if (Status.Items.Count == 0)
                {
                    StatusEmpty.Title = "Announcements unavailable";
                    StatusEmpty.Message = "PlayOnline service announcements couldn't be loaded. Check your connection and refresh.";
                    StatusEmpty.Severity = InfoBarSeverity.Warning;
                    StatusEmpty.IsOpen = true;
                }
            }

            if (worlds.IsCompletedSuccessfully)
            {
                var worldFetch = await worlds;
                _homePage?.SetWorlds(worldFetch.Items, worldFetch.Stale, worldFetch.At);
                Log.Debug("WinUI world status fetch completed with {WorldCount} items; updating status page", worldFetch.Items.Count);
                Worlds.ItemsSource = worldFetch.Items.Select(w => worldFetch.Stale ? w with { Online = null } : w).ToArray();
                Log.Debug("WinUI status feeds applied");
                if (worldFetch.Items.Count == 0)
                {
                    WorldSummary.Text = "Server status isn't available";
                    WorldTotal.Text = "";
                    WorldChecked.Text = "";
                }
                else
                {
                    var (state, summary) = WorldsOverview.Of(worldFetch.Items);
                    WorldSummary.Text = summary;
                    WorldSummary.Tag = state;
                    var counts = worldFetch.Stale ? Array.Empty<int>() : worldFetch.Items.Where(w => w.Online is not null).Select(w => w.Online!.Value).ToArray();
                    var total = counts.Length == 0 ? "" : counts.Sum().ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
                    WorldTotal.Text = total.Length == 0 ? "" : $"Total online now: {total}";
                    WorldChecked.Text = worldFetch.At is { } at
                        ? "Checked at " + at.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture)
                        : "";
                }
            }
            else
            {
                Log.Warning(worlds.Exception, "Couldn't load FINAL FANTASY XI world status");
                if (Worlds.Items.Count == 0)
                {
                    WorldSummary.Text = "Server status isn't available";
                    WorldTotal.Text = "";
                    WorldChecked.Text = "";
                }
                _homePage?.MarkInitialFeedsUnavailable();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't load PlayOnline news and status");
            if (request == _feedRequest && !cancellation.IsCancellationRequested)
            {
                News.SetUnavailableIfEmpty();
                _homePage?.MarkInitialFeedsUnavailable();
                if (Status.Items.Count == 0)
                {
                    StatusEmpty.Title = "Announcements unavailable";
                    StatusEmpty.Message = "PlayOnline service announcements couldn't be loaded. Check your connection and refresh.";
                    StatusEmpty.Severity = InfoBarSeverity.Warning;
                    StatusEmpty.IsOpen = true;
                }
                if (Worlds.Items.Count == 0)
                {
                    WorldSummary.Text = "Server status isn't available";
                    WorldTotal.Text = "";
                    WorldChecked.Text = "";
                }
            }
        }
    }

    private static void LogStartupLine(SettingsService settings)
    {
        try
        {
            var version = (VelopackLocator.IsCurrentSet ? VelopackLocator.Current.CurrentlyInstalledVersion?.ToString() : null)
                          ?? VersionTag.OwnText() ?? "dev";
            Log.Information("{Line:l}", StartupLine.For(version, Environment.OSVersion.Version,
                settings.Current.ThirdPartyHookPlatform, settings.DetectedRegion));
            foreach (var line in StartupLine.Details(settings.Current, settings.DetectedRegion)) Log.Information("{Line:l}", line);
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't log the startup environment"); }
    }

    private static void SweepOldHookFiles()
    {
        try
        {
            var swept = HookFiles.Sweep(HookFiles.RequiredDir, ProcessStamp.PidRunning, TimeSpan.FromDays(7), DateTime.UtcNow);
            if (swept > 0) Log.Information("Removed {Count} old hook file(s)", swept);
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't sweep old hook files"); }
    }

    private static void CatchUpHookLogs() => _ = Task.Run(() =>
    {
        try
        {
            var copied = HookLogRelay.CatchUp(HookFiles.RequiredDir, HookLogRelay.StillWriting);
            if (copied > 0) Log.Information("Copied {Count} hook line(s) from games that ended with no copy of Provenance watching", copied);
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't copy earlier hook lines"); }
    });

    private void OpenArticle(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is FeedItem article && Uri.TryCreate(article.Url, UriKind.Absolute, out var link)
            && (link.Scheme == Uri.UriSchemeHttps || link.Scheme == Uri.UriSchemeHttp))
        {
            Explorer.OpenLink(link);
        }
    }

    private void OpenAccountSiteClick(object sender, RoutedEventArgs args) => Explorer.OpenLink(new Uri(PlayOnlineSite.SquareEnixAccountPage));

    private void OpenWorldStatusClick(object sender, RoutedEventArgs args) => SelectPage("Worlds");

    private void OpenLogsClick(object sender, RoutedEventArgs args) => Explorer.ShowFolder(App.LogsFolder);

    internal void ReportUnexpectedException(Exception exception)
    {
        if (Interlocked.Exchange(ref _showingUnexpected, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance ran into a problem",
                        "Provenance is still running, but if something isn't working, close it and open it again. Open the logs to see what went wrong.",
                        offerLogs: true);
                }
                catch (Exception ex) { Log.Warning(ex, "Couldn't show the unexpected-error notice after {Exception}", exception.GetType().Name); }
                finally { Interlocked.Exchange(ref _showingUnexpected, 0); }
            }))
            Interlocked.Exchange(ref _showingUnexpected, 0);
    }
}

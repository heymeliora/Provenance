using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Feeds;
using Provenance.Common.Game;
using Provenance.Common.Game.Windower;
using Provenance.Common.Credentials;
using Provenance.Common.Hook;
using Provenance.Common.Install;
using Provenance.Common.Login;
using Provenance.Common.Mirror;
using Provenance.Common.Otp;
using Provenance.Common.Patcher;
using Provenance.Common.PolFormat;
using Provenance.Common.Security;
using Provenance.Common.Social;
using Provenance.Common.Settings;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Views.Settings;
using Provenance.WinUI.Views.Social;
using Provenance.WinUI.Win32;
using Provenance.WinUI.Services;
using Provenance.WinUI.ViewModels.Settings;
using Serilog;

namespace Provenance.WinUI.Views.Main;

public sealed partial class MainWindow : Window
{
    private readonly BusyCard _busy = new() { Text = "Starting Provenance" };
    private readonly CancellationTokenSource _closing = new();

    private int _feedRequest;
    private readonly LaunchArgs _launchArgs;
    private readonly bool _shiftAtStart;
    private TrayManager? _tray;
    private LeanStartWindow? _leanStart;

    internal MainWindow(LaunchArgs launchArgs)
    {
        _launchArgs = launchArgs;
        _shiftAtStart = !launchArgs.FromCommandLine && (launchArgs.ShiftHeld || Keyboard.ShiftDown);
        InitializeComponent();
        Root.Children.Add(_busy);
        Root.Loaded += Start;
        Closed += (_, _) =>
        {
            _closing.Cancel();
            _leanStart?.Complete();
            WindowerLauncher.StopBackgroundUpdates(TimeSpan.FromSeconds(3));
        };
    }

    private async void Start(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= Start;
        var cancellation = _closing.Token;
        try
        {
            if (await SelfUpdater.RunAsync(Root.XamlRoot, _launchArgs, _shiftAtStart, cancellation))
            {
                Application.Current.Exit();
                return;
            }
            var owner = SynchronizationContext.Current;
            HookFiles.Dir = ProtectedFolders.SubDir("hook");
            AdminLock.Dir = ProtectedFolders.SubDir("locks");
            var settings = await Task.Run(() => new SettingsService(SettingsService.DefaultPath, owner), cancellation);
            if (cancellation.IsCancellationRequested) return;
            ScreenSaver.Note(settings);
            _ = CredentialKey.WarmUp();
            _ = OtpReuse.OpenKeyInBackground();
            MirrorCheck.StartAtOpen(settings);
            WindowerLauncher.CheckAtOpen(settings, _launchArgs.Play?.Platform ?? settings.Current.ThirdPartyHookPlatform);
            Title = VersionTag.TitleBarText(VersionTag.OwnText(), SelfUpdater.Tag);

            if (App.LogsProblem is { } logsProblem)
                await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance logs", logsProblem, offerLogs: true);

            if (settings.LoadProblem is { } problem)
                await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance settings", problem);
            if (cancellation.IsCancellationRequested) return;

            var suppressAutomatic = _launchArgs.NoAutoLogin;
            if (!_launchArgs.FromCommandLine && (_shiftAtStart || Keyboard.ShiftDown))
            {
                settings.SaveChange(s => { s.AutoLogin = false; s.MultiStartAtOpen = false; });
                suppressAutomatic = true;
            }
            var accounts = new AccountsPage(settings);
            accounts.EndOrphans();
            _tray = new TrayManager(this, settings, () => accounts.IsLoggedIn);
            var tabs = new Pivot();
            var hookProfilesPage = new HookProfilesPage(settings);
            var addonsPluginsPage = new AddonsPluginsPage(settings);
            tabs.Items.Add(new PivotItem { Header = "General", Content = new GeneralPage(settings, () => ReloadFeeds(settings), () => RepairAsync(settings, accounts), () => InstallAsync(settings, accounts)) });
            tabs.Items.Add(new PivotItem { Header = "Game", Content = new GameSettingsPage(settings) });
            var hookProfilesTab = new PivotItem { Header = "Windower/Ashita", Content = hookProfilesPage };
            tabs.Items.Add(hookProfilesTab);
            var addonsPluginsTab = new PivotItem { Header = "Addons and plugins", Content = addonsPluginsPage };
            tabs.Items.Add(addonsPluginsTab);
            tabs.Items.Add(new PivotItem { Header = "Notifications", Content = new NotificationsPage(new NotificationSettings(settings)) });
            var autoLoginPage = new AutoLoginPage(settings);
            tabs.Items.Add(new PivotItem { Header = "Auto-login", Content = autoLoginPage });
            accounts.AccountsChanged += autoLoginPage.Refresh;
            var multiAccountPage = new MultiAccountPage(settings);
            var multiAccountTab = new PivotItem { Header = "Multi-account", Content = multiAccountPage };
            tabs.Items.Add(multiAccountTab);
            tabs.SelectionChanged += (_, _) =>
            {
                if (ReferenceEquals(tabs.SelectedItem, multiAccountTab)) multiAccountPage.Refresh();
                if (ReferenceEquals(tabs.SelectedItem, hookProfilesTab)) hookProfilesPage.Refresh();
                if (ReferenceEquals(tabs.SelectedItem, addonsPluginsTab)) _ = addonsPluginsPage.RefreshAsync();
            };
            accounts.AccountsChanged += multiAccountPage.Refresh;
            SettingsTab.Content = tabs;
            AccountsTab.Content = accounts;
            PolSocialSnapshot? latestSocial = null;
            int? latestPid = null;
            var messages = new MessagesPage(settings);
            messages.NewsReceived += news => ShowSocialNotice(settings, news);
            var friends = new FriendsPage(settings, () => settings.DetectedRegion ?? PolRegion.UnitedStates,
                () => accounts.GameRunning, () => latestPid, () => latestSocial,
                friend => { Feeds.SelectedItem = MessagesTab; messages.OpenConversation(friend); });
            FriendsTab.Content = friends;
            accounts.SocialChanged += (pid, _, snapshot) =>
            {
                if (latestPid == pid) ShowFriendOnline(settings, accounts.GameRunning, latestSocial, snapshot);
                latestPid = pid;
                latestSocial = snapshot;
                friends.Apply(pid, snapshot);
            };
            var requests = new RequestsPage();
            RequestsTab.Content = requests;
            accounts.SocialChanged += requests.Apply;
            var groups = new GroupsPage(settings, () => accounts.GameRunning, () => latestPid,
                friend => { Feeds.SelectedItem = MessagesTab; messages.OpenConversation(friend); });
            groups.GroupChatLineReceived += (group, line) => ShowGroupChatNotice(settings, group, line);
            GroupsTab.Content = groups;
            accounts.SocialChanged += groups.Apply;
            var chatRooms = new ChatRoomsPage(accounts.SaveChatPassword, accounts.DropChatPassword);
            var chatRoomsTab = new PivotItem { Header = "Chat rooms", Content = chatRooms };
            tabs.Items.Add(chatRoomsTab);
            accounts.SocialChanged += (pid, _, snapshot) => chatRooms.Apply(pid, snapshot, accounts.GameRunning);
            MessagesTab.Content = messages;
            accounts.SocialChanged += messages.Apply;
            Feeds.SelectionChanged += (_, _) => messages.SetActive(ReferenceEquals(Feeds.SelectedItem, MessagesTab));
            BackupsTab.Content = new BackupsPage(settings, () => accounts.IsLoggedIn, () => accounts.IsMultiRunning);
            Closed += (_, _) => messages.EndSession();
            Closed += (_, _) => chatRooms.Close();
            accounts.GameFinished += () => { if (settings.Current.ExitAfterGameExits) Close(); };
            Closed += (_, _) => accounts.Close();
            Root.Children.Remove(_busy);
            Feeds.Visibility = Visibility.Visible;
            if (_launchArgs.Restart is { } dropped)
            {
                await RunRestartAsync(settings, accounts, dropped);
                if (cancellation.IsCancellationRequested) return;
            }
            else if (_launchArgs.Play is not null || _launchArgs.Problem is not null)
            {
                await RunCommandLineAsync(settings, accounts);
                if (cancellation.IsCancellationRequested) return;
            }
            if (!_launchArgs.FromCommandLine && MultiAccountRules.StartsAtOpen(settings.Current, suppressAutomatic))
            {
                Feeds.SelectedItem = AccountsTab;
                await accounts.RunMultiAccountAsync();
                if (cancellation.IsCancellationRequested) return;
            }
            else if (!_launchArgs.FromCommandLine && !suppressAutomatic && accounts.CanAutoLogin)
            {
                Feeds.SelectedItem = AccountsTab;
                if (accounts.CanAutoStartLean)
                {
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
                else await accounts.RunAutomaticLoginAsync();
                if (cancellation.IsCancellationRequested) return;
            }
            await ReloadFeeds(settings);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't load the Provenance home window");
            if (!cancellation.IsCancellationRequested)
                await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance", "Couldn't load Provenance settings.");
        }
    }

    private async Task RunRestartAsync(SettingsService settings, AccountsPage accounts, int dropped)
    {
        var restart = RestartStart.Resolve(settings.Current, dropped, SessionRecords.GameRunningFor, DateTime.UtcNow, out var why);
        var region = settings.DetectedRegion ?? PolRegion.UnitedStates;
        if (restart is not null && !settings.Current.SetupPending && PolPaths.TryGetInstallFolder(region, GameProduct.Game) is not null)
        {
            Feeds.SelectedItem = AccountsTab;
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

        Feeds.SelectedItem = AccountsTab;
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
            Notification.Severity = InfoBarSeverity.Informational;
            Notification.IsOpen = true;
        }
        if (settings.Current.Flashes(kind)) FlashTaskbar();
    }

    private void ShowGroupChatNotice(SettingsService settings, string group, GroupChatEntry line)
    {
        if (settings.Current.Shows(NoticeKind.GroupChat))
        {
            Notification.Title = "Group chat";
            Notification.Message = $"{line.Name} in {group}: {Preview(line.Text)}";
            Notification.Severity = InfoBarSeverity.Informational;
            Notification.IsOpen = true;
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
            Notification.Title = "Friend online";
            Notification.Message = $"{friend.Name} is online now.";
            Notification.Severity = InfoBarSeverity.Informational;
            Notification.IsOpen = true;
            break;
        }
    }

    private static string Preview(string text) => text.Length <= 60 ? text : text[..57] + "…";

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
            await Task.WhenAll(articles, worlds);
            if (request != _feedRequest || cancellation.IsCancellationRequested) return;

            var (news, status) = await articles;
            News.ItemsSource = news.Items;
            Status.ItemsSource = status.Items;
            Worlds.ItemsSource = (await worlds).Items.Select(world => $"{world.Name} · {world.Label}").ToArray();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't load PlayOnline news and status");
            if (request == _feedRequest && !cancellation.IsCancellationRequested)
                await MessageDialog.ShowNoticeAsync(Root.XamlRoot, "Provenance", "Couldn't load PlayOnline news and status.");
        }
    }

    private void OpenArticle(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is FeedItem article && Uri.TryCreate(article.Url, UriKind.Absolute, out var link)
            && (link.Scheme == Uri.UriSchemeHttps || link.Scheme == Uri.UriSchemeHttp))
        {
            Explorer.OpenLink(link);
        }
    }
}

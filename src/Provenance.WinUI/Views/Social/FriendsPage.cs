using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Services;
using Provenance.WinUI.Controls;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class FriendsPage : UserControl
{
    private static readonly PolStatus[] Choices = Enum.GetValues<PolStatus>();
    private readonly ComboBox _presence = new() { Header = "Your status", ItemsSource = Choices.Select(PolStatusText.Label).ToArray() };
    private readonly TextBox _myComment = new() { Header = "Your PlayOnline comment", MaxLength = PolLimits.Comment, PlaceholderText = "Friends can see this comment" };
    private readonly Button _saveComment = new() { Content = "Save comment" };
    private readonly TextBox _search = new() { Header = "Filter friends", PlaceholderText = "Name" };
    private readonly Button _add = new() { Content = "Add friend" };
    private readonly Button _editProfile = new() { Content = "Edit profile" };
    private readonly Button _picture = new() { Content = "Change profile picture" };
    private readonly Button _viewProfile = new() { Content = "View profile" };
    private readonly Button _message = new() { Content = "Send message" };
    private readonly Button _rename = new() { Content = "Rename" };
    private readonly Button _remove = new() { Content = "Remove friend" };
    private readonly Button _ignore = new() { Content = "Ignore" };
    private readonly Button _unignore = new() { Content = "Unignore" };
    private readonly ListView _blocked = new() { DisplayMemberPath = "Label" };
    private readonly ListView _list = new() { DisplayMemberPath = "Label" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _editStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _emptyFriends = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 420, Padding = new Thickness(24), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock _zoneWarning = new() { Text = "Provenance is having trouble retrieving some friends' current area details. Some information may be outdated.", TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly TextBlock _feedNotice = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private PolSocialSnapshot? _snapshot;
    private (int Pid, PolStatus Status, DateTime Until)? _pending;
    private int? _pid;
    private bool _refreshing;
    private bool _editing;
    private bool _commentDirty;
    private bool _applyingComment;
    private readonly Func<bool> _gameRunning;
    private readonly Func<int?> _currentPid;
    private readonly Func<PolSocialSnapshot?> _currentSnapshot;
    private readonly SettingsService _settings;
    private readonly Action<PolFriend> _openMessage;
    private readonly SocialEnrichment _enrichment;
    private readonly Func<PolFriend, int> _unreadCount;
    private readonly ViewerResources _viewer;

    internal FriendsPage(SettingsService settings, Func<PolRegion> region, Func<bool> gameRunning,
                         Func<int?> currentPid, Func<PolSocialSnapshot?> currentSnapshot, Action<PolFriend> openMessage,
                         SocialEnrichment enrichment, Func<PolFriend, int>? unreadCount = null)
    {
        _settings = settings;
        _openMessage = openMessage;
        _enrichment = enrichment;
        _unreadCount = unreadCount ?? (_ => 0);
        _viewer = new ViewerResources(settings);
        _gameRunning = gameRunning;
        _currentPid = currentPid;
        _currentSnapshot = currentSnapshot;
        FluentSurface.Accent(_add);
        _list.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid ColumnSpacing="10" Padding="4">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="Auto" />
                        <ColumnDefinition Width="*" />
                    </Grid.ColumnDefinitions>
                    <PersonPicture DisplayName="{Binding Friend.Name}" ProfilePicture="{Binding Avatar}" Width="40" Height="40" />
                    <TextBlock Grid.Column="1" Text="{Binding Label}" TextWrapping="Wrap" VerticalAlignment="Center" />
                </Grid>
            </DataTemplate>
            """);
        AutomationProperties.SetName(_list, "PlayOnline friends");
        var notices = new StackPanel { Spacing = 4 };
        foreach (var notice in new UIElement[] { _status, _feedNotice, _zoneWarning, _editStatus }) notices.Children.Add(notice);
        var profileActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        profileActions.Children.Add(_presence);
        profileActions.Children.Add(_editProfile);
        profileActions.Children.Add(_picture);
        var commentActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        commentActions.Children.Add(_myComment);
        commentActions.Children.Add(_saveComment);
        var friendSearch = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        friendSearch.Children.Add(_search);
        friendSearch.Children.Add(_add);
        var selectedFriendActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var action in new UIElement[] { _viewProfile, _message, _rename, _remove, _ignore }) selectedFriendActions.Children.Add(action);
        var details = new StackPanel { Spacing = 6 };
        details.Children.Add(_detail);
        details.Children.Add(selectedFriendActions);
        var blockedHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        blockedHeader.Children.Add(new TextBlock { Text = "Blocked friends", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center });
        blockedHeader.Children.Add(_unignore);
        _blocked.Height = 100;
        var blockedExpander = new Expander { Header = blockedHeader, Content = _blocked, IsExpanded = false };
        var panel = new Grid { RowSpacing = 10, Padding = new Thickness(16) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(notices);
        Grid.SetRow(profileActions, 1);
        panel.Children.Add(profileActions);
        Grid.SetRow(commentActions, 2);
        panel.Children.Add(commentActions);
        Grid.SetRow(friendSearch, 3);
        panel.Children.Add(friendSearch);
        var friendListHost = new Grid();
        friendListHost.Children.Add(_list);
        friendListHost.Children.Add(_emptyFriends);
        Grid.SetRow(friendListHost, 4);
        panel.Children.Add(friendListHost);
        Grid.SetRow(details, 5);
        panel.Children.Add(details);
        Grid.SetRow(blockedExpander, 6);
        panel.Children.Add(blockedExpander);
        void AdaptActions(StackPanel actions, double threshold)
        {
            actions.SizeChanged += (_, args) =>
            {
                var horizontal = args.NewSize.Width >= threshold;
                actions.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
                actions.Spacing = horizontal ? 8 : 4;
            };
        }
        AdaptActions(profileActions, 600);
        AdaptActions(commentActions, 480);
        AdaptActions(friendSearch, 420);
        AdaptActions(selectedFriendActions, 600);
        Content = FluentSurface.Card(panel, new Thickness(0));

        _presence.SelectionChanged += (_, _) => SetPresence();
        _myComment.TextChanged += (_, _) =>
        {
            if (!_applyingComment) _commentDirty = true;
            RefreshActions();
        };
        _saveComment.Click += async (_, _) => await SaveCommentAsync();
        _add.Click += async (_, _) =>
        {
            if (_pid is { } pid && CanSearch)
                await AddFriendDialog.ShowAsync(XamlRoot, pid, () => _pid == pid && CanSearch, region());
        };
        _editProfile.Click += async (_, _) =>
        {
            if (_pid is { } pid)
                await MyProfileDialog.ShowAsync(XamlRoot, pid, () => _currentPid() == pid,
                    _currentSnapshot, _gameRunning);
        };
        _picture.Click += async (_, _) =>
        {
            if (_pid is { } pid)
                await MyProfileDialog.ChangePictureAsync(XamlRoot, pid, () => _currentPid() == pid,
                    _currentSnapshot, _gameRunning, region());
        };
        _viewProfile.Click += async (_, _) =>
        {
            if (_pid is { } pid && (_list.SelectedItem as FriendRow)?.Friend is { } friend)
                await FriendProfileDialog.ShowAsync(XamlRoot, pid, friend, _settings,
                    _currentPid, _gameRunning, _openMessage);
        };
        _message.Click += (_, _) =>
        {
            if ((_list.SelectedItem as FriendRow)?.Friend is { Pending: false, IsMe: false } friend)
                _openMessage(friend);
        };
        _rename.Click += async (_, _) => await EditSelectedAsync(FriendEdit.Rename);
        _remove.Click += async (_, _) => await EditSelectedAsync(FriendEdit.Delete);
        _ignore.Click += async (_, _) => await EditSelectedAsync(FriendEdit.Ignore);
        _unignore.Click += async (_, _) => await UnignoreSelectedAsync();
        _blocked.SelectionChanged += (_, _) => RefreshActions();
        _search.TextChanged += (_, _) => RefreshFriends();
        _list.SelectionChanged += (_, _) =>
        {
            RefreshActions();
        };
        _list.DoubleTapped += (_, _) => OpenSelectedConversation();
        _list.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter) return;
            args.Handled = true;
            OpenSelectedConversation();
        };
        Apply(null, null);
        _enrichment.Changed += RefreshEnrichment;
    }

    internal void Apply(int? pid, PolSocialSnapshot? snapshot)
    {
        if (_pid != pid)
        {
            _pending = null;
            _commentDirty = false;
            _editStatus.Text = "";
        }
        _pid = pid;
        var friendsChanged = _snapshot?.FriendsLoaded != snapshot?.FriendsLoaded
            || !ReferenceEquals(_snapshot?.Friends, snapshot?.Friends)
               && !(_snapshot?.Friends.SequenceEqual(snapshot?.Friends ?? []) ?? snapshot is null);
        _snapshot = snapshot;
        var currentComment = snapshot?.MyComment ?? "";
        if (!_commentDirty && _myComment.Text != currentComment)
        {
            _applyingComment = true;
            _myComment.Text = currentComment;
            _applyingComment = false;
        }
        _add.IsEnabled = CanSearch;
        _editProfile.IsEnabled = pid is not null && snapshot is not null && !snapshot.ProfileServerBusy
            && !GameRunning && CanEditFriend;
        _picture.IsEnabled = pid is not null && snapshot is not null && !snapshot.ProfileServerBusy
            && !GameRunning && CanEditFriend;
        _blocked.ItemsSource = snapshot?.Blocked.Select(b => new BlockedRow(b)).ToArray() ?? [];

        var failed = false;
        if (_pending is { } pending)
        {
            if (snapshot?.MyStatus == pending.Status) _pending = null;
            else if (DateTime.UtcNow >= pending.Until)
            {
                _pending = null;
                failed = true;
            }
        }
        _status.Text = failed ? "PlayOnline didn't confirm the status change."
            : _pending is not null ? "Changing your status..."
            : pid is null ? "Log in to PlayOnline to see your friends."
            : snapshot is { Presence: { } presence } && presence.StartsWith("failed", StringComparison.Ordinal)
                ? "Something went wrong getting you online. Your friends list hasn't loaded as a result, please log out and back in to try again."
            : snapshot is not { FriendsLoaded: true } ? "Loading friends..." : "";
        RefreshEnrichment();
        UpdatePresence();
        RefreshActions();
        if (friendsChanged) RefreshFriends();
    }

    internal void RefreshEnrichment()
    {
        _zoneWarning.Visibility = _enrichment.ZoneTrouble ? Visibility.Visible : Visibility.Collapsed;
        _feedNotice.Text = !_enrichment.FriendsLocked ? ""
            : _enrichment.GameFeedFault ? "Something went wrong connecting to the in-game friend list. You cannot use Provenance to access your friend list this session."
            : "Waiting for the in-game friend list to refresh. Friend actions are paused while this is unavailable.";
        _feedNotice.Visibility = _enrichment.FriendsLocked ? Visibility.Visible : Visibility.Collapsed;
        _list.IsEnabled = !_enrichment.FriendsLocked;
        _search.IsEnabled = !_enrichment.FriendsLocked;
        _add.IsEnabled = CanSearch;
        UpdatePresence();
        RefreshFriends();
    }

    private bool CanSearch => _pid is not null && _snapshot is { FriendsLoaded: true } && _enrichment.CanEditFriends(_snapshot);

    private bool CanSetPresence => _pid is not null && _snapshot is { StatusBusy: false }
        && _enrichment.CanChangeStatus(_snapshot);

    private void UpdatePresence()
    {
        _refreshing = true;
        _presence.SelectedIndex = _pending is { } pending ? Array.IndexOf(Choices, pending.Status)
            : _snapshot is { } snapshot ? Array.IndexOf(Choices, snapshot.MyStatus) : -1;
        _presence.IsEnabled = CanSetPresence && _pending is null && !_enrichment.FriendsLocked;
        _refreshing = false;
    }

    private void SetPresence()
    {
        if (_refreshing || !CanSetPresence || _pid is not { } pid || _presence.SelectedIndex < 0) return;
        var choice = Choices[_presence.SelectedIndex];
        if (choice == _snapshot?.MyStatus) return;
        try
        {
            _settings.SaveChange(settings => settings.PlayOnlineStatus = PolStatusText.Code(choice));
            if (SocialRequests.SetStatus(pid, choice))
            {
                _pending = (pid, choice, DateTime.UtcNow + HookLimits.Status);
                _status.Text = "Changing your status...";
                UpdatePresence();
                return;
            }
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't send PlayOnline status change"); }
        _status.Text = "Provenance couldn't pass the status change to PlayOnline.";
        UpdatePresence();
    }

    private async Task SaveCommentAsync()
    {
        if (_editing || !_commentDirty || !CanEditFriend || _pid is not { } pid) return;
        var text = PolCharacters.Keep(_myComment.Text.Trim(), newlines: false);
        if (text != _myComment.Text)
        {
            _myComment.Text = text;
            return;
        }
        _editing = true;
        RefreshActions();
        var token = HookFiles.NewToken();
        try
        {
            if (!SocialRequests.SetComment(pid, token, text))
            {
                _editStatus.Text = HookFailures.RequestWriteFailed;
                return;
            }
            _editStatus.Text = "Saving your comment to PlayOnline...";
            var until = DateTime.UtcNow + HookLimits.FriendEdit;
            while (_pid == pid && DateTime.UtcNow < until)
            {
                var latest = SocialSnapshotFiles.TryRead(pid);
                var state = latest?.EditJob.StateFor(token);
                if (state == "saved")
                {
                    _commentDirty = false;
                    _editStatus.Text = "Your comment was saved to PlayOnline.";
                    return;
                }
                if (state?.StartsWith("failed", StringComparison.Ordinal) == true)
                {
                    _editStatus.Text = HookFailures.ChangeRejected(SocialRequests.FailReason(state));
                    return;
                }
                await Task.Delay(250);
            }
            if (_pid == pid) _editStatus.Text = HookFailures.Friends.EditNoAnswer;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't save the PlayOnline comment");
            _editStatus.Text = "Provenance couldn't save your comment.";
        }
        finally
        {
            _editing = false;
            RefreshActions();
        }
    }

    private void RefreshFriends()
    {
        var selected = (_list.SelectedItem as FriendRow)?.Friend;
        var oldRows = _list.ItemsSource as FriendRow[] ?? [];
        var filter = _search.Text.Trim();
        var rows = _snapshot is { FriendsLoaded: true } snapshot
            ? snapshot.Friends.Where(f => !f.IsMe && f.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(f => _unreadCount(f) > 0 ? 0 : f.Pending ? 3 : f.Online ? 1 : 2)
                .ThenByDescending(f => _unreadCount(f) > 0 ? _unreadCount(f) : 0)
                .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(f =>
                {
                    var old = oldRows.FirstOrDefault(candidate => SameFriend(candidate.Friend, f));
                    var avatar = old?.Friend.ProfilePictureId == f.ProfilePictureId ? old.Avatar : null;
                    return new FriendRow(f, _enrichment.Playing(f), _enrichment.Party(f), _unreadCount(f), _viewer.Filtered(f.Comment), avatar);
                }).ToArray()
            : [];
        _list.ItemsSource = rows;
        _emptyFriends.Text = filter.Length > 0
            ? $"No friends match “{filter}”. Clear the filter to see your full list."
            : "Your PlayOnline friends will appear here. Use Add friend to find someone.";
        _emptyFriends.Visibility = _snapshot is { FriendsLoaded: true } && rows.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Any(row => row.Avatar is null) && _viewer.Folder is { } viewer) _ = LoadFriendAvatarsAsync(rows, viewer);
        RefreshActions();
        if (selected is not null)
            _list.SelectedItem = rows.FirstOrDefault(row => row.Friend.Key.Length > 0 && row.Friend.Key == selected.Key
                || row.Friend.Row == selected.Row && row.Friend.Name == selected.Name);
    }

    private async Task LoadFriendAvatarsAsync(FriendRow[] rows, string viewer)
    {
        var updated = await Task.WhenAll(rows.Select(async row => row with
        {
            Avatar = row.Avatar ?? await ProfilePictureLoader.LoadAsync(viewer, row.Friend.ProfilePictureId),
        }));
        if (_list.ItemsSource is not FriendRow[] current || !current.SequenceEqual(rows)) return;
        var selected = (_list.SelectedItem as FriendRow)?.Friend;
        _list.ItemsSource = updated;
        if (selected is not null)
            _list.SelectedItem = updated.FirstOrDefault(row => row.Friend.Key.Length > 0 && row.Friend.Key == selected.Key
                || row.Friend.Row == selected.Row && row.Friend.Name == selected.Name);
    }

    private static bool SameFriend(PolFriend left, PolFriend right) => left.Key.Length > 0 && right.Key.Length > 0
        ? left.Key == right.Key
        : left.Row == right.Row && string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);

    internal void RefreshUnread() => RefreshFriends();

    private void OpenSelectedConversation()
    {
        if ((_list.SelectedItem as FriendRow)?.Friend is { Pending: false, IsMe: false } friend)
            _openMessage(friend);
    }

    private void RefreshActions()
    {
        var friend = (_list.SelectedItem as FriendRow)?.Friend;
        var selected = _list.SelectedItem as FriendRow;
        _detail.Text = selected is null ? "Select a friend to see their comment and available actions."
            : string.IsNullOrWhiteSpace(selected.Comment) ? "No PlayOnline comment." : selected.Comment;
        _remove.Content = friend?.Pending == true ? "Cancel friend request" : "Remove friend";
        var editable = !_editing && CanEditFriend && friend is { Pending: false, Key.Length: > 0, IsMe: false };
        _rename.IsEnabled = editable;
        _remove.IsEnabled = !_editing && CanEditFriend && friend is { Key.Length: > 0, IsMe: false };
        _ignore.IsEnabled = editable;
        _viewProfile.IsEnabled = !_editing && !GameRunning && _pid is not null && friend is { Pending: false, Key.Length: > 0, IsMe: false }
            && _snapshot is not null;
        _message.IsEnabled = !_editing && friend is { Pending: false, IsMe: false, Row: >= 0 }
            && _snapshot is { FriendsLoaded: true };
        _unignore.IsEnabled = !_editing && CanEditFriend && _blocked.SelectedItem is BlockedRow;
        _myComment.IsEnabled = CanEditFriend && !_editing;
        _saveComment.IsEnabled = CanEditFriend && !_editing && _commentDirty;
    }

    private bool CanEditFriend => _pid is not null && _enrichment.CanEditFriends(_snapshot);
    private bool GameRunning => _gameRunning();

    private async Task EditSelectedAsync(FriendEdit operation)
    {
        if (_editing || !CanEditFriend || _pid is not { } pid || (_list.SelectedItem as FriendRow)?.Friend is not { } friend) return;
        var arg = "";
        if (operation == FriendEdit.Rename)
        {
            var input = new TextBox { Header = "Friend name", MaxLength = PolLimits.HandleName, Text = friend.Name };
            var dialog = new ContentDialog { Title = "Rename friend", Content = input, PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            arg = input.Text.Trim();
            if (arg.Length == 0 || !PolCharacters.All(arg)) { _status.Text = arg.Length == 0 ? "Enter a name." : PolCharacters.CantSend; return; }
        }
        else if (operation == FriendEdit.Ignore)
        {
            var dialog = new ContentDialog
            {
                Title = $"Ignore {friend.Name}",
                Content = $"PlayOnline will take {friend.Name} off your friend list, and their messages won't reach you any more. You can stop ignoring them later, but that won't put them back on your friend list. You'd have to send them a new friend request.",
                PrimaryButtonText = "Ignore this handle",
                SecondaryButtonText = "Ignore every handle",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None) return;
            arg = result == ContentDialogResult.Secondary ? "1" : "0";
        }
        else
        {
            var title = friend.Pending ? "Cancel friend request" : "Remove friend";
            var body = friend.Pending
                ? $"Delete your friend request to {friend.Name}? This takes it off your own friend list."
                : $"Remove {friend.Name} from your PlayOnline friend list? Your saved messages stay in Provenance.";
            var action = friend.Pending ? "Delete request" : "Remove";
            if (!await MessageDialog.ConfirmAsync(XamlRoot, title, body, action, safeDefault: true)) return;
        }
        if (_pid != pid || !CanEditFriend || !_snapshot!.Friends.Any(f => f.Row == friend.Row && f.Key == friend.Key))
        { _status.Text = "This friend list entry has changed."; return; }
        await SendEditAsync(pid, operation, friend.Row, friend.Key, arg);
    }

    private async Task UnignoreSelectedAsync()
    {
        if (_editing || !CanEditFriend || _pid is not { } pid || (_blocked.SelectedItem as BlockedRow)?.Blocked is not { } blocked) return;
        if (!await MessageDialog.ConfirmAsync(XamlRoot, "Unignore", $"Allow messages from {blocked.Name}?", "Unignore", safeDefault: true)) return;
        if (_pid != pid || !_snapshot!.Blocked.Any(b => b.Index == blocked.Index && b.Key == blocked.Key)) return;
        await SendEditAsync(pid, FriendEdit.Unignore, blocked.Index, blocked.Key, "");
    }

    private async Task SendEditAsync(int pid, FriendEdit operation, int row, string key, string argument)
    {
        _editing = true;
        RefreshActions();
        try
        {
            var token = HookFiles.NewToken();
            if (!SocialRequests.EditFriend(pid, operation, token, row, key, argument))
            { _status.Text = HookFailures.RequestWriteFailed; return; }
            _status.Text = "Saving the change to PlayOnline...";
            var until = DateTime.UtcNow + HookLimits.FriendEdit;
            while (_pid == pid && DateTime.UtcNow < until)
            {
                var latest = SocialSnapshotFiles.TryRead(pid);
                var state = latest?.EditJob.StateFor(token);
                if (state == "saved") { _status.Text = "Friend list updated."; return; }
                if (state?.StartsWith("failed", StringComparison.Ordinal) == true)
                {
                    _status.Text = state switch
                    {
                        "failed:busy" => HookFailures.Busy,
                        "failed:ingame" => "Close FINAL FANTASY XI before editing your friend list.",
                        "failed:pending" => HookFailures.Friends.DeleteOnly,
                        "failed:self" => HookFailures.Friends.IgnoreSelf,
                        "failed:friend list changed" or "failed:no such friend" => HookFailures.FriendListChanged,
                        "failed:list changed" or "failed:no such entry" => HookFailures.Friends.IgnoreListChanged,
                        "failed:bad name" => HookFailures.Friends.BadName,
                        "failed:handle changing" => HookFailures.Friends.EditHandleChanging,
                        _ => HookFailures.ChangeRejected(SocialRequests.FailReason(state)),
                    };
                    return;
                }
                await Task.Delay(250);
            }
            if (_pid == pid) _status.Text = HookFailures.Friends.EditNoAnswer;
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't update PlayOnline friends"); _status.Text = "Provenance couldn't finish the friend list change."; }
        finally { _editing = false; RefreshActions(); }
    }

    public sealed record FriendRow(PolFriend Friend, string Playing, PartyState Party, int Unread, string Comment, ImageSource? Avatar = null)
    {
        public string Label => $"{Friend.Name} · {(Friend.Pending ? "Request pending" : Friend.Online ? Friend.StatusLabel : "Offline")}" +
            (Unread > 0 ? $" · {Unread} unread" : "") +
            (Playing.Length > 0 ? $" · {Playing}" : "") +
            (Comment.Length > 0 ? $" · {Comment}" : "") +
            (Party == PartyState.Leader ? " · Party leader" : Party == PartyState.Member ? " · In party" : "");
    }

    public sealed record BlockedRow(PolBlocked Blocked)
    {
        public string Label => $"{Blocked.Name}{(Blocked.AllHandles ? " · all handles" : "")}";
    }
}

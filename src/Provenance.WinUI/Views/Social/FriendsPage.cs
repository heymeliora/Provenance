using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class FriendsPage : UserControl
{
    private static readonly PolStatus[] Choices = Enum.GetValues<PolStatus>();
    private readonly ComboBox _presence = new() { Header = "Your status", ItemsSource = Choices.Select(PolStatusText.Label).ToArray() };
    private readonly TextBox _search = new() { Header = "Filter friends", PlaceholderText = "Name" };
    private readonly Button _add = new() { Content = "Add friend" };
    private readonly Button _editProfile = new() { Content = "Edit profile" };
    private readonly Button _picture = new() { Content = "Change profile picture" };
    private readonly Button _viewProfile = new() { Content = "View profile" };
    private readonly Button _rename = new() { Content = "Rename" };
    private readonly Button _remove = new() { Content = "Remove friend" };
    private readonly Button _ignore = new() { Content = "Ignore" };
    private readonly Button _unignore = new() { Content = "Unignore" };
    private readonly ListView _blocked = new() { DisplayMemberPath = "Label" };
    private readonly ListView _list = new() { DisplayMemberPath = "Label" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap };
    private PolSocialSnapshot? _snapshot;
    private (int Pid, PolStatus Status, DateTime Until)? _pending;
    private int? _pid;
    private bool _refreshing;
    private bool _editing;
    private readonly Func<bool> _gameRunning;
    private readonly Func<int?> _currentPid;
    private readonly Func<PolSocialSnapshot?> _currentSnapshot;
    private readonly SettingsService _settings;
    private readonly Action<PolFriend> _openMessage;

    internal FriendsPage(SettingsService settings, Func<PolRegion> region, Func<bool> gameRunning,
                         Func<int?> currentPid, Func<PolSocialSnapshot?> currentSnapshot, Action<PolFriend> openMessage)
    {
        _settings = settings;
        _openMessage = openMessage;
        _gameRunning = gameRunning;
        _currentPid = currentPid;
        _currentSnapshot = currentSnapshot;
        AutomationProperties.SetName(_list, "PlayOnline friends");
        var header = new StackPanel { Spacing = 8 };
        foreach (var element in new UIElement[] { _presence, _search, _add, _viewProfile, _editProfile, _picture, _rename, _remove, _ignore, _unignore, _blocked, _status }) header.Children.Add(element);
        var panel = new Grid { RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(header);
        Grid.SetRow(_list, 1);
        panel.Children.Add(_list);
        Grid.SetRow(_detail, 2);
        panel.Children.Add(_detail);
        Content = panel;

        _presence.SelectionChanged += (_, _) => SetPresence();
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
        _rename.Click += async (_, _) => await EditSelectedAsync(FriendEdit.Rename);
        _remove.Click += async (_, _) => await EditSelectedAsync(FriendEdit.Delete);
        _ignore.Click += async (_, _) => await EditSelectedAsync(FriendEdit.Ignore);
        _unignore.Click += async (_, _) => await UnignoreSelectedAsync();
        _blocked.SelectionChanged += (_, _) => RefreshActions();
        _search.TextChanged += (_, _) => RefreshFriends();
        _list.SelectionChanged += (_, _) =>
        {
            _detail.Text = (_list.SelectedItem as FriendRow)?.Friend.Comment ?? "";
            RefreshActions();
        };
        Apply(null, null);
    }

    internal void Apply(int? pid, PolSocialSnapshot? snapshot)
    {
        if (_pid != pid) _pending = null;
        _pid = pid;
        var friendsChanged = _snapshot?.FriendsLoaded != snapshot?.FriendsLoaded
            || !ReferenceEquals(_snapshot?.Friends, snapshot?.Friends)
               && !(_snapshot?.Friends.SequenceEqual(snapshot?.Friends ?? []) ?? snapshot is null);
        _snapshot = snapshot;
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
            : snapshot is not { FriendsLoaded: true } ? "Loading friends..." : "";
        UpdatePresence();
        RefreshActions();
        if (friendsChanged) RefreshFriends();
    }

    private bool CanSearch => _pid is not null && _snapshot is { FriendsLoaded: true, GameWrites: null };

    private bool CanSetPresence => _pid is not null && _snapshot is { StatusBusy: false }
        && (_snapshot.GameWrites is null || _snapshot.GameWrites.Status);

    private void UpdatePresence()
    {
        _refreshing = true;
        _presence.SelectedIndex = _pending is { } pending ? Array.IndexOf(Choices, pending.Status)
            : _snapshot is { } snapshot ? Array.IndexOf(Choices, snapshot.MyStatus) : -1;
        _presence.IsEnabled = CanSetPresence && _pending is null;
        _refreshing = false;
    }

    private void SetPresence()
    {
        if (_refreshing || !CanSetPresence || _pid is not { } pid || _presence.SelectedIndex < 0) return;
        var choice = Choices[_presence.SelectedIndex];
        if (choice == _snapshot?.MyStatus) return;
        try
        {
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

    private void RefreshFriends()
    {
        var selected = (_list.SelectedItem as FriendRow)?.Friend;
        var filter = _search.Text.Trim();
        var rows = _snapshot is { FriendsLoaded: true } snapshot
            ? snapshot.Friends.Where(f => !f.IsMe && f.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(f => f.Pending).ThenByDescending(f => f.Online).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(f => new FriendRow(f)).ToArray()
            : [];
        _list.ItemsSource = rows;
        RefreshActions();
        if (selected is not null)
            _list.SelectedItem = rows.FirstOrDefault(row => row.Friend.Key.Length > 0 && row.Friend.Key == selected.Key
                || row.Friend.Row == selected.Row && row.Friend.Name == selected.Name);
    }

    private void RefreshActions()
    {
        var friend = (_list.SelectedItem as FriendRow)?.Friend;
        var editable = !_editing && CanEditFriend && friend is { Pending: false, Key.Length: > 0, IsMe: false };
        _rename.IsEnabled = editable;
        _remove.IsEnabled = !_editing && CanEditFriend && friend is { Key.Length: > 0, IsMe: false };
        _ignore.IsEnabled = editable;
        _viewProfile.IsEnabled = !_editing && !GameRunning && _pid is not null && friend is { Pending: false, Key.Length: > 0, IsMe: false }
            && _snapshot is { GameWrites: null };
        _unignore.IsEnabled = !_editing && CanEditFriend && _blocked.SelectedItem is BlockedRow;
    }

    private bool CanEditFriend => _pid is not null && _snapshot is { GameWrites: null };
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
            if (!await MessageDialog.ConfirmAsync(XamlRoot, "Remove friend", $"Remove {friend.Name}?", "Remove", safeDefault: true)) return;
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

    public sealed record FriendRow(PolFriend Friend)
    {
        public string Label => $"{Friend.Name} · {(Friend.Pending ? "Request pending" : Friend.Online ? Friend.StatusLabel : "Offline")}";
    }

    public sealed record BlockedRow(PolBlocked Blocked)
    {
        public string Label => $"{Blocked.Name}{(Blocked.AllHandles ? " · all handles" : "")}";
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Provenance.Common.Game;
using Provenance.Common.Install;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Social;
using Provenance.Common.Settings;
using Provenance.WinUI.Services;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Views.Dialogs;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class GroupsPage : UserControl
{
    private readonly Button _create = new() { Content = "Create group" };
    private readonly ListView _groups = new() { DisplayMemberPath = "Label" };
    private readonly ListView _invites = new() { DisplayMemberPath = "Label" };
    private readonly Button _accept = new() { Content = "Accept invitation" };
    private readonly Button _decline = new() { Content = "Decline invitation" };
    private readonly Button _leave = new() { Content = "Leave group" };
    private readonly Button _disband = new() { Content = "Disband group" };
    private readonly Button _chat = new() { Content = "Open group chat" };
    private readonly ComboBox _friends = new() { PlaceholderText = "Choose a friend" };
    private readonly Button _inviteFriend = new() { Content = "Invite" };
    private readonly TextBox _comment = new() { Header = "Your group comment", MaxLength = PolLimits.Comment };
    private readonly Button _saveComment = new() { Content = "Save comment" };
    private readonly ListView _members = new() { Height = 150 };
    private readonly ComboBox _memberRole = new() { PlaceholderText = "Member action" };
    private readonly Button _applyMemberRole = new() { Content = "Apply member action" };
    private readonly Button _viewMemberProfile = new() { Content = "View member profile" };
    private readonly Button _messageMember = new() { Content = "Send message" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _selectedTitle = new() { Text = "Select a group", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _emptyGroups = new() { Text = "Your PlayOnline groups will appear here. Create a group to bring friends together.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 280, Padding = new Thickness(16), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock _emptyInvites = new() { Text = "There are no pending group invitations.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 280, Padding = new Thickness(16), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly HashSet<int> _answeredInvites = [];
    private readonly HashSet<int> _acks = [];
    private readonly SettingsService _settings;
    private readonly Func<bool> _gameRunning;
    private readonly Func<bool> _multiRunning;
    private readonly Func<int?> _currentPid;
    private readonly Action<PolFriend> _openMessage;
    private PolSocialSnapshot? _snapshot;
    private int? _pid;
    private string? _profile;
    private string? _rememberedProfile;
    private string? _commentGroupId;
    private bool _busy;

    internal event Action<string, GroupChatEntry>? GroupChatLineReceived;
    internal event Action? PendingInvitationCountChanged;
    internal int PendingInvitationCount => _invites.Items.Count;
    internal Task OpenChat(string groupName)
    {
        if ((_groups.ItemsSource as GroupRow[])?.FirstOrDefault(row => string.Equals(row.Group.Name, groupName, StringComparison.OrdinalIgnoreCase)) is not { } row)
            return Task.CompletedTask;
        _groups.SelectedItem = row;
        return OpenChatAsync();
    }

    internal GroupsPage(SettingsService settings, Func<bool> gameRunning, Func<bool> multiRunning, Func<int?> currentPid, Action<PolFriend> openMessage)
    {
        _settings = settings;
        _gameRunning = gameRunning;
        _multiRunning = multiRunning;
        _currentPid = currentPid;
        _openMessage = openMessage;
        FluentSurface.Accent(_create);
        FluentSurface.Accent(_chat);
        _members.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid ColumnSpacing="8" Padding="2">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="Auto" />
                        <ColumnDefinition Width="*" />
                    </Grid.ColumnDefinitions>
                    <PersonPicture DisplayName="{Binding Member.Name}" ProfilePicture="{Binding Avatar}" Width="32" Height="32" />
                    <TextBlock Grid.Column="1" Text="{Binding Label}" VerticalAlignment="Center" />
                </Grid>
            </DataTemplate>
            """);
        AutomationProperties.SetName(_groups, "PlayOnline friend groups");
        AutomationProperties.SetName(_invites, "Friend group invitations");
        var groupHeader = new Grid { ColumnSpacing = 8 };
        groupHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        groupHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        groupHeader.Children.Add(new TextBlock { Text = "Friend groups", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(_create, 1);
        groupHeader.Children.Add(_create);
        var groupPanel = new StackPanel { Spacing = 8 };
        groupPanel.Children.Add(groupHeader);
        var groupsHost = new Grid { Height = 200 };
        groupsHost.Children.Add(_groups);
        groupsHost.Children.Add(_emptyGroups);
        groupPanel.Children.Add(groupsHost);
        var invitePanel = new StackPanel { Spacing = 8 };
        invitePanel.Children.Add(new TextBlock { Text = "Invitations", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        var invitesHost = new Grid { Height = 160 };
        invitesHost.Children.Add(_invites);
        invitesHost.Children.Add(_emptyInvites);
        invitePanel.Children.Add(invitesHost);
        var inviteActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        inviteActions.Children.Add(_accept);
        inviteActions.Children.Add(_decline);
        invitePanel.Children.Add(inviteActions);
        var leftPanel = new StackPanel { Spacing = 16, Children = { groupPanel, invitePanel } };

        var groupActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        groupActions.Children.Add(_leave);
        groupActions.Children.Add(_disband);
        groupActions.Children.Add(_chat);
        var inviteFriendActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        inviteFriendActions.Children.Add(_friends);
        inviteFriendActions.Children.Add(_inviteFriend);
        var commentActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        commentActions.Children.Add(_comment);
        commentActions.Children.Add(_saveComment);
        var memberActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        memberActions.Children.Add(_memberRole);
        memberActions.Children.Add(_applyMemberRole);
        memberActions.Children.Add(_viewMemberProfile);
        memberActions.Children.Add(_messageMember);
        void AdaptActionRow(StackPanel actions, double breakpoint)
        {
            actions.SizeChanged += (_, args) =>
            {
                var horizontal = args.NewSize.Width >= breakpoint;
                actions.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
                actions.Spacing = horizontal ? 8 : 4;
            };
        }
        AdaptActionRow(inviteActions, 420);
        AdaptActionRow(groupActions, 560);
        AdaptActionRow(inviteFriendActions, 460);
        AdaptActionRow(commentActions, 480);
        AdaptActionRow(memberActions, 600);
        var detailPanel = new StackPanel { Spacing = 12 };
        detailPanel.Children.Add(_selectedTitle);
        detailPanel.Children.Add(groupActions);
        detailPanel.Children.Add(inviteFriendActions);
        detailPanel.Children.Add(commentActions);
        detailPanel.Children.Add(new TextBlock { Text = "Members", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        _members.Height = 220;
        detailPanel.Children.Add(_members);
        detailPanel.Children.Add(memberActions);
        detailPanel.Children.Add(_status);

        var layout = new Grid { Padding = new Thickness(16), ColumnSpacing = 16, RowSpacing = 16, MaxWidth = 1240, HorizontalAlignment = HorizontalAlignment.Center };
        var leftCard = FluentSurface.Card(leftPanel);
        var detailCard = FluentSurface.Card(detailPanel);
        layout.Children.Add(leftCard);
        layout.Children.Add(detailCard);
        bool? wideLayout = null;
        void SetLayout(double width)
        {
            var wide = width >= 1000;
            if (wideLayout == wide) return;
            wideLayout = wide;
            layout.ColumnDefinitions.Clear();
            layout.RowDefinitions.Clear();
            if (wide)
            {
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(leftCard, 0);
                Grid.SetRow(leftCard, 0);
                Grid.SetColumn(detailCard, 1);
                Grid.SetRow(detailCard, 0);
            }
            else
            {
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(leftCard, 0);
                Grid.SetRow(leftCard, 0);
                Grid.SetColumn(detailCard, 0);
                Grid.SetRow(detailCard, 1);
            }
        }
        layout.SizeChanged += (_, args) => SetLayout(args.NewSize.Width);
        SetLayout(ActualWidth);
        Content = FluentSurface.Card(new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, new Thickness(0));

        _create.Click += async (_, _) => await CreateAsync();
        _accept.Click += async (_, _) => await AnswerAsync(true);
        _decline.Click += async (_, _) => await AnswerAsync(false);
        _leave.Click += async (_, _) => await LeaveAsync();
        _disband.Click += async (_, _) => await DisbandAsync();
        _chat.Click += async (_, _) => await OpenChatAsync();
        _inviteFriend.Click += async (_, _) => await InviteAsync();
        _saveComment.Click += async (_, _) => await SaveCommentAsync();
        _applyMemberRole.Click += async (_, _) => await ApplyMemberRoleAsync();
        _viewMemberProfile.Click += async (_, _) =>
        {
            if (_pid is { } pid && SelectedMemberFriend() is { } friend)
                await FriendProfileDialog.ShowAsync(XamlRoot, pid, friend, _settings, _currentPid, _gameRunning, _openMessage);
        };
        _messageMember.Click += (_, _) =>
        {
            if (SelectedMemberFriend() is { } friend) _openMessage(friend);
        };
        _groups.SelectionChanged += (_, _) => RefreshActions();
        _groups.SelectionChanged += (_, _) => RefreshGroupEditors();
        _members.SelectionChanged += (_, _) => RefreshMemberRoles();
        _memberRole.SelectionChanged += (_, _) => RefreshActions();
        _friends.SelectionChanged += (_, _) => RefreshActions();
        _invites.SelectionChanged += (_, _) => RefreshActions();
        Apply(null, null, null);
    }

    internal void Apply(int? pid, string? profile, PolSocialSnapshot? snapshot)
    {
        _pid = pid;
        _profile = profile;
        if (!string.Equals(_rememberedProfile, profile, StringComparison.Ordinal))
        {
            _rememberedProfile = profile;
            _answeredInvites.Clear();
            _acks.Clear();
        }
        _snapshot = snapshot;
        if (snapshot is not null) _answeredInvites.UnionWith(snapshot.AnsweredInGame);
        FlushAcks();
        _status.Text = pid is null ? "Log in to PlayOnline to see friend groups."
            : snapshot is null ? "Loading friend groups..."
            : _gameRunning() ? "Group changes are unavailable while the game is running."
            : snapshot.GameWrites is not null ? "Group changes are unavailable while the game is running."
            : snapshot is { HandleJob.State: "working", HandleOp: "switch" } ? "Wait for the handle switch to finish before changing groups."
            : "";
        _create.IsEnabled = CanEdit && (snapshot?.GroupList.Count(g => g.MyRole != GroupRole.Invited) ?? 0) < PolLimits.MaxGroups;
        var oldMember = (_members.SelectedItem as MemberRow)?.Member.Key;
        var oldGroup = (_groups.SelectedItem as GroupRow)?.Group.Id;
        var groups = snapshot?.GroupList.Select(g => new GroupRow(g)).ToArray() ?? [];
        if (_groups.ItemsSource is not GroupRow[] currentGroups || !SameGroups(currentGroups, groups))
        {
            _groups.ItemsSource = groups;
            if (oldGroup is not null) _groups.SelectedItem = groups.FirstOrDefault(g => g.Group.Id == oldGroup);
        }
        _emptyGroups.Visibility = pid is not null && snapshot is not null && groups.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
        RefreshMembers(oldMember);
        var oldInvite = (_invites.SelectedItem as InviteRow)?.Message.Mid;
        var invites = snapshot?.Messages.Where(m => m.Kind == PolMessage.KindGroupInvite && m.HasBody && m.Mid > 0 && !_answeredInvites.Contains(m.Mid))
            .DistinctBy(m => m.Mid).OrderByDescending(m => m.Time).Select(m => new InviteRow(m)).ToArray() ?? [];
        if (_invites.ItemsSource is not InviteRow[] currentInvites || !currentInvites.SequenceEqual(invites))
        {
            _invites.ItemsSource = invites;
            if (oldInvite is not null) _invites.SelectedItem = invites.FirstOrDefault(i => i.Message.Mid == oldInvite);
        }
        _emptyInvites.Visibility = pid is not null && snapshot is not null && invites.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
        PendingInvitationCountChanged?.Invoke();
        var oldFriend = (_friends.SelectedItem as FriendRow)?.Friend.Key;
        var friends = snapshot?.Friends.Where(f => !f.IsMe && !f.Pending && f.Key.Length > 0)
            .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => new FriendRow(f)).ToArray() ?? [];
        if (_friends.ItemsSource is not FriendRow[] currentFriends || !currentFriends.SequenceEqual(friends))
        {
            _friends.ItemsSource = friends;
            if (oldFriend is not null) _friends.SelectedItem = friends.FirstOrDefault(f => f.Friend.Key == oldFriend);
        }
        RefreshActions();
        RefreshGroupEditors();
    }

    private static bool SameGroups(IReadOnlyList<GroupRow> a, IReadOnlyList<GroupRow> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => pair.First.Group.Id == pair.Second.Group.Id
            && pair.First.Group.Name == pair.Second.Group.Name
            && pair.First.Group.MyRole == pair.Second.Group.MyRole
            && pair.First.Group.Members.SequenceEqual(pair.Second.Group.Members));

    private bool CanEdit => _pid is not null && !_gameRunning() && _snapshot is { GameWrites: null } snapshot
        && !(snapshot.HandleJob.State == "working" && snapshot.HandleOp == "switch");

    private void RefreshActions()
    {
        var group = (_groups.SelectedItem as GroupRow)?.Group;
        var invite = (_invites.SelectedItem as InviteRow)?.Message;
        _leave.IsEnabled = !_busy && CanEdit && group is { MyRole: not GroupRole.Master and not GroupRole.Invited };
        _disband.IsEnabled = !_busy && CanEdit && group is { MyRole: GroupRole.Master };
        _chat.IsEnabled = !_busy && GroupChatBlocked() is null && _pid is not null && _profile is not null
            && group is { MyRole: GroupRole.Member or GroupRole.SubMaster or GroupRole.Master };
        _inviteFriend.IsEnabled = !_busy && CanEdit && group is { MyRole: GroupRole.SubMaster or GroupRole.Master }
            && (_friends.SelectedItem is FriendRow selectedFriend && !group.Members.Any(m => m.Key == selectedFriend.Friend.Key));
        _saveComment.IsEnabled = !_busy && CanEdit && group is { MyRole: GroupRole.Member or GroupRole.SubMaster or GroupRole.Master }
            && PolCharacters.All(_comment.Text);
        _applyMemberRole.IsEnabled = !_busy && CanEdit && group is not null && _members.SelectedItem is MemberRow
            && _memberRole.SelectedItem is RoleChoice role && role.Role != GroupRole.None;
        _accept.IsEnabled = _decline.IsEnabled = !_busy && CanEdit && invite is not null;
    }

    private void RefreshGroupEditors()
    {
        var group = (_groups.SelectedItem as GroupRow)?.Group;
        _selectedTitle.Text = group?.Name ?? (_groups.Items.Count == 0 ? "No group selected" : "Select a group to manage");
        if (group is null) { _commentGroupId = null; _comment.Text = ""; RefreshActions(); return; }
        if (!string.Equals(_commentGroupId, group.Id, StringComparison.OrdinalIgnoreCase))
        {
            _commentGroupId = group.Id;
            _comment.Text = group.Members.FirstOrDefault(m => m.Me || m.Mine)?.Comment ?? "";
        }
        RefreshActions();
    }

    private void RefreshMembers(string? keepKey)
    {
        var group = (_groups.SelectedItem as GroupRow)?.Group;
        var members = group?.Members.OrderByDescending(m => m.Role).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(m => new MemberRow(m)).ToArray() ?? [];
        if (_members.ItemsSource is not MemberRow[] current
            || !current.Select(row => row.Member).SequenceEqual(members.Select(row => row.Member)))
        {
            _members.ItemsSource = members;
            if (_settings.DetectedRegion is { } region
                && PolPaths.TryGetInstallFolder(region, GameProduct.Viewer) is { } viewer)
                _ = LoadMemberAvatarsAsync(members, viewer);
            if (keepKey is not null) _members.SelectedItem = members.FirstOrDefault(m => m.Member.Key == keepKey);
        }
        RefreshMemberRoles();
    }

    private async Task LoadMemberAvatarsAsync(MemberRow[] members, string viewer)
    {
        var updated = await Task.WhenAll(members.Select(async row => row with
        {
            Avatar = await ProfilePictureLoader.LoadAsync(viewer, row.Member.ProfilePictureId),
        }));
        if (_members.ItemsSource is not MemberRow[] current || !current.SequenceEqual(members)) return;
        var selectedKey = (_members.SelectedItem as MemberRow)?.Member.Key;
        _members.ItemsSource = updated;
        if (selectedKey is not null) _members.SelectedItem = updated.FirstOrDefault(row => row.Member.Key == selectedKey);
    }

    private void RefreshMemberRoles()
    {
        var group = (_groups.SelectedItem as GroupRow)?.Group;
        var member = (_members.SelectedItem as MemberRow)?.Member;
        var choices = new List<RoleChoice>();
        if (group is { } g && member is { Me: false } m)
        {
            if (g.MyRole is GroupRole.Master or GroupRole.SubMaster && m.Role != GroupRole.Master) choices.Add(new("Remove from group", GroupRole.Remove));
            if (g.MyRole == GroupRole.Master && m.Role is GroupRole.Member or GroupRole.SubMaster) choices.Add(new("Make group master", GroupRole.Master));
            if (g.MyRole == GroupRole.Master && m.Role == GroupRole.Member) choices.Add(new("Make sub-master", GroupRole.SubMaster));
            if (g.MyRole == GroupRole.Master && m.Role == GroupRole.SubMaster) choices.Add(new("Relieve sub-master", GroupRole.Member));
        }
        _memberRole.ItemsSource = choices;
        _memberRole.DisplayMemberPath = "Label";
        _memberRole.SelectedIndex = choices.Count > 0 ? 0 : -1;
        var friend = SelectedMemberFriend();
        _viewMemberProfile.IsEnabled = friend is not null && !_gameRunning() && _pid is not null && _snapshot is { GameWrites: null };
        _messageMember.IsEnabled = friend is { Pending: false, IsMe: false } && _snapshot is { FriendsLoaded: true };
        RefreshActions();
    }

    private PolFriend? SelectedMemberFriend() => (_members.SelectedItem as MemberRow)?.Member is { Key.Length: > 0 } member
        ? _snapshot?.Friends.FirstOrDefault(friend => !friend.Pending && !friend.IsMe && friend.Key == member.Key && friend.Row >= 0)
        : null;

    private async Task ApplyMemberRoleAsync()
    {
        if (!CanEdit || _pid is not { } pid || (_groups.SelectedItem as GroupRow)?.Group is not { } group
            || (_members.SelectedItem as MemberRow)?.Member is not { } member
            || (_memberRole.SelectedItem as RoleChoice) is not { } role) return;
        if (role.Role is GroupRole.Remove or GroupRole.Master)
        {
            var title = role.Role == GroupRole.Remove ? "Remove group member" : "Change group master";
            var prompt = role.Role == GroupRole.Remove ? $"Remove {member.Name} from \"{group.Name}\"?" : $"Make {member.Name} the master of \"{group.Name}\"?";
            if (!await MessageDialog.ConfirmAsync(XamlRoot, title, prompt, role.Label, safeDefault: true)) return;
        }
        if (_pid != pid || _snapshot is not { } latest
            || !latest.GroupList.Any(g => g.Id == group.Id && g.Members.Any(m => m.Key == member.Key && m.Index == member.Index))) return;
        await RunGroupRequestAsync(pid, (p, t) => SocialRequests.SetMemberRole(p, t, group.Id, member.Index, role.Role, member.Key), "Updating the group member...", "Group membership updated.");
    }

    private async Task OpenChatAsync()
    {
        if (GroupChatBlocked() is not null || _pid is not { } pid || _profile is not { Length: > 0 } profile
            || (_groups.SelectedItem as GroupRow)?.Group is not { } group) return;
        await GroupChatDialog.ShowAsync(XamlRoot, pid, profile, group, _settings, () => GroupChatBlocked(pid, profile),
            line => GroupChatLineReceived?.Invoke(group.Name, line));
    }

    private string? GroupChatBlocked(int? expectedPid = null, string? expectedProfile = null)
    {
        if (expectedPid is not null && _pid != expectedPid) return "Your PlayOnline session ended.";
        if (expectedProfile is not null && !string.Equals(_profile, expectedProfile, StringComparison.Ordinal))
            return "Your PlayOnline session ended.";
        if (_gameRunning()) return "Group chat is unavailable while FINAL FANTASY XI is running.";
        if (_multiRunning()) return "Wait for Provenance to finish starting your accounts before sending group chat messages.";
        if (_snapshot is { HandleJob.State: "working", HandleOp: "switch" }) return "Wait for the handle switch to finish.";
        return null;
    }

    private async Task InviteAsync()
    {
        if (!CanEdit || _pid is not { } pid || _snapshot is not { } snapshot
            || (_groups.SelectedItem as GroupRow)?.Group is not { MyRole: GroupRole.SubMaster or GroupRole.Master } group
            || (_friends.SelectedItem as FriendRow)?.Friend is not { } friend) return;
        if (group.Members.Count >= PolLimits.MaxGroupMembers) { _status.Text = HookFailures.Groups.Full; return; }
        if (group.Members.Any(m => m.Key.Length > 0 && m.Key == friend.Key)) { _status.Text = "That friend is already a group member or invitee."; return; }
        if (_pid != pid || !snapshot.Friends.Any(f => f.Key == friend.Key && f.Row == friend.Row)) return;
        var subject = "Would you like to join a friend group?";
        var text = $"Would you like to join the group \"{group.Name}\"?";
        var token = HookFiles.NewToken();
        await RunGroupRequestAsync(pid, (p, t) => SocialRequests.InviteToGroup(p, t, group.Id, friend.Row, subject, text, friend.Key),
            $"Sending an invitation to {friend.Name}...", $"Invitation sent to {friend.Name}.", token);
    }

    private async Task SaveCommentAsync()
    {
        if (!CanEdit || _pid is not { } pid || (_groups.SelectedItem as GroupRow)?.Group is not { } group) return;
        var text = _comment.Text.Trim();
        if (!PolCharacters.All(text)) { _status.Text = PolCharacters.CantSend; return; }
        await RunGroupRequestAsync(pid, (p, t) => SocialRequests.SetGroupComment(p, t, group.Id, text), "Saving your group comment...", "Group comment saved.");
    }

    private async Task CreateAsync()
    {
        if (!CanEdit || _pid is not { } pid || _snapshot is not { } before) return;
        if (before.GroupList.Count(g => g.MyRole != GroupRole.Invited) >= PolLimits.MaxGroups)
        {
            _status.Text = HookFailures.Groups.TooManyGroups;
            return;
        }
        var nameBox = new TextBox { Header = "Group name", MaxLength = PolLimits.GroupName };
        var dialog = new ContentDialog
        {
            Title = "Create a friend group",
            Content = nameBox,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var name = nameBox.Text.Trim();
        var problem = !PolCharacters.All(name) ? PolCharacters.CantSend
            : ShiftJis.ByteCount(PolCharacters.FullWidth(name)) > PolLimits.GroupName
                ? "Group names can be up to 20 English letters, or 10 Japanese characters."
                : null;
        if (problem is not null)
        {
            _status.Text = problem;
            return;
        }
        await RunGroupRequestAsync(pid, (p, t) => SocialRequests.CreateGroup(p, t, name), "Creating the group...", "Group created.");
    }

    private async Task LeaveAsync()
    {
        if (!CanEdit || _pid is not { } pid || (_groups.SelectedItem as GroupRow)?.Group is not { } group) return;
        if (!await MessageDialog.ConfirmAsync(XamlRoot, "Leave group", $"Leave \"{group.Name}\"?", "Leave", safeDefault: true)) return;
        await RunGroupRequestAsync(pid, (p, t) => SocialRequests.LeaveGroup(p, t, group.Id), "Leaving the group...", $"You left {group.Name}.");
    }

    private async Task DisbandAsync()
    {
        if (!CanEdit || _pid is not { } pid || (_groups.SelectedItem as GroupRow)?.Group is not { MyRole: GroupRole.Master } group) return;
        if (!await MessageDialog.ConfirmAsync(XamlRoot, "Disband group", $"Disband \"{group.Name}\" for everyone?", "Disband", safeDefault: true)) return;
        await RunGroupRequestAsync(pid, (p, t) => SocialRequests.DisbandGroup(p, t, group.Id), "Disbanding the group...", $"{group.Name} was disbanded.");
    }

    private async Task AnswerAsync(bool accept)
    {
        if (!CanEdit || _pid is not { } pid || (_invites.SelectedItem as InviteRow)?.Message is not { } message) return;
        if (!await MessageDialog.ConfirmAsync(XamlRoot, "Group invitation", $"{(accept ? "Accept" : "Decline")} the group invitation from {message.From}?", accept ? "Accept" : "Decline", safeDefault: !accept)) return;
        var token = HookFiles.NewToken();
        var subject = accept ? "Group registration accepted" : "Group registration declined";
        await RunGroupRequestAsync(pid, (p, t) => SocialRequests.AnswerGroupInvite(p, t, accept, message.Mid, subject), "Sending your answer...", accept ? "Group invitation accepted." : "Group invitation declined.", token,
            () =>
            {
                _answeredInvites.Add(message.Mid);
                _acks.Add(message.Mid);
                FlushAcks();
                RefreshInvites();
            });
    }

    private void RefreshInvites()
    {
        var selected = (_invites.SelectedItem as InviteRow)?.Message.Mid;
        var invites = _snapshot?.Messages.Where(m => m.Kind == PolMessage.KindGroupInvite && m.HasBody && m.Mid > 0 && !_answeredInvites.Contains(m.Mid))
            .DistinctBy(m => m.Mid).OrderByDescending(m => m.Time).Select(m => new InviteRow(m)).ToArray() ?? [];
        _invites.ItemsSource = invites;
        if (selected is not null) _invites.SelectedItem = invites.FirstOrDefault(i => i.Message.Mid == selected);
        RefreshActions();
        PendingInvitationCountChanged?.Invoke();
    }

    private void FlushAcks()
    {
        if (_pid is { } pid && _acks.Count > 0 && SocialRequests.Ack(pid, _acks)) _acks.Clear();
    }

    private async Task RunGroupRequestAsync(int pid, Func<int, string, bool> send, string pending, string done, string? token = null, Action? onDone = null)
    {
        if (_busy || !CanEdit || _pid != pid) return;
        _busy = true;
        RefreshActions();
        try
        {
            token ??= HookFiles.NewToken();
            // Group operations report through groupJob; invitation responses are mail sends.
            if (!send(pid, token)) { _status.Text = HookFailures.RequestWriteFailed; return; }
            _status.Text = pending;
            var until = DateTime.UtcNow + HookLimits.Group;
            while (_pid == pid && DateTime.UtcNow < until)
            {
                var latest = SocialSnapshotFiles.TryRead(pid);
                if (latest?.GroupJob.Token == token && latest.GroupJob.State is "done" or "ok" or "sent" or "saved")
                {
                    _status.Text = done;
                    onDone?.Invoke();
                    return;
                }
                if (latest?.SendStateFor(token) is "sent" or "saved") { _status.Text = done; onDone?.Invoke(); return; }
                var state = latest?.GroupJob.Token == token ? latest.GroupJob.State : latest?.SendStateFor(token);
                if (state?.StartsWith("failed", StringComparison.Ordinal) == true)
                {
                    _status.Text = HookFailures.ChangeRejected(SocialRequests.FailReason(state));
                    return;
                }
                await Task.Delay(250);
            }
            if (_pid == pid) _status.Text = HookFailures.Groups.NoAnswer;

        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't update PlayOnline friend groups");
            _status.Text = "Provenance couldn't finish the group change.";
        }
        finally
        {
            _busy = false;
            RefreshActions();
        }
    }

    private sealed record GroupRow(PolGroup Group)
    {
        public string Label => $"{Group.Name} · {Group.Members.Count} members · {Group.MyRole}";
    }

    private sealed record InviteRow(PolMessage Message)
    {
        public string Label => Message.When is { } when ? $"{Message.From} · {when:g}" : Message.From;
    }

    private sealed record FriendRow(PolFriend Friend)
    {
        public string Label => Friend.Name;
    }

    private sealed record MemberRow(PolGroupMember Member, ImageSource? Avatar = null)
    {
        public string Label => $"{Member.Name} · {Member.Role}{(Member.Me ? " · You" : "")}";
    }

    private sealed record RoleChoice(string Label, GroupRole Role);
}

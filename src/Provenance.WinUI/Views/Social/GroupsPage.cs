using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Social;
using Provenance.Common.Settings;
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
    private readonly ListView _members = new() { DisplayMemberPath = "Label", Height = 150 };
    private readonly ComboBox _memberRole = new() { PlaceholderText = "Member action" };
    private readonly Button _applyMemberRole = new() { Content = "Apply member action" };
    private readonly Button _viewMemberProfile = new() { Content = "View member profile" };
    private readonly Button _messageMember = new() { Content = "Send message" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly HashSet<int> _answeredInvites = [];
    private readonly HashSet<int> _acks = [];
    private readonly SettingsService _settings;
    private readonly Func<bool> _gameRunning;
    private readonly Func<int?> _currentPid;
    private readonly Action<PolFriend> _openMessage;
    private PolSocialSnapshot? _snapshot;
    private int? _pid;
    private string? _profile;
    private string? _rememberedProfile;
    private string? _commentGroupId;
    private bool _busy;

    internal event Action<string, GroupChatEntry>? GroupChatLineReceived;

    internal GroupsPage(SettingsService settings, Func<bool> gameRunning, Func<int?> currentPid, Action<PolFriend> openMessage)
    {
        _settings = settings;
        _gameRunning = gameRunning;
        _currentPid = currentPid;
        _openMessage = openMessage;
        AutomationProperties.SetName(_groups, "PlayOnline friend groups");
        AutomationProperties.SetName(_invites, "Friend group invitations");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_create);
        actions.Children.Add(_leave);
        actions.Children.Add(_disband);
        actions.Children.Add(_chat);
        actions.Children.Add(_friends);
        actions.Children.Add(_inviteFriend);
        actions.Children.Add(_comment);
        actions.Children.Add(_saveComment);
        var groupPanel = new StackPanel { Spacing = 8 };
        groupPanel.Children.Add(new TextBlock { Text = "Friend groups", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        groupPanel.Children.Add(actions);
        groupPanel.Children.Add(_groups);
        groupPanel.Children.Add(new TextBlock { Text = "Members" });
        groupPanel.Children.Add(_members);
        var memberActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        memberActions.Children.Add(_memberRole);
        memberActions.Children.Add(_applyMemberRole);
        memberActions.Children.Add(_viewMemberProfile);
        memberActions.Children.Add(_messageMember);
        groupPanel.Children.Add(memberActions);
        var inviteActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        inviteActions.Children.Add(_accept);
        inviteActions.Children.Add(_decline);
        var invitePanel = new StackPanel { Spacing = 8 };
        invitePanel.Children.Add(new TextBlock { Text = "Invitations", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        invitePanel.Children.Add(_invites);
        invitePanel.Children.Add(inviteActions);
        var layout = new Grid { RowSpacing = 16 };
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(groupPanel, 0);
        Grid.SetRow(invitePanel, 1);
        Grid.SetRow(_status, 2);
        layout.Children.Add(groupPanel);
        layout.Children.Add(invitePanel);
        layout.Children.Add(_status);
        Content = layout;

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
            : snapshot.GameWrites is not null ? "Group changes are unavailable while the game is running."
            : "";
        _create.IsEnabled = CanEdit && (snapshot?.GroupList.Count(g => g.MyRole != GroupRole.Invited) ?? 0) < PolLimits.MaxGroups;
        var oldGroup = (_groups.SelectedItem as GroupRow)?.Group.Id;
        var oldMember = (_members.SelectedItem as MemberRow)?.Member.Key;
        var groups = snapshot?.GroupList.Select(g => new GroupRow(g)).ToArray() ?? [];
        if (_groups.ItemsSource is not GroupRow[] currentGroups || !SameGroups(currentGroups, groups))
        {
            _groups.ItemsSource = groups;
            if (oldGroup is not null) _groups.SelectedItem = groups.FirstOrDefault(g => g.Group.Id == oldGroup);
        }
        RefreshMembers(oldMember);
        var oldInvite = (_invites.SelectedItem as InviteRow)?.Message.Mid;
        var invites = snapshot?.Messages.Where(m => m.Kind == PolMessage.KindGroupInvite && m.HasBody && m.Mid > 0 && !_answeredInvites.Contains(m.Mid))
            .DistinctBy(m => m.Mid).OrderByDescending(m => m.Time).Select(m => new InviteRow(m)).ToArray() ?? [];
        if (_invites.ItemsSource is not InviteRow[] currentInvites || !currentInvites.SequenceEqual(invites))
        {
            _invites.ItemsSource = invites;
            if (oldInvite is not null) _invites.SelectedItem = invites.FirstOrDefault(i => i.Message.Mid == oldInvite);
        }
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

    private bool CanEdit => _pid is not null && _snapshot is { GameWrites: null };

    private void RefreshActions()
    {
        var group = (_groups.SelectedItem as GroupRow)?.Group;
        var invite = (_invites.SelectedItem as InviteRow)?.Message;
        _leave.IsEnabled = !_busy && CanEdit && group is { MyRole: not GroupRole.Master and not GroupRole.Invited };
        _disband.IsEnabled = !_busy && CanEdit && group is { MyRole: GroupRole.Master };
        _chat.IsEnabled = !_busy && _pid is not null && _profile is not null && group is { MyRole: GroupRole.Member or GroupRole.SubMaster or GroupRole.Master };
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
        if (_members.ItemsSource is not MemberRow[] current || !current.SequenceEqual(members))
        {
            _members.ItemsSource = members;
            if (keepKey is not null) _members.SelectedItem = members.FirstOrDefault(m => m.Member.Key == keepKey);
        }
        RefreshMemberRoles();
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
        if (_pid is not { } pid || _profile is not { Length: > 0 } profile || (_groups.SelectedItem as GroupRow)?.Group is not { } group) return;
        await GroupChatDialog.ShowAsync(XamlRoot, pid, profile, group,
            line => GroupChatLineReceived?.Invoke(group.Name, line));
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

    private sealed record MemberRow(PolGroupMember Member)
    {
        public string Label => $"{Member.Name} · {Member.Role}{(Member.Me ? " · You" : "")}";
    }

    private sealed record RoleChoice(string Label, GroupRole Role);
}

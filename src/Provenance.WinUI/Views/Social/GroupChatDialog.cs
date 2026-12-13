using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Social;
using Provenance.Common.Settings;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Services;
using Provenance.WinUI.Views.Dialogs;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class GroupChatDialog : Window
{
    private sealed record LineRow(GroupChatEntry Entry, string Label);
    private sealed record MemberRow(string Name, string Note)
    {
        public string Label => string.IsNullOrWhiteSpace(Note) ? Name : $"{Name} · {Note}";
    }
    private static readonly Dictionary<string, GroupChatDialog> Open = new(StringComparer.OrdinalIgnoreCase);
    private readonly XamlRoot _root;
    private readonly int _pid;
    private readonly string _profileId;
    private readonly PolGroup _group;
    private readonly GroupChatLog _log;
    private readonly SettingsService _settings;
    private readonly ViewerResources _viewer;
    private readonly ListView _lines = new();
    private readonly ListView _members = new() { Width = 190, SelectionMode = ListViewSelectionMode.None, DisplayMemberPath = "Label" };
    private readonly TextBox _compose = new() { PlaceholderText = "Write a group message", AcceptsReturn = false, MaxLength = GroupChatFiles.MaxText, IsEnabled = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _send = new() { Content = "Send", IsEnabled = false };
    private readonly Button _hide = new() { Content = "Hide" };
    private readonly Button _exit = new() { Content = "Exit group chat" };
    private readonly Button _delete = new() { Content = "Delete selected message" };
    private readonly Button _clear = new() { Content = "Clear chat" };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly ChatSendGate _sendGate = new(HookLimits.GroupChatLine);
    private string? _joinToken;
    private string? _sendToken;
    private long _seen;
    private bool _joined;
    private bool _quiet;
    private bool _active;
    private string _myHandle = "";
    private readonly Action<GroupChatEntry> _lineReceived;
    private readonly Func<string?> _sendBlocked;
    private string? _lastBlockedNotice;

    private GroupChatDialog(XamlRoot root, int pid, string profileId, PolGroup group, SettingsService settings,
                            Func<string?> sendBlocked, Action<GroupChatEntry> lineReceived)
    {
        _lineReceived = lineReceived;
        _sendBlocked = sendBlocked;
        _root = root;
        _pid = pid;
        _profileId = profileId;
        _group = group;
        _settings = settings;
        _viewer = new ViewerResources(settings);
        _log = new GroupChatLog(profileId);
        FluentSurface.Accent(_send);
        Title = $"Group Chat - {group.Name}";
        _lines.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <TextBlock Text="{Binding Label}" TextWrapping="Wrap" Padding="2" />
            </DataTemplate>
            """);
        var layout = new Grid { RowSpacing = 10, ColumnSpacing = 10, MinWidth = 620, MinHeight = 420, Padding = new Thickness(16) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = group.Name, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] },
                new TextBlock { Text = "PlayOnline group chat", Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] },
            },
        });
        var windowActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        windowActions.Children.Add(_hide);
        windowActions.Children.Add(_exit);
        Grid.SetColumn(windowActions, 1);
        header.Children.Add(windowActions);
        Grid.SetColumnSpan(header, 2);
        layout.Children.Add(header);
        var composer = new Grid { ColumnSpacing = 8 };
        composer.ColumnDefinitions.Add(new ColumnDefinition());
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        composer.Children.Add(_compose);
        Grid.SetColumn(_send, 1);
        composer.Children.Add(_send);
        var messageActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        messageActions.Children.Add(_delete);
        messageActions.Children.Add(_clear);
        Grid.SetRow(messageActions, 2);
        layout.Children.Add(messageActions);
        Grid.SetRow(composer, 4);
        layout.Children.Add(composer);
        var messageCard = FluentSurface.Card(_lines, new Thickness(4));
        Grid.SetRow(messageCard, 1);
        layout.Children.Add(messageCard);
        var membersPanel = new Grid { RowSpacing = 8 };
        membersPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        membersPanel.RowDefinitions.Add(new RowDefinition());
        membersPanel.Children.Add(new TextBlock { Text = "Members", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        Grid.SetRow(_members, 1);
        membersPanel.Children.Add(_members);
        var membersCard = FluentSurface.Card(membersPanel, new Thickness(8));
        Grid.SetRow(membersCard, 1);
        Grid.SetRowSpan(membersCard, 4);
        Grid.SetColumn(membersCard, 1);
        layout.Children.Add(membersCard);
        Grid.SetRow(_status, 3);
        layout.Children.Add(_status);
        Content = layout;
        _lines.ItemsSource = _log.Lines(group.Id).Select(FormatLine).ToArray();
        _send.Click += (_, _) => Send();
        _hide.Click += (_, _) => AppWindow.Hide();
        _exit.Click += async (_, _) => await ExitAsync();
        _delete.Click += (_, _) => DeleteSelected();
        _clear.Click += async (_, _) => await ClearAsync();
        _lines.SelectionChanged += (_, _) => RefreshActions();
        _compose.TextChanged += (_, _) => RefreshSendActions();
        _compose.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Send(); } };
        _timer.Tick += (_, _) => Poll();
        WindowPlacement.RestoreAndTrack(this, settings, "group-chat", 620, 420);
        Activated += (_, args) => _active = args.WindowActivationState != WindowActivationState.Deactivated;
        AppWindow.Closing += (_, args) =>
        {
            if (_quiet) return;
            args.Cancel = true;
            AppWindow.Hide();
        };
        Closed += (_, _) =>
        {
            if (Open.TryGetValue(_profileId, out var current) && ReferenceEquals(current, this))
                Open.Remove(_profileId);
            Stop();
        };
        StartJoin();
        RefreshActions();
    }

    internal static Task ShowAsync(XamlRoot root, int pid, string profileId, PolGroup group, SettingsService settings,
                                   Func<string?> sendBlocked, Action<GroupChatEntry> lineReceived)
    {
        if (Open.TryGetValue(profileId, out var existing))
        {
            if (string.Equals(existing._group.Id, group.Id, StringComparison.OrdinalIgnoreCase))
            {
                existing.Activate();
                return Task.CompletedTask;
            }
            existing.CloseQuietly();
        }
        var dialog = new GroupChatDialog(root, pid, profileId, group, settings, sendBlocked, lineReceived);
        Open[profileId] = dialog;
        dialog.Activate();
        return Task.CompletedTask;
    }

    internal static void CloseAll()
    {
        foreach (var window in Open.Values.ToArray()) window.CloseQuietly();
        Open.Clear();
    }

    private void CloseQuietly()
    {
        _quiet = true;
        Stop();
        Close();
    }

    private void StartJoin()
    {
        var me = _group.Members.FirstOrDefault(m => m.Mine) ?? _group.Members.FirstOrDefault(m => m.Me);
        _joinToken = HookFiles.NewToken();
        if (!GroupChatFiles.Join(_pid, _joinToken, _group.Id, me?.Slot is >= 0 and var slot ? slot : 0, me?.Hid ?? ""))
        {
            _status.Text = HookFailures.RequestWriteFailed;
            _send.IsEnabled = false;
            return;
        }
        _seen = SocialSnapshotFiles.TryRead(_pid)?.GroupChat?.LineSeq ?? 0;
        foreach (var line in GroupChatFiles.TryReadLines(_pid)?.After(_seen) ?? []) _seen = Math.Max(_seen, line.Seq);
        _status.Text = "Joining group chat...";
        _timer.Start();
    }

    private void Poll()
    {
        try
        {
            var oldStatus = _status.Text;
            var snapshot = SocialSnapshotFiles.TryRead(_pid);
            var blocked = _sendBlocked();
            if (blocked == "Your PlayOnline session ended." || blocked == "Group chat is unavailable while FINAL FANTASY XI is running.")
            {
                CloseQuietly();
                return;
            }
            if (!string.IsNullOrWhiteSpace(snapshot?.MyHandle)) _myHandle = snapshot.MyHandle;
            if (snapshot?.GroupList.FirstOrDefault(group => string.Equals(group.Id, _group.Id, StringComparison.OrdinalIgnoreCase)) is { } group)
            {
                _members.ItemsSource = group.Members
                    .Where(member => member.Me || member.InChat)
                    .OrderByDescending(member => member.Mine || member.Me)
                    .ThenBy(member => member.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(member => new MemberRow(PolCharacters.Keep(member.Name, newlines: false),
                        member.Mine || member.Me ? "You" : ""))
                    .ToArray();
                Title = $"Group Chat - {group.Name} ({_members.Items.Count})";
            }
            var chat = snapshot?.GroupChat;
            if (chat is { } currentChat && currentChat.Job.Token == _joinToken)
            {
                switch (currentChat.Job.State)
                {
                    case "in":
                        _joined = true;
                        _status.Text = "Connected";
                        break;
                    case "joining": break;
                    case "left": case "left:handle": case "lost":
                        _status.Text = "You left the group chat.";
                        _joined = false;
                        break;
                    case "gone": case "removed":
                        _status.Text = "You are no longer a member of this group.";
                        _joined = false;
                        break;
                    default:
                        if (chat.Job.State.StartsWith("failed", StringComparison.Ordinal))
                        {
                            _status.Text = chat.Job.State switch
                            {
                                "failed:busy" => HookFailures.GroupChat.Busy,
                                "failed:not a member" or "failed:no such group" => HookFailures.GroupChat.NotMember,
                                "failed:handle changing" => HookFailures.GroupChat.JoinHandleChanging,
                                "failed:handle" or "failed:list changed" => HookFailures.GroupChat.HandlesChanged,
                                _ => HookFailures.GroupChat.JoinFailed,
                            };
                            _joined = false;
                        }
                        break;
                }
            }
            if (snapshot?.GroupChat?.Job.State == "in") ReadLines(snapshot.GroupChat);
            SettleSend(snapshot?.GroupChat?.SendJob.Token, snapshot?.GroupChat?.SendJob.State);
            if (_lastBlockedNotice is not null && oldStatus == _lastBlockedNotice && _sendBlocked() is null)
                _status.Text = _joined ? "Connected" : oldStatus;
            RefreshSendActions();
            RefreshActions();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't refresh group chat");
            SettleSend(null, null);
        }
    }

    private void ReadLines(GroupChatSnapshot chat)
    {
        if (chat.LineSeq <= _seen || GroupChatFiles.TryReadLines(_pid) is not { } file
            || !string.Equals(file.Group, _group.Id, StringComparison.OrdinalIgnoreCase)) return;
        var fresh = file.After(_seen);
        if (fresh.Count == 0) return;
        _seen = fresh[^1].Seq;
        var entries = fresh.Select(GroupChatEntry.From).ToArray();
        _log.Add(_group.Id, entries);
        foreach (var entry in entries.Where(entry => !entry.Me && !_active))
            _lineReceived(entry with { Text = _viewer.Filtered(entry.Text) });
        _lines.ItemsSource = _log.Lines(_group.Id).Select(FormatLine).ToArray();
        if (_lines.Items.Count > 0) _lines.ScrollIntoView(_lines.Items[^1]);
    }

    private void Send()
    {
        if (!_joined || !_sendGate.CanSend || _sendToken is not null || _sendBlocked() is not null || _compose.Text.Trim().Length == 0) return;
        var text = _compose.Text.Trim();
        if (!PolCharacters.All(text)) { _status.Text = HookFailures.GroupChat.Characters; return; }
        var token = HookFiles.NewToken();
        if (!GroupChatFiles.Send(_pid, token, text)) { _status.Text = HookFailures.GroupChat.SendFailed; return; }
        _sendToken = token;
        _sendGate.Sent(token, _compose.Text, DateTime.UtcNow);
        _compose.Text = "";
        _status.Text = "Sending...";
        RefreshSendActions();
    }

    private void RefreshSendActions()
    {
        var blocked = _sendBlocked();
        _lastBlockedNotice = blocked;
        if (blocked is not null) _status.Text = blocked;
        var canSend = _joined && _sendGate.CanSend && _sendToken is null && blocked is null;
        _compose.IsEnabled = canSend;
        _send.IsEnabled = canSend && _compose.Text.Trim().Length > 0;
    }

    private void SettleSend(string? hookToken, string? hookState)
    {
        if (_sendGate.Settle(hookToken, hookState, DateTime.UtcNow) is not { } result) return;
        _sendToken = null;
        _status.Text = result.State == "sent" || result.State.StartsWith("sent:", StringComparison.Ordinal)
            ? "Connected" : HookFailures.ForChatLine(result.State) ?? HookFailures.GroupChat.SendFailed;
        if (result.State == "sent:unechoed")
        {
            var mine = GroupChatEntry.Mine(_myHandle, result.Text);
            _log.Add(_group.Id, new[] { mine });
            _lines.ItemsSource = _log.Lines(_group.Id).Select(FormatLine).ToArray();
            if (_lines.Items.Count > 0) _lines.ScrollIntoView(_lines.Items[^1]);
        }
        else if (result.State != "sent" && _compose.Text.Length == 0)
        {
            _compose.Text = result.Text;
        }
        RefreshSendActions();
    }

    private void Stop()
    {
        _timer.Stop();
        _sendGate.Reset();
        _sendToken = null;
        _log.Flush();
        if (_joined) GroupChatFiles.Leave(_pid, HookFiles.NewToken());
        else if (_joinToken is { } token)
        {
            if (HookFiles.Withdraw(_pid, HookContract.Requests.GroupChatJoin) != Withdrawal.Withdrawn)
                GroupChatFiles.Leave(_pid, HookFiles.NewToken(), token);
        }
        _joined = false;
        _joinToken = null;
    }

    private LineRow FormatLine(GroupChatEntry entry) => new(entry,
        $"{(_settings.Current.ShowTimestamps ? entry.When.ToString("HH:mm") + "  " : "")}{entry.Name}: "
        + (entry.Me ? entry.Text : _viewer.Filtered(entry.Text)));

    private async Task ExitAsync()
    {
        if (!_joined && _joinToken is null)
        {
            AppWindow.Hide();
            return;
        }
        if (!await MessageDialog.ConfirmAsync(_root, "Exit group chat?",
                "Leave this group chat session? You can rejoin later, but won't receive messages until then.", "Exit", safeDefault: true)) return;
        _quiet = true;
        Stop();
        Close();
    }

    private void DeleteSelected()
    {
        if (_lines.SelectedItem is not LineRow row || !_log.Delete(_group.Id, row.Entry.Id)) return;
        _lines.ItemsSource = _log.Lines(_group.Id).Select(FormatLine).ToArray();
        RefreshActions();
    }

    private async Task ClearAsync()
    {
        if (_log.Lines(_group.Id).Count == 0) return;
        if (!await MessageDialog.ConfirmAsync(_root, "Clear group chat",
                $"Delete every line of the \"{_group.Name}\" group chat that Provenance has kept on this PC? This can't be undone.",
                "Delete", safeDefault: true)) return;
        if (_log.Clear(_group.Id)) _lines.ItemsSource = _log.Lines(_group.Id).Select(FormatLine).ToArray();
        RefreshActions();
    }

    private void RefreshActions()
    {
        _delete.IsEnabled = _lines.SelectedItem is LineRow;
        _clear.IsEnabled = _log.Lines(_group.Id).Count > 0;
        _exit.IsEnabled = _joined || _joinToken is not null;
    }

}

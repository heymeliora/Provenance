using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Social;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class GroupChatDialog : ContentDialog
{
    private readonly int _pid;
    private readonly PolGroup _group;
    private readonly GroupChatLog _log;
    private readonly ListView _lines = new() { SelectionMode = ListViewSelectionMode.None };
    private readonly TextBox _compose = new() { PlaceholderText = "Write a group message", AcceptsReturn = false, MaxLength = GroupChatFiles.MaxText };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _send = new() { Content = "Send" };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string? _joinToken;
    private string? _sendToken;
    private long _seen;
    private bool _joined;
    private readonly Action<GroupChatEntry> _lineReceived;

    private GroupChatDialog(XamlRoot root, int pid, string profileId, PolGroup group, Action<GroupChatEntry> lineReceived)
    {
        _lineReceived = lineReceived;
        XamlRoot = root;
        _pid = pid;
        _group = group;
        _log = new GroupChatLog(profileId);
        Title = group.Name;
        PrimaryButtonText = "Close";
        DefaultButton = ContentDialogButton.None;
        var layout = new Grid { RowSpacing = 8, MinWidth = 480, MinHeight = 420 };
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_lines, 0);
        Grid.SetRow(_status, 1);
        var composer = new Grid { ColumnSpacing = 8 };
        composer.ColumnDefinitions.Add(new ColumnDefinition());
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        composer.Children.Add(_compose);
        Grid.SetColumn(_send, 1);
        composer.Children.Add(_send);
        Grid.SetRow(composer, 2);
        layout.Children.Add(_lines);
        layout.Children.Add(_status);
        layout.Children.Add(composer);
        Content = layout;
        _lines.ItemsSource = _log.Lines(group.Id).Select(LineRow.From).ToArray();
        _send.Click += (_, _) => Send();
        _compose.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Send(); } };
        _timer.Tick += (_, _) => Poll();
        Closed += (_, _) => Stop();
        StartJoin();
    }

    internal static async Task ShowAsync(XamlRoot root, int pid, string profileId, PolGroup group, Action<GroupChatEntry> lineReceived)
    {
        var dialog = new GroupChatDialog(root, pid, profileId, group, lineReceived);
        await dialog.ShowAsync();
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
            var snapshot = SocialSnapshotFiles.TryRead(_pid);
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
                        _send.IsEnabled = false;
                        break;
                    case "gone": case "removed":
                        _status.Text = "You are no longer a member of this group.";
                        _send.IsEnabled = false;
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
                            _send.IsEnabled = false;
                        }
                        break;
                }
            }
            if (snapshot?.GroupChat?.Job.State == "in") ReadLines(snapshot.GroupChat);
            if (_sendToken is { } token && snapshot?.GroupChat?.SendJob.Token == token)
            {
                var state = snapshot.GroupChat.SendJob.State;
                if (state == "sent" || state == "sent:unechoed")
                {
                    _status.Text = "Connected";
                    _sendToken = null;
                    _send.IsEnabled = _joined;
                }
                else if (state.StartsWith("failed", StringComparison.Ordinal))
                {
                    _status.Text = HookFailures.ForChatLine(state) ?? HookFailures.GroupChat.SendFailed;
                    _sendToken = null;
                    _send.IsEnabled = _joined;
                }
            }
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't refresh group chat"); }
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
        foreach (var entry in entries.Where(entry => !entry.Me)) _lineReceived(entry);
        _lines.ItemsSource = _log.Lines(_group.Id).Select(LineRow.From).ToArray();
        if (_lines.Items.Count > 0) _lines.ScrollIntoView(_lines.Items[^1]);
    }

    private void Send()
    {
        if (!_joined || _sendToken is not null || _compose.Text.Trim().Length == 0) return;
        var text = _compose.Text.Trim();
        if (!PolCharacters.All(text)) { _status.Text = HookFailures.GroupChat.Characters; return; }
        var token = HookFiles.NewToken();
        if (!GroupChatFiles.Send(_pid, token, text)) { _status.Text = HookFailures.GroupChat.SendFailed; return; }
        _sendToken = token;
        _compose.Text = "";
        _send.IsEnabled = false;
        _status.Text = "Sending...";
    }

    private void Stop()
    {
        _timer.Stop();
        _log.Flush();
        if (_joined) GroupChatFiles.Leave(_pid, HookFiles.NewToken());
        else if (_joinToken is { } token)
        {
            if (HookFiles.Withdraw(_pid, HookContract.Requests.GroupChatJoin) != Withdrawal.Withdrawn)
                GroupChatFiles.Leave(_pid, HookFiles.NewToken(), token);
        }
    }

    private sealed record LineRow(string Label)
    {
        internal static LineRow From(GroupChatEntry entry) => new($"{entry.When:t}  {entry.Name}: {entry.Text}");
    }
}

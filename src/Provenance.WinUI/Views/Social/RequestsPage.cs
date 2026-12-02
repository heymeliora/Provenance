using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Hook;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class RequestsPage : UserControl
{
    private readonly ListView _list = new() { DisplayMemberPath = "Label" };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _accept = new() { Content = "Accept" };
    private readonly Button _decline = new() { Content = "Decline" };
    private readonly Button _ignore = new() { Content = "Decline and ignore" };
    private readonly HashSet<int> _answered = [];
    private readonly HashSet<int> _acks = [];
    private AnsweredRequests? _remembered;
    private PolSocialSnapshot? _snapshot;
    private int? _pid;
    private string? _profile;
    private bool _busy;

    internal RequestsPage()
    {
        AutomationProperties.SetName(_list, "Incoming friend requests");
        var panel = new Grid { RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(_status);
        Grid.SetRow(_list, 1);
        panel.Children.Add(_list);
        var bottom = new StackPanel { Spacing = 8 };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in new[] { _accept, _decline, _ignore }) actions.Children.Add(button);
        bottom.Children.Add(_detail);
        bottom.Children.Add(actions);
        Grid.SetRow(bottom, 2);
        panel.Children.Add(bottom);
        Content = panel;

        _list.SelectionChanged += (_, _) => RefreshActions();
        _accept.Click += async (_, _) => await AnswerAsync(RequestAnswer.Accept);
        _decline.Click += async (_, _) => await AnswerAsync(RequestAnswer.Decline);
        _ignore.Click += async (_, _) => await AnswerAsync(RequestAnswer.Ignore);
        Apply(null, null, null);
    }

    internal void Apply(int? pid, string? profile, PolSocialSnapshot? snapshot)
    {
        if (_pid != pid || _profile != profile)
        {
            _pid = pid;
            _profile = profile;
            _answered.Clear();
            _acks.Clear();
            _remembered?.Discard();
            _remembered = profile is null ? null : new AnsweredRequests(profile, null, DateTime.UtcNow);
            _status.Text = pid is null ? "Log in to PlayOnline to see incoming requests." : "";
        }
        else if (pid is null) _status.Text = "Log in to PlayOnline to see incoming requests.";
        _snapshot = snapshot;
        if (snapshot is not null)
        {
            _answered.UnionWith(snapshot.AnsweredInGame);
            foreach (var request in snapshot.Messages.Where(m => m.Kind == PolMessage.KindFriendRequest && m.Mid > 0 && m.HasBody))
                if (_remembered?.Has(request) == true && _answered.Add(request.Mid)) _acks.Add(request.Mid);
        }
        FlushAcks();
        RefreshList();
    }

    private void FlushAcks()
    {
        if (_pid is { } pid && _acks.Count > 0 && SocialRequests.Ack(pid, _acks)) _acks.Clear();
    }

    private void RefreshList()
    {
        var selected = (_list.SelectedItem as RequestRow)?.Message;
        var rows = _snapshot?.Messages.Where(m => m.Kind == PolMessage.KindFriendRequest && m.HasBody && m.Mid > 0
            && !_answered.Contains(m.Mid) && _remembered?.Has(m) != true)
            .DistinctBy(m => m.Mid).OrderByDescending(m => m.Time).Select(m => new RequestRow(m)).ToArray() ?? [];
        if (_list.ItemsSource is not RequestRow[] current || !current.SequenceEqual(rows))
        {
            _list.ItemsSource = rows;
            if (selected is not null)
                _list.SelectedItem = rows.FirstOrDefault(row => row.Message.Mid == selected.Mid && row.Message.Key == selected.Key);
        }
        RefreshActions();
    }

    private void RefreshActions()
    {
        var message = (_list.SelectedItem as RequestRow)?.Message;
        var canAnswer = !_busy && _pid is not null && _snapshot is { GameWrites: null } && message is not null;
        var blocked = message is not null && (message.Ignored || IsIgnored(message));
        _decline.IsEnabled = canAnswer;
        _accept.IsEnabled = _ignore.IsEnabled = canAnswer && !blocked && message?.IsMe == false;
        _detail.Text = message is null ? "" : $"{message.Subject}\n{message.Text}".Trim();
    }

    private bool IsIgnored(PolMessage message) =>
        message.FromKey.Length > 0 && _snapshot?.Blocked.Any(friend => friend.Key == message.FromKey) == true;

    private async Task AnswerAsync(RequestAnswer answer)
    {
        if (_busy || _pid is not { } pid || _list.SelectedItem is not RequestRow row) return;
        var message = row.Message;
        _busy = true;
        RefreshActions();
        try
        {
            var verb = answer switch
            {
                RequestAnswer.Accept => "Accept",
                RequestAnswer.Ignore => "Decline and ignore",
                _ => "Decline",
            };
            if (!await MessageDialog.ConfirmAsync(XamlRoot, "Friend request",
                $"{verb} the friend request from {message.From}?", verb, safeDefault: answer != RequestAnswer.Accept))
                return;
            if (_pid != pid || _snapshot is not { GameWrites: null } snapshot
                || !snapshot.Messages.Any(m => m.Mid == message.Mid && m.Key == message.Key)
                || _answered.Contains(message.Mid))
            {
                _status.Text = "This friend request is no longer available.";
                return;
            }
            if (answer != RequestAnswer.Decline && (message.IsMe || message.Ignored || IsIgnored(message))) return;
            if (answer == RequestAnswer.Accept && snapshot.Friends.Count(friend => !friend.Pending && !friend.IsMe) >= PolLimits.MaxFriends)
            {
                _status.Text = HookFailures.FriendListFull;
                return;
            }

            var token = HookFiles.NewToken();
            var subject = answer == RequestAnswer.Accept ? "Friend registration accepted" : "Friend registration declined";
            if (!SocialRequests.AnswerRequest(pid, answer, token, message.Mid, subject))
            {
                _status.Text = HookFailures.RequestWriteFailed;
                return;
            }
            _status.Text = "Sending your answer...";
            var deadline = DateTime.UtcNow + HookLimits.Answer;
            while (_pid == pid && DateTime.UtcNow < deadline)
            {
                var state = SocialSnapshotFiles.TryRead(pid)?.SendStateFor(token);
                if (state == "sent")
                {
                    _answered.Add(message.Mid);
                    _remembered?.Add(message, DateTime.UtcNow);
                    _acks.Add(message.Mid);
                    FlushAcks();
                    _status.Text = "Friend request answered.";
                    return;
                }
                if (state?.StartsWith("failed", StringComparison.Ordinal) == true)
                {
                    _status.Text = HookFailures.Friends.AnswerRejected(SocialRequests.FailReason(state));
                    return;
                }
                await Task.Delay(250);
            }
            if (_pid == pid)
            {
                _answered.Add(message.Mid);
                _status.Text = HookFailures.Friends.AnswerNoReply;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't answer a PlayOnline friend request");
            _status.Text = "Provenance couldn't finish answering the request.";
        }
        finally
        {
            _busy = false;
            RefreshList();
        }
    }

    public sealed record RequestRow(PolMessage Message)
    {
        public string Label => Message.When is { } when ? $"{Message.From} · {when:g}" : Message.From;
    }
}

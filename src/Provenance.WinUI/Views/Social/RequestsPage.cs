using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Hook;
using Provenance.Common.Social;
using Provenance.WinUI.Services;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Views.Dialogs;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class RequestsPage : UserControl
{
    private readonly ListView _list = new() { DisplayMemberPath = "Label" };
    private readonly TextBlock _detail = new() { Text = "Select a request to review its contents before replying.", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private Border _statusCard = null!;
    private readonly TextBlock _emptyRequests = new() { Text = "No pending friend requests. New requests will appear here when someone contacts you.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 440, Padding = new Thickness(24), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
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
    private readonly SocialEnrichment _enrichment;
    internal event Action? PendingCountChanged;
    internal int PendingCount => _list.Items.Count;

    internal RequestsPage(SocialEnrichment enrichment)
    {
        _enrichment = enrichment;
        FluentSurface.Accent(_accept);
        _enrichment.Changed += RefreshActions;
        AutomationProperties.SetName(_list, "Incoming friend requests");
        var panel = new Grid { Padding = new Thickness(12), ColumnSpacing = 12, RowSpacing = 12 };
        _statusCard = FluentSurface.Card(_status);
        panel.Children.Add(_statusCard);
        var requestListHost = new Grid();
        requestListHost.Children.Add(_list);
        requestListHost.Children.Add(_emptyRequests);
        var listCard = FluentSurface.Card(requestListHost, new Thickness(0));
        var bottom = new StackPanel { Spacing = 8 };
        var actions = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var button in new[] { _accept, _decline, _ignore }) button.HorizontalAlignment = HorizontalAlignment.Stretch;
        actions.Children.Add(_accept);
        Grid.SetColumn(_decline, 1);
        actions.Children.Add(_decline);
        Grid.SetColumn(_ignore, 2);
        actions.Children.Add(_ignore);
        bottom.Children.Add(_detail);
        bottom.Children.Add(actions);
        var detailCard = FluentSurface.Card(bottom);
        panel.Children.Add(listCard);
        Grid.SetRow(detailCard, 1);
        Grid.SetColumn(detailCard, 1);
        panel.Children.Add(detailCard);
        bool? wide = null;
        void SetLayout(double width)
        {
            var useSplit = width >= 820;
            if (wide == useSplit) return;
            wide = useSplit;
            panel.ColumnDefinitions.Clear();
            panel.RowDefinitions.Clear();
            if (useSplit)
            {
                panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
                panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumnSpan(_statusCard, 2);
                Grid.SetRow(listCard, 1);
                Grid.SetColumn(listCard, 0);
                Grid.SetRow(detailCard, 1);
                Grid.SetColumn(detailCard, 1);
                _list.Height = double.NaN;
                _list.MinHeight = 260;
            }
            else
            {
                panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(260) });
                panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumnSpan(_statusCard, 1);
                Grid.SetRow(listCard, 1);
                Grid.SetColumn(listCard, 0);
                Grid.SetRow(detailCard, 2);
                Grid.SetColumn(detailCard, 0);
                _list.Height = 260;
                _list.MinHeight = 0;
            }
            var threeColumns = useSplit && width >= 1080;
            actions.ColumnDefinitions.Clear();
            actions.RowDefinitions.Clear();
            if (threeColumns)
            {
                for (var i = 0; i < 3; i++) actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(_accept, 0);
                Grid.SetRow(_accept, 0);
                Grid.SetColumn(_decline, 1);
                Grid.SetRow(_decline, 0);
                Grid.SetColumn(_ignore, 2);
                Grid.SetRow(_ignore, 0);
            }
            else
            {
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (var i = 0; i < 3; i++) actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(_accept, 0);
                Grid.SetRow(_accept, 0);
                Grid.SetColumn(_decline, 0);
                Grid.SetRow(_decline, 1);
                Grid.SetColumn(_ignore, 0);
                Grid.SetRow(_ignore, 2);
            }
        }
        panel.SizeChanged += (_, args) => SetLayout(args.NewSize.Width);
        _list.MaxHeight = 640;
        SetLayout(ActualWidth);
        Content = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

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
            SetStatus(pid is null ? "Log in to PlayOnline to see incoming requests." : "");
        }
        else if (pid is null) SetStatus("Log in to PlayOnline to see incoming requests.");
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
        _emptyRequests.Visibility = _pid is not null && _snapshot is not null && rows.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
        RefreshActions();
        PendingCountChanged?.Invoke();
    }

    private void RefreshActions()
    {
        var message = (_list.SelectedItem as RequestRow)?.Message;
        var canAnswer = !_busy && _pid is not null && _enrichment.CanEditFriends(_snapshot) && message is not null;
        var blocked = message is not null && (message.Ignored || IsIgnored(message));
        _decline.IsEnabled = canAnswer;
        _accept.IsEnabled = _ignore.IsEnabled = canAnswer && !blocked && message?.IsMe == false;
        _detail.Text = message is null
            ? _pid is null ? "Log in to PlayOnline to review incoming requests." : "Select a request to review its contents before replying."
            : $"{message.Subject}\n{message.Text}".Trim();
    }

    private bool IsIgnored(PolMessage message) =>
        message.FromKey.Length > 0 && _snapshot?.Blocked.Any(friend => friend.Key == message.FromKey) == true;

    private void SetStatus(string message)
    {
        _status.Text = message;
        _statusCard.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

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
            var onFriendList = message.FromKey.Length > 0 && _snapshot?.Friends.Any(friend =>
                !friend.Pending && !friend.IsMe && friend.Key == message.FromKey) == true;
            var explanation = answer switch
            {
                RequestAnswer.Accept => $"Accept the friend request from {message.From}?",
                RequestAnswer.Ignore when onFriendList => $"Add {message.From} to your ignore list? This removes them from your friends list and declines their pending requests.",
                RequestAnswer.Ignore => $"Add {message.From} to your ignore list? This declines their pending requests.",
                _ => $"Decline the friend request from {message.From}?",
            };
            if (!await MessageDialog.ConfirmAsync(XamlRoot, "Friend request",
                explanation, verb, safeDefault: answer != RequestAnswer.Accept))
                return;
            if (_pid != pid || _snapshot is not { } snapshot || !_enrichment.CanEditFriends(snapshot)
                || !snapshot.Messages.Any(m => m.Mid == message.Mid && m.Key == message.Key)
                || _answered.Contains(message.Mid))
            {
                SetStatus("This friend request is no longer available.");
                return;
            }
            if (answer != RequestAnswer.Decline && (message.IsMe || message.Ignored || IsIgnored(message))) return;
            if (answer == RequestAnswer.Accept && snapshot.Friends.Count(friend => !friend.Pending && !friend.IsMe) >= PolLimits.MaxFriends)
            {
                SetStatus(HookFailures.FriendListFull);
                return;
            }

            var token = HookFiles.NewToken();
            var subject = answer == RequestAnswer.Accept ? "Friend registration accepted" : "Friend registration declined";
            if (!SocialRequests.AnswerRequest(pid, answer, token, message.Mid, subject))
            {
                SetStatus(HookFailures.RequestWriteFailed);
                return;
            }
            SetStatus("Sending your answer...");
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
                    SetStatus("Friend request answered.");
                    return;
                }
                if (state?.StartsWith("failed", StringComparison.Ordinal) == true)
                {
                    SetStatus(HookFailures.Friends.AnswerRejected(SocialRequests.FailReason(state)));
                    return;
                }
                await Task.Delay(250);
            }
            if (_pid == pid)
            {
                _answered.Add(message.Mid);
                SetStatus(HookFailures.Friends.AnswerNoReply);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't answer a PlayOnline friend request");
            SetStatus("Provenance couldn't finish answering the request.");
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

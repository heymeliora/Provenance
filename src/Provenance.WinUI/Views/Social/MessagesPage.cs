using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.Common.Social;
using Provenance.WinUI.Services;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Views.Dialogs;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class MessagesPage : UserControl
{
    internal event Action? UnreadChanged;
    private readonly SettingsService _settings;
    private readonly ViewerResources _viewer;
    private readonly SocialEnrichment _enrichment;
    private readonly ListView _peers = new() { DisplayMemberPath = "Label" };
    private readonly ListView _lines = new();
    private readonly TextBox _compose = new() { Header = "Message", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 120 };
    private readonly TextBlock _count = new();
    private readonly TextBlock _emptyConversation = new() { Text = "No messages yet. Write below to start the conversation.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 420, Padding = new Thickness(24), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock _conversationTitle = new() { Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _send = new() { Content = "Send" };
    private readonly Button _backToPeers = new() { Content = "All conversations", Visibility = Visibility.Collapsed };
    private readonly AppBarButton _delete = new() { Label = "Delete message", Icon = new SymbolIcon(Symbol.Delete) };
    private readonly AppBarButton _clear = new() { Label = "Clear conversation", Icon = new SymbolIcon(Symbol.Clear) };
    private readonly AppBarButton _retry = new() { Label = "Resend message", Icon = new SymbolIcon(Symbol.Redo) };
    private readonly AppBarButton _pop = new() { Label = "Pop out", Icon = new SymbolIcon(Symbol.OpenLocal) };
    private ChatStore? _store;
    private ChatSync? _sync;
    private MailSendQueue? _queue;
    private PolSocialSnapshot? _snapshot;
    private int? _pid;
    private bool _changing;
    private bool _filteringCompose;
    private bool _leftOut;
    private bool _active;
    private readonly Dictionary<string, PopOut> _popOuts = new(StringComparer.Ordinal);
    private readonly Peer? _fixedPeer;
    private readonly Action<Peer>? _putBack;
    private Grid? _root;
    private ColumnDefinition? _conversationColumn;
    private bool _resizing;
    private uint _resizePointer;
    private string? _draftPeer;
    private readonly Dictionary<string, string> _drafts = new(StringComparer.Ordinal);

    internal event Action<ChatNews>? NewsReceived;

    internal MessagesPage(SettingsService settings, SocialEnrichment enrichment)
        : this(settings, enrichment, null, null)
    {
    }

    private MessagesPage(SettingsService settings, SocialEnrichment enrichment, Peer? fixedPeer, Action<Peer>? putBack)
    {
        _settings = settings;
        _enrichment = enrichment;
        FluentSurface.Accent(_send);
        _fixedPeer = fixedPeer;
        _putBack = putBack;
        _enrichment.Changed += Refresh;
        _viewer = new ViewerResources(settings);
        AutomationProperties.SetName(_peers, "Conversations");
        AutomationProperties.SetName(_lines, "Messages");
        var savedPaneWidth = settings.Current.MessagesPaneWidth;
        if (!double.IsFinite(savedPaneWidth) || savedPaneWidth < 360) savedPaneWidth = 480;
        _lines.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <TextBlock Text="{Binding Label}" TextWrapping="Wrap" Padding="4" />
            </DataTemplate>
            """);
        var root = new Grid { ColumnSpacing = 12 };
        _root = root;
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _conversationColumn = new ColumnDefinition { Width = new GridLength(savedPaneWidth), MinWidth = 360 };
        root.ColumnDefinitions.Add(_conversationColumn);
        root.Children.Add(_peers);
        var resizeGrip = new Border
        {
            Width = 5,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        Grid.SetColumn(resizeGrip, 1);
        root.Children.Add(resizeGrip);
        resizeGrip.PointerPressed += (_, args) =>
        {
            _resizing = true;
            _resizePointer = args.Pointer.PointerId;
            resizeGrip.CapturePointer(args.Pointer);
            args.Handled = true;
        };
        resizeGrip.PointerMoved += (_, args) =>
        {
            if (!_resizing || args.Pointer.PointerId != _resizePointer || _root is null || _conversationColumn is null) return;
            var x = args.GetCurrentPoint(_root).Position.X;
            var width = Math.Clamp(_root.ActualWidth - x, _conversationColumn.MinWidth,
                Math.Max(_conversationColumn.MinWidth, _root.ActualWidth - 220));
            _conversationColumn.Width = new GridLength(width);
        };
        void FinishResize()
        {
            if (!_resizing || _conversationColumn is null) return;
            _resizing = false;
            settings.SaveChange(s => s.MessagesPaneWidth = _conversationColumn.Width.Value);
        }
        resizeGrip.PointerReleased += (_, _) => FinishResize();
        resizeGrip.PointerCaptureLost += (_, _) => FinishResize();
        var conversation = new Grid { RowSpacing = 8 };
        conversation.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        conversation.RowDefinitions.Add(new RowDefinition());
        conversation.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var conversationHeader = new Grid { ColumnSpacing = 8 };
        conversationHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        conversationHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        conversationHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        conversationHeader.Children.Add(_backToPeers);
        Grid.SetColumn(_conversationTitle, 1);
        conversationHeader.Children.Add(_conversationTitle);
        Grid.SetColumn(_status, 2);
        conversationHeader.Children.Add(_status);
        conversation.Children.Add(conversationHeader);
        var linesHost = new Grid();
        linesHost.Children.Add(_lines);
        linesHost.Children.Add(_emptyConversation);
        Grid.SetRow(linesHost, 1);
        conversation.Children.Add(linesHost);
        var footer = new StackPanel { Spacing = 6 };
        footer.Children.Add(_compose);
        footer.Children.Add(_count);
        var actions = new CommandBar { IsDynamicOverflowEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        actions.PrimaryCommands.Add(_delete);
        actions.PrimaryCommands.Add(_clear);
        actions.PrimaryCommands.Add(_retry);
        actions.PrimaryCommands.Add(_pop);
        footer.Children.Add(actions);
        Grid.SetRow(footer, 2);
        conversation.Children.Add(footer);
        Grid.SetColumn(conversation, 2);
        root.Children.Add(conversation);
        if (fixedPeer is not null)
        {
            root.ColumnDefinitions[0].Width = new GridLength(0);
            root.ColumnDefinitions[1].Width = new GridLength(0);
            _conversationColumn.Width = new GridLength(1, GridUnitType.Star);
            _peers.Visibility = resizeGrip.Visibility = Visibility.Collapsed;
            _backToPeers.Visibility = Visibility.Collapsed;
            Grid.SetColumn(conversation, 0);
            Grid.SetColumnSpan(conversation, 3);
            _pop.Label = "Put back";
        }
        bool? wideLayout = null;
        void UpdateResponsiveVisibility()
        {
            if (fixedPeer is not null) return;
            if (wideLayout == true)
            {
                _peers.Visibility = resizeGrip.Visibility = conversation.Visibility = Visibility.Visible;
                _backToPeers.Visibility = Visibility.Collapsed;
            }
            else if (wideLayout == false)
            {
                var hasSelection = _peers.SelectedItem is Peer;
                _backToPeers.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
                _peers.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;
                conversation.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
                resizeGrip.Visibility = Visibility.Collapsed;
            }
        }
        void SetResponsiveLayout(double width)
        {
            if (fixedPeer is not null) return;
            var wide = width >= 760;
            if (wideLayout == wide)
            {
                UpdateResponsiveVisibility();
                return;
            }
            wideLayout = wide;
            root.ColumnDefinitions.Clear();
            root.RowDefinitions.Clear();
            if (wide)
            {
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                root.ColumnDefinitions.Add(_conversationColumn);
                Grid.SetColumn(_peers, 0);
                Grid.SetColumn(resizeGrip, 1);
                Grid.SetColumn(conversation, 2);
                Grid.SetColumnSpan(conversation, 1);
            }
            else
            {
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(_peers, 0);
                Grid.SetRow(_peers, 0);
                Grid.SetColumn(conversation, 0);
                Grid.SetRow(conversation, 0);
                Grid.SetColumnSpan(conversation, 1);
                resizeGrip.Visibility = Visibility.Collapsed;
            }
            UpdateResponsiveVisibility();
        }
        root.SizeChanged += (_, args) => SetResponsiveLayout(args.NewSize.Width);
        SetResponsiveLayout(root.ActualWidth);
        Content = FluentSurface.Card(root, new Thickness(8));
        _backToPeers.Click += (_, _) =>
        {
            _peers.SelectedItem = null;
            SetResponsiveLayout(root.ActualWidth);
        };
        _peers.SelectionChanged += (_, _) =>
        {
            if (_changing) return;
            if (_draftPeer is not null)
            {
                if (_compose.Text.Length > 0) _drafts[_draftPeer] = _compose.Text;
                else _drafts.Remove(_draftPeer);
            }
            var selectedPeer = _peers.SelectedItem as Peer;
            if (selectedPeer is not null && _fixedPeer is null
                && FindPopOut(selectedPeer) is { } popped)
            {
                _changing = true;
                _peers.SelectedItem = null;
                _changing = false;
                SetResponsiveLayout(root.ActualWidth);
                popped.Window.Activate();
                return;
            }
            _draftPeer = selectedPeer is null ? null : DraftKey(selectedPeer);
            _compose.Text = _draftPeer is not null && _drafts.TryGetValue(_draftPeer, out var draft) ? draft : "";
            SetResponsiveLayout(root.ActualWidth);
            MarkRead();
            Refresh();
        };
        _compose.TextChanged += (_, _) => ComposeChanged();
        _send.Click += (_, _) => Send();
        _lines.SelectionChanged += (_, _) => RefreshComposer();
        _delete.Click += async (_, _) => await DeleteAsync(conversation: false);
        _clear.Click += async (_, _) => await DeleteAsync(conversation: true);
        _retry.Click += (_, _) => Resend();
        _pop.Click += (_, _) =>
        {
            if (_fixedPeer is { } peer) _putBack?.Invoke(peer);
            else TogglePopOut();
        };
        Refresh();
    }

    internal void SetActive(bool active)
    {
        _active = active || _fixedPeer is not null;
        if (_active)
        {
            MarkRead();
            Refresh();
        }
    }

    internal void OpenConversation(PolFriend friend)
    {
        var target = new Peer(friend.Name, friend.Key, UnreadCount(friend));
        if (_fixedPeer is null && FindPopOut(target) is { } popped)
        {
            popped.Window.Activate();
            return;
        }
        var peer = (_peers.ItemsSource as Peer[])?.FirstOrDefault(p => p.Matches(friend.Name, friend.Key));
        if (peer is null)
        {
            Refresh();
            peer = (_peers.ItemsSource as Peer[])?.FirstOrDefault(p => p.Matches(friend.Name, friend.Key));
        }
        if (peer is not null) _peers.SelectedItem = peer;
    }

    internal void TogglePopOut()
    {
        if (_peers.SelectedItem is not Peer peer || _fixedPeer is not null) return;
        var key = ConversationKey(peer);
        if (FindPopOut(peer) is { } existing)
        {
            PutConversationBack(existing.Peer);
            return;
        }

        var draftKey = DraftKey(peer);
        var page = new MessagesPage(_settings, _enrichment, peer, PutConversationBack)
        {
            _pid = _pid,
            _snapshot = _snapshot,
            _store = _store,
            _sync = _sync,
            _queue = _queue,
            _active = true,
            _draftPeer = draftKey,
        };
        if (_drafts.TryGetValue(draftKey, out var draft)) page._compose.Text = draft;
        page.UnreadChanged += DetachedConversationChanged;
        var window = new Window { Title = $"Messages - {peer.Name}", Content = page };
        var popOut = new PopOut(window, page, peer);
        _popOuts.Add(key, popOut);
        window.Closed += (_, _) => PopOutClosed(key, window);
        window.Activated += (_, _) => page.MarkRead();
        WindowPlacement.RestoreAndTrack(window, _settings, "pop-out", 360, 400);
        WindowPlacement.Cascade(window, _popOuts.Count - 1);
        page.Refresh();

        _peers.SelectedItem = null;
        window.Activate();
        Refresh();
        MarkRead();
    }

    private void PutConversationBack(Peer peer)
    {
        var key = ConversationKey(peer);
        if (!_popOuts.Remove(key, out var popped)) return;
        SaveDraft(popped.Page);
        popped.Page.DetachFromWindow();
        popped.Window.Close();
        Refresh();
        _peers.SelectedItem = (_peers.ItemsSource as Peer[])?.FirstOrDefault(item => item.Matches(peer.Name, peer.Key));
        _active = true;
        MarkRead();
    }

    private void PopOutClosed(string key, Window window)
    {
        if (!_popOuts.TryGetValue(key, out var popOut) || popOut.Window != window) return;
        SaveDraft(popOut.Page);
        _popOuts.Remove(key);
        popOut.Page.DetachFromWindow();
        Refresh();
        NotifyUnreadChanged();
    }

    private void SaveDraft(MessagesPage page)
    {
        if (page._draftPeer is not { } key) return;
        if (page._compose.Text.Length > 0) _drafts[key] = page._compose.Text;
        else _drafts.Remove(key);
    }

    private void DetachedConversationChanged()
    {
        Refresh();
        NotifyUnreadChanged();
    }

    private void RefreshPopOuts()
    {
        foreach (var popOut in _popOuts.Values.ToArray())
        {
            popOut.Page._pid = _pid;
            popOut.Page._snapshot = _snapshot;
            popOut.Page._store = _store;
            popOut.Page._sync = _sync;
            popOut.Page._queue = _queue;
            popOut.Page.Refresh();
        }
    }

    private void ClosePopOuts()
    {
        var popOuts = _popOuts.Values.ToArray();
        _popOuts.Clear();
        foreach (var popOut in popOuts)
        {
            popOut.Page.DetachFromWindow();
            popOut.Window.Close();
        }
    }

    private void DetachFromWindow() => _enrichment.Changed -= Refresh;

    private static string ConversationKey(Peer peer) => peer.Key.Length > 0
        ? "key:" + peer.Key : "name:" + peer.Name.ToUpperInvariant();

    private PopOut? FindPopOut(Peer peer) => _popOuts.Values.FirstOrDefault(popOut =>
        popOut.Peer.Matches(peer.Name, peer.Key));

    private sealed record PopOut(Window Window, MessagesPage Page, Peer Peer);

    internal void Apply(int? pid, string? profile, PolSocialSnapshot? snapshot)
    {
        if (_pid != pid || _store?.ProfileId != profile)
        {
            EndSession();
            _pid = pid;
            if (pid is not null && profile is not null)
            {
                _store = new ChatStore(profile);
                _queue = new MailSendQueue();
                _sync = new ChatSync(_queue);
            }
        }
        var previousFriends = _snapshot?.Friends;
        _snapshot = snapshot;
        if (pid is not { } current || snapshot is null || _store is not { } store || _sync is not { } sync)
        {
            Refresh();
            return;
        }

        try
        {
            if (!CanWrite) _queue?.FailQueued(store, "failed:ingame");
            var open = _popOuts.Values.Select(popOut => (popOut.Peer.Name, popOut.Peer.Key)).ToList();
            if (_active && _peers.SelectedItem is Peer peer) open.Add((peer.Name, peer.Key));
            var update = sync.Merge(store, snapshot, current, !CanWrite, open, _ => null, _viewer.Filtered);
            foreach (var news in update.News.Where(news => !news.InGame)) NewsReceived?.Invoke(news);
            if (update.ToAck.Count > 0 && !SocialRequests.Ack(current, update.ToAck)) sync.Unack(update.ToAck);
            FlushRead();
            if (update.Changed || update.SendsChanged || previousFriends is null || !previousFriends.SequenceEqual(snapshot.Friends))
                Refresh();
            else
            {
                RefreshComposer();
                RefreshPopOuts();
            }
            if (update.Changed) NotifyUnreadChanged();
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't synchronize PlayOnline messages"); }
    }

    internal void EndSession()
    {
        ClosePopOuts();
        try
        {
            if (_store is { } store)
            {
                _queue?.Settle(store, drained: false, "failed:session");
                store.Flush();
                store.Discard();
            }
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't finish saving PlayOnline messages"); }
        _store = null;
        _queue = null;
        _sync = null;
        _snapshot = null;
        _pid = null;
        _draftPeer = null;
        _drafts.Clear();
        _compose.Text = "";
        NotifyUnreadChanged();
    }

    private bool CanWrite => _pid is not null && _snapshot is { FriendsLoaded: true } snapshot
        && _enrichment.CanSendMessages(snapshot);

    internal int UnreadCount(PolFriend friend) => _store?.UnreadFrom(friend.Name, friend.Key) ?? 0;

    internal int TotalUnread => _store?.Unread ?? 0;

    internal event Action<int>? UnreadTotalChanged;

    private void NotifyUnreadChanged()
    {
        var unread = TotalUnread;
        UnreadChanged?.Invoke();
        UnreadTotalChanged?.Invoke(unread);
    }

    private PolFriend? SelectedFriend() => _peers.SelectedItem is Peer peer
        ? _snapshot?.Friends.FirstOrDefault(f => !f.IsMe && !f.Pending && f.Row >= 0 && peer.Matches(f.Name, f.Key))
        : null;

    private void Send()
    {
        if (!CanWrite || _store is not { } store || _queue is not { } queue || SelectedFriend() is not { } friend) return;
        var text = PolCharacters.Keep(_compose.Text.Trim(), newlines: true);
        if (string.IsNullOrWhiteSpace(text) || ShiftJis.ByteCount(text) > PolMessage.MaxTextBytes) return;
        try
        {
            queue.Add(store, friend.Row, friend.Name, friend.Key, text, _pid, blocked: false);
            _compose.Text = "";
            if (_draftPeer is not null) _drafts.Remove(_draftPeer);
            MarkRead();
            Refresh();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't send a PlayOnline message");
            _status.Text = "Provenance couldn't send the message.";
        }
    }

    private async Task DeleteAsync(bool conversation)
    {
        if (_store is not { } store || _peers.SelectedItem is not Peer peer) return;
        var keepGameCopies = _snapshot?.GameWrites is not null;
        var selected = (_lines.SelectedItem as Line)?.Entry;
        if (!conversation && selected is null) return;
        var items = (conversation ? store.With(peer.Name, peer.Key) : new[] { selected! })
            .Where(ChatStore.CanDelete).ToArray();
        if (items.Length == 0) return;

        var target = conversation ? $"every message with {peer.Name}" : "this message";
        var copyText = keepGameCopies
            ? "FINAL FANTASY XI and PlayOnline Viewer keep their copies while the game is running."
            : "Provenance will also ask PlayOnline to delete its copies.";
        if (!await MessageDialog.ConfirmAsync(XamlRoot, "Delete messages",
            $"Delete {target}? {copyText} This can't be undone.", "Delete", safeDefault: true)) return;
        if (_store != store) return;

        var keys = items.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var deleted = store.Entries.Where(entry => keys.Contains(entry.Key) && ChatStore.CanDelete(entry)).ToArray();
        if (store.DeleteKeys(keys) == 0) return;
        var saved = store.Flush();
        var notified = _snapshot?.GameWrites is not null || _pid is not { } pid || SocialRequests.DeleteFiles(pid, deleted);
        Refresh();
        NotifyUnreadChanged();
        if (!saved) _status.Text = "Provenance couldn't save the updated message history yet.";
        else if (!notified) _status.Text = "Provenance removed the local messages but couldn't ask PlayOnline to remove its copies.";
    }

    private void Resend()
    {
        if (!CanWrite || _store is not { } store || _queue is not { } queue || SelectedFriend() is not { } friend
            || _lines.SelectedItem is not Line { Entry.Failed: true } line || !store.RemoveFailed(line.Entry.Key)) return;
        try
        {
            queue.Add(store, friend.Row, friend.Name, friend.Key, line.Entry.Text, _pid, blocked: false);
            Refresh();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't resend a PlayOnline message");
            _status.Text = "Provenance couldn't resend the message.";
        }
    }

    private void MarkRead()
    {
        if (!_active || _store is not { } store || _sync is not { } sync || _peers.SelectedItem is not Peer peer) return;
        sync.NoteRead(store.MarkRead(peer.Name, peer.Key));
        store.SaveIfDue(DateTime.UtcNow);
        FlushRead();
        NotifyUnreadChanged();
    }

    private void FlushRead()
    {
        if (_pid is not { } pid || _sync is not { } sync) return;
        var read = sync.TakeRead();
        if (read.Count > 0 && !SocialRequests.Read(pid, read)) sync.RequeueRead(read);
    }

    private void Refresh()
    {
        var selected = _peers.SelectedItem as Peer;
        var fixedPeer = _fixedPeer;
        var friends = _snapshot?.Friends.Where(f => !f.IsMe && !f.Pending).Select(f => (f.Name, f.Key)) ?? [];
        var writers = _store?.Writers.Select(w => (Name: w.Last.Peer, Key: w.Last.PeerKey)) ?? [];
        var peers = friends.Concat(writers)
            .DistinctBy(p => p.Key.Length > 0 ? "key:" + p.Key : "name:" + p.Name.ToUpperInvariant())
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new Peer(p.Name, p.Key, _store?.UnreadFrom(p.Name, p.Key) ?? 0))
            .Where(peer => fixedPeer is null
                ? FindPopOut(peer) is null
                : peer.Matches(fixedPeer.Name, fixedPeer.Key))
            .ToArray();
        if (_peers.ItemsSource is not Peer[] old || !old.SequenceEqual(peers))
        {
            _changing = true;
            _peers.ItemsSource = peers;
            if (selected is not null) _peers.SelectedItem = peers.FirstOrDefault(p => p.Matches(selected.Name, selected.Key));
            _changing = false;
        }
        if (fixedPeer is not null && _peers.SelectedItem is null && peers.Length > 0)
            _peers.SelectedIndex = 0;
        _status.Text = _pid is null ? "Log in to PlayOnline to see your messages."
            : _peers.SelectedItem is null ? "Choose a conversation." : "";
        _conversationTitle.Text = _peers.SelectedItem is Peer selectedPeer ? selectedPeer.Name : "Messages";
        RefreshLines();
        if (_fixedPeer is null) RefreshPopOuts();
    }

    private void RefreshLines()
    {
        var rows = new List<Line>();
        if (_peers.SelectedItem is Peer peer && _store is { } store)
        {
            DateTime? previous = null;
            foreach (var entry in store.With(peer.Name, peer.Key))
            {
                var day = entry.When.Date;
                var dayBreak = day == previous ? null : DayLabel(day);
                rows.Add(new Line(entry, _settings.Current.ShowTimestamps, dayBreak, _viewer.Filtered(entry.Display)));
                previous = day;
            }
        }
        var items = rows.ToArray();
        _emptyConversation.Visibility = _peers.SelectedItem is Peer && _pid is not null && items.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
        if (_lines.ItemsSource is not Line[] old || !old.SequenceEqual(items))
        {
            var key = (_lines.SelectedItem as Line)?.Entry.Key;
            _lines.ItemsSource = items;
            if (key is not null) _lines.SelectedItem = items.FirstOrDefault(row => row.Entry.Key == key);
        }
        RefreshComposer();
    }

    private void RefreshComposer()
    {
        var bytes = ShiftJis.ByteCount(PolCharacters.Keep(_compose.Text.Trim(), newlines: true));
        _compose.IsEnabled = CanWrite && SelectedFriend() is not null;
        _send.IsEnabled = _compose.IsEnabled && bytes > 0 && bytes <= PolMessage.MaxTextBytes;
        var selected = (_lines.SelectedItem as Line)?.Entry;
        _delete.IsEnabled = selected is not null && ChatStore.CanDelete(selected);
        _clear.IsEnabled = _lines.ItemsSource is Line[] rows && rows.Any(row => ChatStore.CanDelete(row.Entry));
        _retry.IsEnabled = _compose.IsEnabled && selected?.Failed == true;
        _pop.IsEnabled = _fixedPeer is not null || _peers.SelectedItem is Peer;
        if (_fixedPeer is null)
            _pop.Label = _peers.SelectedItem is Peer peer && _popOuts.ContainsKey(ConversationKey(peer)) ? "Put back" : "Pop out";
        _count.Text = $"{bytes}/{PolMessage.MaxTextBytes}" + (_leftOut ? " · Unsupported characters were removed." : "");
    }

    private void ComposeChanged()
    {
        if (!_filteringCompose)
        {
            var current = _compose.Text;
            var filtered = PolCharacters.Keep(current, newlines: true, out var dropped);
            if (dropped)
            {
                _leftOut = true;
                var caret = _compose.SelectionStart;
                _filteringCompose = true;
                _compose.Text = filtered;
                _compose.SelectionStart = Math.Min(caret, filtered.Length);
                _filteringCompose = false;
            }
            if (_compose.Text.Length == 0) _leftOut = false;
            if (_draftPeer is not null)
            {
                if (_compose.Text.Length > 0) _drafts[_draftPeer] = _compose.Text;
                else _drafts.Remove(_draftPeer);
            }
        }
        RefreshComposer();
    }

    private static string DraftKey(Peer peer) => peer.Key.Length > 0
        ? "key:" + peer.Key : "name:" + peer.Name.ToUpperInvariant();

    private static string DayLabel(DateTime day)
    {
        var today = DateTime.Now.Date;
        if (day == today) return "Today";
        if (day == today.AddDays(-1)) return "Yesterday";
        return day.Year == today.Year
            ? day.ToString("dddd d MMMM", System.Globalization.CultureInfo.CurrentCulture)
            : day.ToString("d MMMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
    }

    public sealed record Peer(string Name, string Key, int Unread)
    {
        public string Label => Unread > 0 ? $"{Name} ({Unread} unread)" : Name;

        internal bool Matches(string name, string key) => Key.Length > 0 && key.Length > 0
            ? Key == key : string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);
    }

    public sealed record Line(ChatEntry Entry, bool ShowTime, string? DayBreak, string Display)
    {
        public string Label => $"{(DayBreak is null ? "" : DayBreak + "\n")}{(ShowTime ? Entry.TimeText + "  " : "")}{(Entry.Outgoing ? "You" : Entry.Peer)}\n{Display}"
            + (Entry.StateText.Length > 0 ? "\n" + Entry.StateText : "");
    }
}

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

internal sealed class MessagesPage : UserControl
{
    private readonly SettingsService _settings;
    private readonly ListView _peers = new() { DisplayMemberPath = "Label" };
    private readonly ListView _lines = new() { DisplayMemberPath = "Label" };
    private readonly TextBox _compose = new() { Header = "Message", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 120 };
    private readonly TextBlock _count = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _send = new() { Content = "Send" };
    private readonly Button _delete = new() { Content = "Delete message" };
    private readonly Button _clear = new() { Content = "Clear conversation" };
    private readonly Button _retry = new() { Content = "Resend message" };
    private readonly Button _pop = new() { Content = "Pop out" };
    private ChatStore? _store;
    private ChatSync? _sync;
    private MailSendQueue? _queue;
    private PolSocialSnapshot? _snapshot;
    private int? _pid;
    private bool _changing;
    private bool _active;
    private Window? _popOut;
    private Grid? _conversation;
    private Grid? _root;
    private Peer? _poppedPeer;

    internal event Action<ChatNews>? NewsReceived;

    internal MessagesPage(SettingsService settings)
    {
        _settings = settings;
        AutomationProperties.SetName(_peers, "Conversations");
        AutomationProperties.SetName(_lines, "Messages");
        var root = new Grid { ColumnSpacing = 12 };
        _root = root;
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(_peers);
        var conversation = new Grid { RowSpacing = 8 };
        _conversation = conversation;
        conversation.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        conversation.RowDefinitions.Add(new RowDefinition());
        conversation.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        conversation.Children.Add(_status);
        Grid.SetRow(_lines, 1);
        conversation.Children.Add(_lines);
        var footer = new StackPanel { Spacing = 6 };
        footer.Children.Add(_compose);
        footer.Children.Add(_count);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in new[] { _send, _delete, _clear, _retry, _pop }) actions.Children.Add(button);
        footer.Children.Add(actions);
        Grid.SetRow(footer, 2);
        conversation.Children.Add(footer);
        Grid.SetColumn(conversation, 1);
        root.Children.Add(conversation);
        Content = root;
        _peers.SelectionChanged += (_, _) =>
        {
            if (_changing) return;
            if (_popOut is not null && _peers.SelectedItem is Peer selected && _poppedPeer is { } popped && !popped.Matches(selected.Name, selected.Key))
                PutConversationBack();
            MarkRead();
            Refresh();
        };
        _compose.TextChanged += (_, _) => RefreshComposer();
        _send.Click += (_, _) => Send();
        _lines.SelectionChanged += (_, _) => RefreshComposer();
        _delete.Click += async (_, _) => await DeleteAsync(conversation: false);
        _clear.Click += async (_, _) => await DeleteAsync(conversation: true);
        _retry.Click += (_, _) => Resend();
        _pop.Click += (_, _) => TogglePopOut();
        Refresh();
    }

    internal void SetActive(bool active)
    {
        _active = active || _popOut is not null;
        if (_active)
        {
            MarkRead();
            Refresh();
        }
    }

    internal void OpenConversation(PolFriend friend)
    {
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
        if (_popOut is not null)
        {
            PutConversationBack();
            return;
        }
        if (_peers.SelectedItem is not Peer peer || _conversation is null || _root is null) return;
        _root.Children.Remove(_conversation);
        _popOut = new Window { Title = $"Messages - {peer.Name}", Content = _conversation };
        _poppedPeer = peer;
        _popOut.Closed += (_, _) => PutConversationBack();
        _popOut.Activated += (_, _) => MarkRead();
        _pop.Content = "Put back";
        _popOut.Activate();
        _active = true;
        MarkRead();
    }

    private void PutConversationBack()
    {
        if (_popOut is null || _conversation is null || _root is null) return;
        var popped = _popOut;
        _popOut = null;
        popped.Content = null;
        _root.Children.Add(_conversation);
        Grid.SetColumn(_conversation, 1);
        try { popped.Close(); } catch { }
        _pop.Content = "Pop out";
        _poppedPeer = null;
        _active = true;
        MarkRead();
    }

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
            var open = _active && _peers.SelectedItem is Peer peer ? new[] { (peer.Name, peer.Key) } : [];
            var update = sync.Merge(store, snapshot, current, !CanWrite, open, _ => null, text => text);
            foreach (var news in update.News.Where(news => !news.InGame)) NewsReceived?.Invoke(news);
            if (update.ToAck.Count > 0 && !SocialRequests.Ack(current, update.ToAck)) sync.Unack(update.ToAck);
            FlushRead();
            if (update.Changed || update.SendsChanged || previousFriends is null || !previousFriends.SequenceEqual(snapshot.Friends))
                Refresh();
            else RefreshComposer();
        }
        catch (Exception ex) { Log.Warning(ex, "Couldn't synchronize PlayOnline messages"); }
    }

    internal void EndSession()
    {
        if (_popOut is not null) PutConversationBack();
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
        _compose.Text = "";
    }

    private bool CanWrite => _pid is not null && _snapshot is { FriendsLoaded: true } snapshot
        && (snapshot.GameWrites is null || snapshot.GameWrites.Send);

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
        var friends = _snapshot?.Friends.Where(f => !f.IsMe && !f.Pending).Select(f => (f.Name, f.Key)) ?? [];
        var writers = _store?.Writers.Select(w => (Name: w.Last.Peer, Key: w.Last.PeerKey)) ?? [];
        var peers = friends.Concat(writers)
            .DistinctBy(p => p.Key.Length > 0 ? "key:" + p.Key : "name:" + p.Name.ToUpperInvariant())
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new Peer(p.Name, p.Key, _store?.UnreadFrom(p.Name, p.Key) ?? 0)).ToArray();
        if (_peers.ItemsSource is not Peer[] old || !old.SequenceEqual(peers))
        {
            _changing = true;
            _peers.ItemsSource = peers;
            if (selected is not null) _peers.SelectedItem = peers.FirstOrDefault(p => p.Matches(selected.Name, selected.Key));
            _changing = false;
        }
        _status.Text = _pid is null ? "Log in to PlayOnline to see your messages."
            : _peers.SelectedItem is null ? "Choose a conversation." : "";
        RefreshLines();
    }

    private void RefreshLines()
    {
        var rows = _peers.SelectedItem is Peer peer && _store is { } store
            ? store.With(peer.Name, peer.Key).Select(entry => new Line(entry, _settings.Current.ShowTimestamps)).ToArray()
            : [];
        if (_lines.ItemsSource is not Line[] old || !old.SequenceEqual(rows))
        {
            var key = (_lines.SelectedItem as Line)?.Entry.Key;
            _lines.ItemsSource = rows;
            if (key is not null) _lines.SelectedItem = rows.FirstOrDefault(row => row.Entry.Key == key);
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
        _pop.IsEnabled = _popOut is not null || _peers.SelectedItem is Peer;
        _count.Text = $"{bytes}/{PolMessage.MaxTextBytes}";
    }

    public sealed record Peer(string Name, string Key, int Unread)
    {
        public string Label => Unread > 0 ? $"{Name} ({Unread} unread)" : Name;

        internal bool Matches(string name, string key) => Key.Length > 0 && key.Length > 0
            ? Key == key : string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);
    }

    public sealed record Line(ChatEntry Entry, bool ShowTime)
    {
        public string Label => $"{(ShowTime ? Entry.TimeText + "  " : "")}{(Entry.Outgoing ? "You" : Entry.Peer)}\n{Entry.Display}"
            + (Entry.StateText.Length > 0 ? "\n" + Entry.StateText : "");
    }
}

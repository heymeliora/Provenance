using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Controls;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class ChatRoomsPage : UserControl
{
    private sealed record ZoneRow(ChatZone Zone, string Label);
    private sealed record RoomRow(ChatRoomEntry Room, string Label);
    private sealed record MemberRow(ChatMember Member, string Label);
    private sealed record LineRow(long Seq, ChatLine Line, string Text, ImageSource? Emote);
    private sealed record CategoryRow(int Code, string Label);
    private sealed record NewRoomForm(int Zone, string Name, int Occupancy, string? Password, int Members, int Purpose, int Language);

    private readonly Func<string, string, bool> _savePassword;
    private readonly Action _dropPassword;
    private readonly SettingsService _settings;
    private readonly ViewerResources _viewer;
    private readonly StackPanel _form = new() { Spacing = 10, Padding = new Thickness(16) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _sendTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly ComboBox _zones = new() { Header = "Zone", MinWidth = 250 };
    private readonly ListView _rooms = new() { Height = 280, DisplayMemberPath = "Label" };
    private readonly TextBlock _roomStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _lobby = new() { Spacing = 8 };
    private readonly StackPanel _room = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock _roomTitle = new() { FontSize = 20 };
    private readonly TextBlock _roomCount = new();
    private readonly ListView _members = new() { Height = 150, DisplayMemberPath = "Label" };
    private readonly ListView _lines = new() { Height = 340 };
    private readonly TextBox _compose = new() { Header = "Message", MaxLength = ChatRoomFiles.MaxTextLength };
    private readonly ComboBox _colour = new() { Header = "Text colour", Width = 128 };
    private readonly ComboBox _emote = new() { Header = "Emoticon", Width = 128 };
    private readonly Button _send = new() { Content = "Send" };
    private readonly Button _leave = new() { Content = "Leave room" };
    private readonly AppBarButton _kick = new() { Label = "Kick member", Icon = new SymbolIcon(Symbol.Remove) };
    private readonly AppBarButton _designate = new() { Label = "Make room master", Icon = new SymbolIcon(Symbol.People) };
    private readonly AppBarButton _roomSettings = new() { Label = "Room password", Icon = new SymbolIcon(Symbol.Setting) };
    private readonly AppBarButton _refresh = new() { Label = "Refresh rooms", Icon = new SymbolIcon(Symbol.Refresh) };
    private readonly AppBarButton _previous = new() { Label = "Previous page", Icon = new SymbolIcon(Symbol.Previous) };
    private readonly AppBarButton _next = new() { Label = "Next page", Icon = new SymbolIcon(Symbol.Next) };
    private readonly Button _join = new() { Content = "Join selected room" };
    private readonly Button _create = new() { Content = "Create room" };
    private int? _pid;
    private bool _gameRunning;
    private bool _handleSwitching;
    private string? _zonesToken, _roomsToken, _joinToken, _sendToken;
    private readonly ChatSendGate _sendGate = new(HookLimits.ChatLine);
    private string _roomIrc = "", _title = "", _lastNick = "";
    private string? _masterToken;
    private string _masterAction = "";
    private DateTime _masterSince;
    private bool _masterPasswordSaved, _isMaster, _roomLocked;
    private long _seenSeq;
    private int _offset, _total;
    private bool _joinLocked, _creating;
    private bool _zoneScanAttempted;
    private IReadOnlyList<ChatZone> _zoneData = [];
    private IReadOnlyList<ChatCategory> _categories = [];
    private bool _closed;

    internal ChatRoomsPage(SettingsService settings, Func<string, string, bool> savePassword, Action dropPassword)
    {
        _settings = settings;
        _viewer = new ViewerResources(settings);
        _savePassword = savePassword;
        _dropPassword = dropPassword;
        FluentSurface.Accent(_join);
        FluentSurface.Accent(_create);
        FluentSurface.Accent(_send);
        _sendTimer.Tick += (_, _) => SettleSend(null, null);
        _lines.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid ColumnSpacing="8" Padding="2">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="*" />
                        <ColumnDefinition Width="Auto" />
                    </Grid.ColumnDefinitions>
                    <TextBlock Text="{Binding Text}" TextWrapping="Wrap" VerticalAlignment="Center" />
                    <Image Grid.Column="1" Source="{Binding Emote}" Width="24" Height="24" />
                </Grid>
            </DataTemplate>
            """);
        _colour.ItemsSource = new[] { "No colour" }.Concat(Enumerable.Range(0, ChatLook.Colours).Select(ChatLook.ColourName)).ToArray();
        _colour.SelectedIndex = 0;
        _emote.ItemsSource = new[] { "No emoticon" }.Concat(Enumerable.Range(1, ChatLook.Emotes).Select(index => $"Emoticon {index:00}")).ToArray();
        _emote.SelectedIndex = 0;
        Content = FluentSurface.Card(new ScrollViewer { Content = _form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _form.Children.Add(new TextBlock
        {
            Text = "Browse PlayOnline chat rooms, create a room, or join an existing room while FINAL FANTASY XI is closed.",
            TextWrapping = TextWrapping.Wrap,
        });
        _form.Children.Add(_status);
        _form.Children.Add(_lobby);
        _form.Children.Add(_room);

        _lobby.Children.Add(_zones);
        var paging = new CommandBar { IsDynamicOverflowEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        paging.PrimaryCommands.Add(_refresh);
        paging.PrimaryCommands.Add(_previous);
        paging.PrimaryCommands.Add(_next);
        _lobby.Children.Add(paging);
        var roomActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        roomActions.Children.Add(_join);
        roomActions.Children.Add(_create);
        void AdaptActionRow(StackPanel actions, double breakpoint)
        {
            actions.SizeChanged += (_, args) =>
            {
                var horizontal = args.NewSize.Width >= breakpoint;
                actions.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
                actions.Spacing = horizontal ? 8 : 4;
            };
        }
        AdaptActionRow(roomActions, 520);
        _lobby.Children.Add(roomActions);
        _lobby.Children.Add(_roomStatus);
        _lobby.Children.Add(_rooms);

        var roomHeader = new StackPanel { Spacing = 3 };
        roomHeader.Children.Add(_roomTitle);
        roomHeader.Children.Add(_roomCount);
        var memberPanel = new StackPanel { Spacing = 8 };
        memberPanel.Children.Add(new TextBlock { Text = "Members", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        memberPanel.Children.Add(_members);
        var masterActions = new CommandBar { IsDynamicOverflowEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        masterActions.PrimaryCommands.Add(_kick);
        masterActions.PrimaryCommands.Add(_designate);
        masterActions.PrimaryCommands.Add(_roomSettings);
        memberPanel.Children.Add(masterActions);
        var compose = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        compose.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        compose.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        compose.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        compose.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        compose.Children.Add(_compose);
        Grid.SetColumn(_send, 1);
        compose.Children.Add(_send);
        var composeOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        composeOptions.Children.Add(_colour);
        composeOptions.Children.Add(_emote);
        composeOptions.Children.Add(_leave);
        AdaptActionRow(composeOptions, 520);
        Grid.SetRow(composeOptions, 1);
        Grid.SetColumnSpan(composeOptions, 2);
        compose.Children.Add(composeOptions);
        var chatPanel = new Grid { RowSpacing = 8 };
        chatPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chatPanel.RowDefinitions.Add(new RowDefinition());
        chatPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chatPanel.Children.Add(new TextBlock { Text = "Chat", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        Grid.SetRow(_lines, 1);
        chatPanel.Children.Add(_lines);
        Grid.SetRow(compose, 2);
        chatPanel.Children.Add(compose);
        var roomWorkspace = new Grid { RowSpacing = 12, ColumnSpacing = 12, MinHeight = 520 };
        var workspace = FluentSurface.Card(roomWorkspace);
        roomWorkspace.Children.Add(roomHeader);
        Grid.SetColumnSpan(roomHeader, 2);
        roomWorkspace.Children.Add(memberPanel);
        Grid.SetRow(memberPanel, 1);
        roomWorkspace.Children.Add(chatPanel);
        Grid.SetRow(chatPanel, 1);
        Grid.SetColumn(chatPanel, 1);
        bool? roomLayoutWide = null;
        void SetRoomLayout(double width)
        {
            var wide = width >= 850;
            if (roomLayoutWide == wide) return;
            roomLayoutWide = wide;
            roomWorkspace.ColumnDefinitions.Clear();
            roomWorkspace.RowDefinitions.Clear();
            if (wide)
            {
                roomWorkspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
                roomWorkspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                roomWorkspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                roomWorkspace.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(memberPanel, 0);
                Grid.SetColumn(chatPanel, 1);
            }
            else
            {
                roomWorkspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                roomWorkspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                roomWorkspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                roomWorkspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(roomHeader, 0);
                Grid.SetColumn(memberPanel, 0);
                Grid.SetRow(memberPanel, 1);
                Grid.SetColumn(chatPanel, 0);
                Grid.SetRow(chatPanel, 2);
            }
        }
        roomWorkspace.SizeChanged += (_, args) => SetRoomLayout(args.NewSize.Width);
        SetRoomLayout(ActualWidth);
        _room.Children.Add(workspace);

        _zones.SelectionChanged += (_, _) => RequestRooms(0);
        _rooms.SelectionChanged += (_, _) => RefreshActions();
        _members.SelectionChanged += (_, _) => RefreshActions();
        _compose.TextChanged += (_, _) => RefreshActions();
        _refresh.Click += (_, _) =>
        {
            if (_zoneData.Count == 0 && _pid is { } pid) { _zoneScanAttempted = false; StartZones(pid); }
            else RequestRooms(_offset);
        };
        _previous.Click += (_, _) => RequestRooms(Math.Max(0, _offset - ChatRoomFiles.PageSize));
        _next.Click += (_, _) => RequestRooms(_offset + ChatRoomFiles.PageSize);
        _join.Click += async (_, _) => await JoinSelectedAsync();
        _create.Click += async (_, _) => await CreateAsync();
        _send.Click += (_, _) => Send();
        _kick.Click += async (_, _) => await MasterMemberAsync(ChatRoomFiles.MasterOp.Kick);
        _designate.Click += async (_, _) => await MasterMemberAsync(ChatRoomFiles.MasterOp.Master);
        _roomSettings.Click += async (_, _) => await ChangeRoomPasswordAsync();
        _compose.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                Send();
            }
        };
        _leave.Click += async (_, _) =>
        {
            if (await MessageDialog.ConfirmAsync(XamlRoot, "Leave chat room?", "Leave the chat room now?", "Leave", safeDefault: true)) Leave();
        };
        AutomationProperties.SetName(_rooms, "Chat rooms");
        AutomationProperties.SetName(_lines, "Chat messages");
        AutomationProperties.SetName(_members, "Chat room members");
        AutomationProperties.SetName(_colour, "Chat message text colour");
        AutomationProperties.SetName(_emote, "Chat message emoticon");
        RefreshActions();
    }

    internal void Apply(int? pid, PolSocialSnapshot? snapshot, bool gameRunning)
    {
        if (_closed) return;
        if (_pid != pid)
        {
            if (_pid is { } oldPid && (_joinToken is not null || _roomIrc.Length > 0))
                ChatRoomFiles.Leave(oldPid, HookFiles.NewToken(), _joinToken ?? "");
            Reset();
            _pid = pid;
        }
        bool wasGameRunning = _gameRunning;
        _gameRunning = gameRunning;
        _handleSwitching = snapshot is { HandleJob.State: "working", HandleOp: "switch" };
        if (pid is null) _handleSwitching = false;
        if (wasGameRunning && !gameRunning) _status.Text = "";
        if (_handleSwitching) _status.Text = "Wait for the handle switch to finish.";
        else if (_status.Text == "Wait for the handle switch to finish.") _status.Text = "";
        if (pid is null || snapshot is null)
        {
            _status.Text = "Log in to PlayOnline to browse chat rooms.";
            RefreshActions();
            return;
        }
        if (gameRunning)
        {
            if (_roomIrc.Length > 0 || _joinToken is not null) Leave();
            _status.Text = "Close FINAL FANTASY XI before using PlayOnline chat rooms.";
            RefreshActions();
            return;
        }
        if (_lastNick.Length == 0) _lastNick = snapshot.MyHandle;
        if (snapshot.Chat is not { } chat)
        {
            if (_zonesToken is null) StartZones(pid.Value);
            RefreshActions();
            return;
        }
        _categories = chat.Categories;
        if (_zonesToken is null && _zoneData.Count == 0 && !_zoneScanAttempted)
        {
            if (chat.ZonesJob.State == "done") ShowZones(chat.Zones);
            else StartZones(pid.Value);
        }
        ApplyZones(chat);
        ApplyRooms(chat);
        ApplyRoom(chat, snapshot.MyHandle);
        ApplyLines(chat);
        ApplySend(chat);
        ApplyMaster(chat);
        RefreshActions();
    }

    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        Leave(quiet: true);
    }

    private void Reset()
    {
        _zonesToken = _roomsToken = _joinToken = _sendToken = null;
        _zoneData = [];
        _zoneScanAttempted = false;
        _categories = [];
        _roomIrc = "";
        _title = "";
        _seenSeq = 0;
        _sendGate.Reset();
        _sendTimer.Stop();
        _colour.SelectedIndex = _emote.SelectedIndex = 0;
        _rooms.ItemsSource = null;
        _zones.ItemsSource = null;
        _lines.ItemsSource = null;
        _members.ItemsSource = null;
        _room.Visibility = Visibility.Collapsed;
        _lobby.Visibility = Visibility.Visible;
        _roomStatus.Text = "";
        _status.Text = "";
        _gameRunning = false;
    }

    private void StartZones(int pid)
    {
        _zoneScanAttempted = true;
        _zonesToken = HookFiles.NewToken();
        _roomStatus.Text = "Searching zones…";
        if (!ChatRoomFiles.Zones(pid, _zonesToken))
        {
            _zonesToken = null;
            _roomStatus.Text = HookFailures.ChatRooms.NotNow;
        }
    }

    private void RequestRooms(int offset)
    {
        if (_pid is not { } pid || _gameRunning || _zones.SelectedItem is not ZoneRow zone || _joinToken is not null) return;
        _roomsToken = HookFiles.NewToken();
        _offset = Math.Max(0, offset);
        _rooms.ItemsSource = null;
        _roomStatus.Text = "Searching chat rooms…";
        if (!ChatRoomFiles.Rooms(pid, _roomsToken, zone.Zone.Code, _offset))
        {
            _roomsToken = null;
            _roomStatus.Text = HookFailures.ChatRooms.NotNow;
        }
        RefreshActions();
    }

    private void ApplyZones(ChatRoomsSnapshot chat)
    {
        if (_zonesToken is null || chat.ZonesJob.Token != _zonesToken || chat.ZonesJob.State == "searching") return;
        _zonesToken = null;
        if (chat.ZonesJob.State != "done")
        {
            _roomStatus.Text = HookFailures.ChatRooms.NotNow;
            return;
        }
        ShowZones(chat.Zones);
    }

    private void ShowZones(IReadOnlyList<ChatZone> zones)
    {
        _zoneData = zones;
        _zones.ItemsSource = _zoneData.Select(z => new ZoneRow(z, $"{z.Name} ({z.Rooms} rooms, {z.People} people)")).ToArray();
        if (_zones.Items.Count > 0)
        {
            _zones.SelectedIndex = 0;
            _roomStatus.Text = "Select a chat room to join, or create a new room.";
        }
        else _roomStatus.Text = HookFailures.ChatRooms.NotNow;
    }

    private void ApplyRooms(ChatRoomsSnapshot chat)
    {
        if (_roomsToken is null || chat.RoomsJob.Token != _roomsToken || chat.RoomsJob.State == "searching") return;
        _roomsToken = null;
        if (chat.RoomsJob.State != "done")
        {
            _roomStatus.Text = HookFailures.ChatRooms.RoomListFailed(SocialRequests.FailReason(chat.RoomsJob.State));
            return;
        }
        _offset = chat.Offset;
        _total = chat.Total;
        _rooms.ItemsSource = chat.Rooms.Select(r => new RoomRow(r,
            $"{r.Name}  {r.People}/{r.Capacity}{(r.Locked ? "  (password)" : "")}{CategoriesText(r.Categories)}")).ToArray();
        _roomStatus.Text = _total == 0 ? "No chat rooms found in this zone." : $"Rooms: {_total}";
    }

    private string CategoriesText(IEnumerable<int> codes) =>
        string.Join(" · ", codes.Where(c => c != 0).Select(c => _categories.FirstOrDefault(x => x.Code == c)?.Name).OfType<string>());

    private void ApplyRoom(ChatRoomsSnapshot chat, string fallbackNick)
    {
        if (_joinToken is null || chat.RoomJob.Token != _joinToken) return;
        switch (chat.RoomJob.State)
        {
            case "entering":
                _roomStatus.Text = _creating ? "Creating chat room…" : "Entering chat room…";
                return;
            case "in":
                if (_roomIrc.Length == 0) _roomIrc = chat.RoomIrc;
                if (_title.Length == 0) _title = chat.RoomIrc;
                _roomTitle.Text = _title;
                _roomCount.Text = $"{chat.Members.Count} members{(chat.Locked ? " · password protected" : "")}";
                _members.ItemsSource = chat.Members.Where(m => m.Me || m.Name.Length > 0)
                    .OrderByDescending(m => m.Master).ThenByDescending(m => m.Me)
                    .Select(m => new MemberRow(m, $"{PolCharacters.Keep(m.Name, newlines: false)}{(m.Master ? " · room master" : "")}{(m.Away ? " · away" : "")}")).ToArray();
                _isMaster = chat.Members.Any(m => m.Me && m.Master);
                _roomLocked = chat.Locked;
                _lobby.Visibility = Visibility.Collapsed;
                _room.Visibility = Visibility.Visible;
                _status.Text = "";
                if (fallbackNick.Length > 0) _lastNick = fallbackNick;
                return;
            case "left":
                BackToLobby();
                _roomStatus.Text = "You left the chat room.";
                return;
            case "kicked":
                var kickedFrom = _title;
                BackToLobby();
                _roomStatus.Text = $"You have been kicked from {kickedFrom}.";
                return;
            case "gone":
                var goneFrom = _title;
                BackToLobby();
                _roomStatus.Text = $"You're no longer in {goneFrom}.";
                return;
            case "lost":
                BackToLobby();
                _status.Text = "Communication with the PlayOnline chat room was lost.";
                return;
        }
        if (!HookJob.IsFailed(chat.RoomJob.State)) return;
        if (_joinLocked) _dropPassword();
        var state = chat.RoomJob.State;
        BackToLobby();
        _roomStatus.Text = state switch
        {
            "failed:refused" => HookFailures.ChatRooms.Refused,
            "failed:password" => HookFailures.ChatRooms.WrongPassword,
            "failed:full" => HookFailures.ChatRooms.Full,
            "failed:closed" => HookFailures.ChatRooms.Closed,
            "failed:no chat" => HookFailures.ChatRooms.NotNow,
            "failed:handle changing" => HookFailures.ChatRooms.JoinHandleChanging,
            "failed:busy" => HookFailures.Busy,
            "failed:bad name" => HookFailures.ChatRooms.BadName,
            _ => HookFailures.ChatCommError,
        };
    }

    private void ApplyLines(ChatRoomsSnapshot chat)
    {
        if (_roomIrc.Length == 0 || chat.LineSeq <= _seenSeq || _pid is not { } pid) return;
        if (ChatRoomFiles.TryReadLines(pid) is not { } file || !string.Equals(file.Room, _roomIrc, StringComparison.OrdinalIgnoreCase)) return;
        var lines = (_lines.ItemsSource as IEnumerable<LineRow>)?.ToList() ?? [];
        foreach (var line in file.Lines.Where(l => l.Seq > _seenSeq).OrderBy(l => l.Seq))
        {
            lines.Add(MakeLine(line));
            _seenSeq = line.Seq;
        }
        if (lines.Count > 500) lines.RemoveRange(0, lines.Count - 500);
        _lines.ItemsSource = lines.ToArray();
        if (_lines.Items.Count > 0) _lines.ScrollIntoView(_lines.Items[^1]);
    }

    internal void RefreshTimestamps()
    {
        if (_lines.ItemsSource is not IEnumerable<LineRow> rows) return;
        _lines.ItemsSource = rows.Select(row => MakeLine(row.Line)).ToArray();
        if (_lines.Items.Count > 0) _lines.ScrollIntoView(_lines.Items[^1]);
    }

    private LineRow MakeLine(ChatLine line)
    {
        var name = PolCharacters.Keep(line.Me ? line.Name : _viewer.Filtered(line.Name), newlines: false);
        var text = PolCharacters.Keep(line.Me ? line.Text : _viewer.Filtered(line.Text), newlines: true);
        var shown = line.Kind switch
        {
            "say" => $"{name}> {text}",
            "entered" => $"{name} entered the room.",
            "left" => $"{name} left the room.",
            "away" => $"{name} is away. {text}",
            "back" => $"{name} is back.",
            "master" => $"{name} is now room master.",
            "kicked" => $"{name} was kicked by the room master.",
            "whisper" => $"Whisper from {name}: {text}",
            _ => $"{name}> {text}",
        };
        if (_settings.Current.ShowTimestamps) shown = $"{line.When:HH:mm}  {shown}";
        ImageSource? emoteImage = null;
        if (line.Kind == "say" && ChatLook.Emote(line.Emote) is > 0 and var emote)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "icons", $"chat_face-{emote:00}.svg");
            if (File.Exists(path)) emoteImage = new SvgImageSource { UriSource = new Uri($"ms-appx:///Assets/icons/chat_face-{emote:00}.svg") };
        }
        return new LineRow(line.Seq, line, shown, emoteImage);
    }

    private void ApplySend(ChatRoomsSnapshot chat)
    {
        SettleSend(chat.SendJob.Token, chat.SendJob.State);
    }

    private void SettleSend(string? hookToken, string? hookState)
    {
        if (_sendGate.Settle(hookToken, hookState, DateTime.UtcNow) is not { } result) return;
        _sendToken = null;
        _sendTimer.Stop();
        _status.Text = result.State == "sent" || result.State.StartsWith("sent:", StringComparison.Ordinal)
            ? "" : HookFailures.ForChatLine(result.State) ?? HookFailures.ChatCommError;
        if (result.State == "failed:too long" && _compose.Text.Length == 0) _compose.Text = result.Text;
        RefreshActions();
    }

    private async Task MasterMemberAsync(ChatRoomFiles.MasterOp op)
    {
        if (!_isMaster || _gameRunning || _handleSwitching || _pid is not { } pid || _members.SelectedItem is not MemberRow row || row.Member.Me || _masterToken is not null) return;
        var verb = op == ChatRoomFiles.MasterOp.Kick ? "Kick" : "Designate";
        var prompt = op == ChatRoomFiles.MasterOp.Kick
            ? $"Kick {row.Member.Name} from this chat room?"
            : $"Designate {row.Member.Name} as the new room master?";
        if (!await MessageDialog.ConfirmAsync(XamlRoot, $"{verb} member", prompt, verb, safeDefault: true)) return;
        if (!_isMaster || _gameRunning || _handleSwitching || _pid != pid || _masterToken is not null) return;
        await StartMasterAsync(op, row.Member.Key, false, null);
    }

    private async Task ChangeRoomPasswordAsync()
    {
        if (!_isMaster || _gameRunning || _handleSwitching || _pid is null || _masterToken is not null) return;
        var remove = _roomLocked;
        string? password = null;
        if (remove)
        {
            if (!await MessageDialog.ConfirmAsync(XamlRoot, "Remove room password", "Remove the password from this room?", "Remove", safeDefault: true)) return;
        }
        else
        {
            password = await AskPasswordAsync("Set room password", "New password", ChatRoomFiles.MaxNewPassword, ChatRoomFiles.NewPasswordProblem);
            if (password is null) return;
            var again = await AskPasswordAsync("Confirm room password", "Confirm new password", ChatRoomFiles.MaxNewPassword, ChatRoomFiles.NewPasswordProblem);
            if (again is null) return;
            if (again != password) { _status.Text = ChatRoomFiles.ConfirmMismatch; return; }
            if (!await MessageDialog.ConfirmAsync(XamlRoot, "Update room settings", "Update this room's password?", "Update", safeDefault: true)) return;
        }
        if (_gameRunning || _handleSwitching) return;
        await StartMasterAsync(ChatRoomFiles.MasterOp.Password, 0, password is not null, password);
    }

    private Task StartMasterAsync(ChatRoomFiles.MasterOp op, int key, bool hasPassword, string? password)
    {
        if (!_isMaster || _gameRunning || _handleSwitching || _pid is not { } pid || _masterToken is not null) return Task.CompletedTask;
        var token = HookFiles.NewToken();
        if (password is { Length: > 0 } && !_savePassword(token, password))
        {
            _status.Text = HookFailures.ChatCommError;
            return Task.CompletedTask;
        }
        if (!ChatRoomFiles.Master(pid, token, op, key, password is { Length: > 0 }))
        {
            if (password is { Length: > 0 }) _dropPassword();
            _status.Text = HookFailures.ChatCommError;
            return Task.CompletedTask;
        }
        _masterToken = token;
        _masterAction = op switch { ChatRoomFiles.MasterOp.Kick => "Kicked.", ChatRoomFiles.MasterOp.Master => "New room master designated.", _ => "Room settings updated." };
        _masterPasswordSaved = password is { Length: > 0 };
        _masterSince = DateTime.UtcNow;
        _status.Text = "Updating room…";
        RefreshActions();
        return Task.CompletedTask;
    }

    private void ApplyMaster(ChatRoomsSnapshot chat)
    {
        if (_masterToken is null || chat.MasterJob.Token != _masterToken || chat.MasterJob.State is "" or "working")
        {
            if (_masterToken is { } waiting && DateTime.UtcNow - _masterSince >= HookLimits.ChatMaster && _pid is { } pid)
            {
                HookFiles.Withdraw(pid, HookContract.Requests.ChatMaster);
                if (_masterPasswordSaved) _dropPassword();
                _masterToken = null;
                _masterPasswordSaved = false;
                _status.Text = HookFailures.ChatCommError;
            }
            return;
        }
        var state = chat.MasterJob.State;
        _masterToken = null;
        if (state == "done") _status.Text = _masterAction;
        else
        {
            if (_masterPasswordSaved) _dropPassword();
            _status.Text = state switch
            {
                "failed:left" => "You're no longer in the chat room.",
                "failed:not master" => HookFailures.ChatRooms.MasterOnly,
                "failed:unlocked" => HookFailures.ChatRooms.Unlocked,
                "failed:handle changing" => HookFailures.ChatRooms.MasterHandleChanging,
                "failed:busy" => HookFailures.Busy,
                _ => HookFailures.ChatCommError,
            };
        }
        _masterPasswordSaved = false;
        RefreshActions();
    }

    private async Task JoinSelectedAsync()
    {
        if (_pid is not { } pid || _rooms.SelectedItem is not RoomRow room || _gameRunning || _handleSwitching) return;
        var nick = await AskChatNameAsync(_lastNick.Length > 0 ? _lastNick : "");
        if (nick is null || _gameRunning || _handleSwitching || _pid != pid) return;
        var token = HookFiles.NewToken();
        if (room.Room.Locked)
        {
            var password = await AskPasswordAsync("Enter room password", "Enter password.", ChatRoomFiles.MaxPasswordLength, ChatRoomFiles.PasswordProblem);
            if (password is null) return;
            if (_gameRunning || _handleSwitching || _pid != pid) return;
            if (!_savePassword(token, password)) { _status.Text = HookFailures.ChatCommError; return; }
        }
        BeginJoin(token, nick, room.Room.Locked, room.Room.Irc, room.Room.Name, false,
            () => ChatRoomFiles.Join(pid, token, room.Room.Irc, room.Room.Locked, nick));
    }

    private async Task CreateAsync()
    {
        if (_pid is not { } pid || _zones.SelectedItem is not ZoneRow zone || _gameRunning || _handleSwitching) return;
        if (await AskCreateRoomAsync(zone.Zone.Code) is not { } form) return;
        if (_gameRunning || _handleSwitching || _pid != pid) return;
        var nick = await AskChatNameAsync(_lastNick.Length > 0 ? _lastNick : "");
        if (nick is null || _gameRunning || _handleSwitching || _pid != pid) return;
        var token = HookFiles.NewToken();
        var locked = form.Password is { Length: > 0 };
        if (locked && !_savePassword(token, form.Password!)) { _status.Text = HookFailures.ChatCommError; return; }
        BeginJoin(token, nick, locked, "", form.Name, true,
            () => ChatRoomFiles.Create(pid, token, locked, form.Zone, form.Occupancy, form.Members, form.Purpose, form.Language, nick, form.Name));
    }

    private void BeginJoin(string token, string nick, bool locked, string irc, string title, bool creating, Func<bool> request)
    {
        _joinToken = token;
        _joinLocked = locked;
        _lastNick = nick;
        _roomIrc = irc;
        _title = title;
        _creating = creating;
        _roomStatus.Text = creating ? "Creating chat room…" : "Entering chat room…";
        if (!request())
        {
            if (locked) _dropPassword();
            _joinToken = null;
            _roomStatus.Text = HookFailures.ChatCommError;
        }
        RefreshActions();
    }

    private async Task<string?> AskChatNameAsync(string initial)
    {
        var name = new TextBox { Header = "Chat name", Text = initial, MaxLength = ChatRoomFiles.MaxNameBytes };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(name);
        content.Children.Add(error);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "PlayOnline Chat", Content = content,
            PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            var problem = ChatRoomFiles.NameProblem(name.Text.Trim());
            error.Message = problem ?? "";
            error.IsOpen = problem is not null;
            e.Cancel = problem is not null;
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? name.Text.Trim() : null;
    }

    private async Task<string?> AskPasswordAsync(string title, string prompt, int maxLength, Func<string, string?> validate)
    {
        var password = new PasswordBox { Header = prompt, MaxLength = maxLength };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(password);
        content.Children.Add(error);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = content,
            PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            var problem = validate(password.Password);
            error.Message = problem ?? "";
            error.IsOpen = problem is not null;
            e.Cancel = problem is not null;
        };
        var result = await dialog.ShowAsync();
        var value = result == ContentDialogResult.Primary ? password.Password : null;
        password.Password = "";
        return value;
    }

    private async Task<NewRoomForm?> AskCreateRoomAsync(int selectedZone)
    {
        var zonePicker = new ComboBox { Header = "Zone", ItemsSource = _zoneData.Select(z => new ZoneRow(z, z.Name)).ToArray(), DisplayMemberPath = "Label", MinWidth = 240 };
        zonePicker.SelectedIndex = Math.Max(0, _zoneData.ToList().FindIndex(z => z.Code == selectedZone));
        var roomName = new TextBox { Header = "Room name", MaxLength = ChatRoomFiles.MaxRoomName };
        var occupancy = new NumberBox { Header = "Maximum members", Minimum = ChatRoomFiles.MinOccupancy, Maximum = ChatRoomFiles.MaxOccupancy, Value = ChatRoomFiles.DefaultOccupancy, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var members = CategoryPicker("Members", 100);
        var purpose = CategoryPicker("Purpose", 200);
        var language = CategoryPicker("Language", 300);
        var locked = new ToggleSwitch { Header = "Password protect this room" };
        var password = new PasswordBox { Header = "New password", MaxLength = ChatRoomFiles.MaxNewPassword, IsEnabled = false };
        var confirm = new PasswordBox { Header = "Confirm password", MaxLength = ChatRoomFiles.MaxNewPassword, IsEnabled = false };
        locked.Toggled += (_, _) => { password.IsEnabled = confirm.IsEnabled = locked.IsOn; };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var content = new StackPanel { Spacing = 8 };
        foreach (var element in new Control[] { zonePicker, roomName, occupancy, members, purpose, language, locked, password, confirm, error })
            content.Children.Add(element);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Create chat room", Content = new ScrollViewer { Content = content, MaxHeight = 620 },
            PrimaryButtonText = "Create", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            string? problem = ChatRoomFiles.RoomNameProblem(roomName.Text.Trim());
            if (problem is null && (!double.IsFinite(occupancy.Value) || occupancy.Value != Math.Truncate(occupancy.Value)))
                problem = "Enter a whole number for maximum members.";
            if (problem is null && locked.IsOn) problem = ChatRoomFiles.NewPasswordProblem(password.Password);
            if (problem is null && locked.IsOn && password.Password != confirm.Password) problem = ChatRoomFiles.ConfirmMismatch;
            error.Message = problem ?? "";
            error.IsOpen = problem is not null;
            e.Cancel = problem is not null;
        };
        var result = await dialog.ShowAsync();
        var form = result == ContentDialogResult.Primary && zonePicker.SelectedItem is ZoneRow selected
            ? new NewRoomForm(selected.Zone.Code, roomName.Text.Trim(), (int)occupancy.Value,
                locked.IsOn ? password.Password : null, Code(members), Code(purpose), Code(language)) : null;
        password.Password = confirm.Password = "";
        if (form is not null)
        {
            var zoneName = _zoneData.FirstOrDefault(z => z.Code == form.Zone)?.Name ?? "Unknown";
            var question = $"Create chat room with these settings?\n\nZone: {zoneName}\nOccupancy: {form.Occupancy}\n" +
                $"Password: {(form.Password is null ? "Off" : "ON")}\nMembers: {Label(members)}\nPurpose: {Label(purpose)}\nLanguage: {Label(language)}";
            if (!await MessageDialog.ConfirmAsync(XamlRoot, "Create chat room", question, "Create", safeDefault: true)) return null;
        }
        return form;

        ComboBox CategoryPicker(string header, int range)
        {
            var rows = new[] { new CategoryRow(0, "Not set") }
                .Concat(_categories.Where(c => c.Code >= range && c.Code < range + 100).OrderBy(c => c.Code).Select(c => new CategoryRow(c.Code, c.Name))).ToArray();
            return new ComboBox { Header = header, ItemsSource = rows, DisplayMemberPath = "Label", SelectedIndex = 0 };
        }

        static int Code(ComboBox picker) => (picker.SelectedItem as CategoryRow)?.Code ?? 0;
        static string Label(ComboBox picker) => (picker.SelectedItem as CategoryRow)?.Label ?? "Not set";
    }

    private void Send()
    {
        if (_pid is not { } pid || _gameRunning || _handleSwitching || _roomIrc.Length == 0 || _sendToken is not null) return;
        var text = PolCharacters.Keep(_compose.Text.Trim().Replace('\r', ' ').Replace('\n', ' '), newlines: false).Trim();
        if (text.Length == 0) return;
        if (ShiftJis.ByteCount(text) > ChatRoomFiles.MaxTextBytes(_roomIrc, _lastNick))
        {
            _status.Text = "That message is too long to send.";
            return;
        }
        _sendToken = HookFiles.NewToken();
        var colour = _colour.SelectedIndex - 1;
        var emote = _emote.SelectedIndex;
        if (!ChatRoomFiles.Send(pid, _sendToken, text, colour, emote))
        {
            _sendToken = null;
            _status.Text = HookFailures.ChatCommError;
            return;
        }
        _sendGate.Sent(_sendToken, _compose.Text, DateTime.UtcNow);
        _sendTimer.Start();
        _compose.Text = "";
        _colour.SelectedIndex = 0;
        _emote.SelectedIndex = 0;
        _status.Text = "Sending…";
        RefreshActions();
    }

    private void Leave(bool quiet = false)
    {
        if (_pid is { } pid && (_roomIrc.Length > 0 || _joinToken is not null))
        {
            bool withdrawn = _joinToken is not null &&
                (HookFiles.Withdraw(pid, HookContract.Requests.ChatJoin) == Withdrawal.Withdrawn |
                 HookFiles.Withdraw(pid, HookContract.Requests.ChatCreate) == Withdrawal.Withdrawn);
            if (withdrawn) _dropPassword();
            else ChatRoomFiles.Leave(pid, HookFiles.NewToken(), _joinToken ?? "");
        }
        if (!quiet) _roomStatus.Text = "Left the chat room.";
        BackToLobby();
    }

    private void BackToLobby()
    {
        if (_masterToken is { } token && _pid is { } pid)
        {
            HookFiles.Withdraw(pid, HookContract.Requests.ChatMaster);
            if (_masterPasswordSaved) _dropPassword();
        }
        _masterToken = null;
        _masterPasswordSaved = false;
        _isMaster = _roomLocked = false;
        _roomIrc = "";
        _joinToken = null;
        _sendToken = null;
        _sendGate.Reset();
        _sendTimer.Stop();
        _creating = false;
        _seenSeq = 0;
        _lines.ItemsSource = null;
        _members.ItemsSource = null;
        _room.Visibility = Visibility.Collapsed;
        _lobby.Visibility = Visibility.Visible;
        RefreshActions();
    }

    private void RefreshActions()
    {
        bool loggedIn = _pid is not null && !_gameRunning;
        bool lobby = _room.Visibility != Visibility.Visible;
        bool canBrowse = loggedIn && _zones.SelectedItem is ZoneRow && _joinToken is null && _roomsToken is null;
        _refresh.IsEnabled = canBrowse;
        _previous.IsEnabled = canBrowse && _offset > 0;
        _next.IsEnabled = canBrowse && _offset + ChatRoomFiles.PageSize < _total;
        _join.IsEnabled = canBrowse && !_handleSwitching && _rooms.SelectedItem is RoomRow;
        _create.IsEnabled = loggedIn && !_handleSwitching && lobby && _zoneData.Count > 0 && _joinToken is null;
        _zones.IsEnabled = loggedIn && lobby && _roomsToken is null && _joinToken is null;
        var canCompose = _roomIrc.Length > 0 && _sendToken is null && !_gameRunning && !_handleSwitching;
        _compose.IsEnabled = canCompose;
        _colour.IsEnabled = _emote.IsEnabled = canCompose;
        _send.IsEnabled = canCompose && _compose.Text.Trim().Length > 0;
        _leave.IsEnabled = _roomIrc.Length > 0 || _joinToken is not null;
        _kick.IsEnabled = _isMaster && _members.SelectedItem is MemberRow { Member.Me: false } && _masterToken is null && !_gameRunning && !_handleSwitching;
        _designate.IsEnabled = _kick.IsEnabled;
        _roomSettings.IsEnabled = _isMaster && _masterToken is null && !_gameRunning && !_handleSwitching;
    }
}

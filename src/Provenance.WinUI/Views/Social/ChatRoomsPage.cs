using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class ChatRoomsPage : UserControl
{
    private sealed record ZoneRow(ChatZone Zone, string Label);
    private sealed record RoomRow(ChatRoomEntry Room, string Label);
    private sealed record MemberRow(ChatMember Member, string Label);
    private sealed record LineRow(long Seq, string Text);
    private sealed record CategoryRow(int Code, string Label);
    private sealed record NewRoomForm(int Zone, string Name, int Occupancy, string? Password, int Members, int Purpose, int Language);

    private readonly Func<string, string, bool> _savePassword;
    private readonly Action _dropPassword;
    private readonly StackPanel _form = new() { Spacing = 10, Padding = new Thickness(16) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _zones = new() { Header = "Zone", MinWidth = 250 };
    private readonly ListView _rooms = new() { Height = 280, DisplayMemberPath = "Label" };
    private readonly TextBlock _roomStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _lobby = new() { Spacing = 8 };
    private readonly StackPanel _room = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock _roomTitle = new() { FontSize = 20 };
    private readonly TextBlock _roomCount = new();
    private readonly ListView _members = new() { Height = 110, DisplayMemberPath = "Label" };
    private readonly ListView _lines = new() { Height = 260, DisplayMemberPath = "Text" };
    private readonly TextBox _compose = new() { Header = "Message" };
    private readonly Button _send = new() { Content = "Send" };
    private readonly Button _leave = new() { Content = "Leave room" };
    private readonly Button _kick = new() { Content = "Kick member" };
    private readonly Button _designate = new() { Content = "Make room master" };
    private readonly Button _roomSettings = new() { Content = "Room password" };
    private readonly Button _refresh = new() { Content = "Refresh rooms" };
    private readonly Button _previous = new() { Content = "Previous page" };
    private readonly Button _next = new() { Content = "Next page" };
    private readonly Button _join = new() { Content = "Join selected room" };
    private readonly Button _create = new() { Content = "Create room" };
    private int? _pid;
    private bool _gameRunning;
    private string? _zonesToken, _roomsToken, _joinToken, _sendToken;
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

    internal ChatRoomsPage(Func<string, string, bool> savePassword, Action dropPassword)
    {
        _savePassword = savePassword;
        _dropPassword = dropPassword;
        Content = new ScrollViewer { Content = _form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _form.Children.Add(new TextBlock
        {
            Text = "Browse PlayOnline chat rooms, create a room, or join an existing room while FINAL FANTASY XI is closed.",
            TextWrapping = TextWrapping.Wrap,
        });
        _form.Children.Add(_status);
        _form.Children.Add(_lobby);
        _form.Children.Add(_room);

        _lobby.Children.Add(_zones);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_refresh);
        actions.Children.Add(_previous);
        actions.Children.Add(_next);
        actions.Children.Add(_join);
        actions.Children.Add(_create);
        _lobby.Children.Add(actions);
        _lobby.Children.Add(_roomStatus);
        _lobby.Children.Add(_rooms);

        _room.Children.Add(_roomTitle);
        _room.Children.Add(_roomCount);
        _room.Children.Add(new TextBlock { Text = "Members" });
        _room.Children.Add(_members);
        var masterActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        masterActions.Children.Add(_kick);
        masterActions.Children.Add(_designate);
        masterActions.Children.Add(_roomSettings);
        _room.Children.Add(masterActions);
        _room.Children.Add(new TextBlock { Text = "Chat" });
        _room.Children.Add(_lines);
        var compose = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _compose.Width = 420;
        compose.Children.Add(_compose);
        compose.Children.Add(_send);
        compose.Children.Add(_leave);
        _room.Children.Add(compose);

        _zones.SelectionChanged += (_, _) => RequestRooms(0);
        _rooms.SelectionChanged += (_, _) => RefreshActions();
        _members.SelectionChanged += (_, _) => RefreshActions();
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
        if (wasGameRunning && !gameRunning) _status.Text = "";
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
            var name = PolCharacters.Keep(line.Name, newlines: false);
            var text = PolCharacters.Keep(line.Text, newlines: true);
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
            lines.Add(new(line.Seq, shown));
            _seenSeq = line.Seq;
        }
        if (lines.Count > 500) lines.RemoveRange(0, lines.Count - 500);
        _lines.ItemsSource = lines.ToArray();
        if (_lines.Items.Count > 0) _lines.ScrollIntoView(_lines.Items[^1]);
    }

    private void ApplySend(ChatRoomsSnapshot chat)
    {
        if (_sendToken is null || chat.SendJob.Token != _sendToken || chat.SendJob.State is "" or "working") return;
        if (chat.SendJob.State == "sent" || chat.SendJob.State.StartsWith("sent:", StringComparison.Ordinal)) _status.Text = "";
        else if (HookJob.IsFailed(chat.SendJob.State)) _status.Text = HookFailures.ChatCommError;
        else return;
        _sendToken = null;
        RefreshActions();
    }

    private async Task MasterMemberAsync(ChatRoomFiles.MasterOp op)
    {
        if (!_isMaster || _pid is not { } pid || _members.SelectedItem is not MemberRow row || row.Member.Me || _masterToken is not null) return;
        var verb = op == ChatRoomFiles.MasterOp.Kick ? "Kick" : "Designate";
        var prompt = op == ChatRoomFiles.MasterOp.Kick
            ? $"Kick {row.Member.Name} from this chat room?"
            : $"Designate {row.Member.Name} as the new room master?";
        if (!await MessageDialog.ConfirmAsync(XamlRoot, $"{verb} member", prompt, verb, safeDefault: true)) return;
        await StartMasterAsync(op, row.Member.Key, false, null);
    }

    private async Task ChangeRoomPasswordAsync()
    {
        if (!_isMaster || _pid is null || _masterToken is not null) return;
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
        await StartMasterAsync(ChatRoomFiles.MasterOp.Password, 0, password is not null, password);
    }

    private Task StartMasterAsync(ChatRoomFiles.MasterOp op, int key, bool hasPassword, string? password)
    {
        if (_pid is not { } pid) return Task.CompletedTask;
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
        if (_pid is not { } pid || _rooms.SelectedItem is not RoomRow room || _gameRunning) return;
        var nick = await AskChatNameAsync(_lastNick.Length > 0 ? _lastNick : "");
        if (nick is null) return;
        var token = HookFiles.NewToken();
        if (room.Room.Locked)
        {
            var password = await AskPasswordAsync("Enter room password", "Enter password.", ChatRoomFiles.MaxPasswordLength, ChatRoomFiles.PasswordProblem);
            if (password is null) return;
            if (!_savePassword(token, password)) { _status.Text = HookFailures.ChatCommError; return; }
        }
        BeginJoin(token, nick, room.Room.Locked, room.Room.Irc, room.Room.Name, false,
            () => ChatRoomFiles.Join(pid, token, room.Room.Irc, room.Room.Locked, nick));
    }

    private async Task CreateAsync()
    {
        if (_pid is not { } pid || _zones.SelectedItem is not ZoneRow zone || _gameRunning) return;
        if (await AskCreateRoomAsync(zone.Zone.Code) is not { } form) return;
        var nick = await AskChatNameAsync(_lastNick.Length > 0 ? _lastNick : "");
        if (nick is null) return;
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
        if (_pid is not { } pid || _gameRunning || _roomIrc.Length == 0 || _sendToken is not null) return;
        var text = PolCharacters.Keep(_compose.Text.Trim().Replace('\r', ' ').Replace('\n', ' '), newlines: false).Trim();
        if (text.Length == 0) return;
        if (ShiftJis.ByteCount(text) > ChatRoomFiles.MaxTextBytes(_roomIrc, _lastNick))
        {
            _status.Text = "That message is too long to send.";
            return;
        }
        _sendToken = HookFiles.NewToken();
        if (!ChatRoomFiles.Send(pid, _sendToken, text))
        {
            _sendToken = null;
            _status.Text = HookFailures.ChatCommError;
            return;
        }
        _compose.Text = "";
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
        _join.IsEnabled = canBrowse && _rooms.SelectedItem is RoomRow;
        _create.IsEnabled = loggedIn && lobby && _zoneData.Count > 0 && _joinToken is null;
        _zones.IsEnabled = loggedIn && lobby && _roomsToken is null && _joinToken is null;
        _send.IsEnabled = _roomIrc.Length > 0 && _sendToken is null && !_gameRunning;
        _compose.IsEnabled = _send.IsEnabled;
        _leave.IsEnabled = _roomIrc.Length > 0 || _joinToken is not null;
        _kick.IsEnabled = _isMaster && _members.SelectedItem is MemberRow { Member.Me: false } && _masterToken is null;
        _designate.IsEnabled = _kick.IsEnabled;
        _roomSettings.IsEnabled = _isMaster && _masterToken is null;
    }
}

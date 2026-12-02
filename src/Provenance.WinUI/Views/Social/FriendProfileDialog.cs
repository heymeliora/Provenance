using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal sealed class FriendProfileDialog : ContentDialog
{
    private readonly int _pid;
    private readonly PolFriend _friend;
    private readonly Func<int?> _currentPid;
    private readonly Func<bool> _gameRunning;
    private readonly ViewerResources _viewer;
    private readonly HookJobWatch _profileWatch = new();
    private readonly HookJobWatch _ffxiWatch = new();
    private readonly ComboBox _tabs = new() { Header = "Profile" };
    private readonly TextBlock _name = new() { FontSize = 20, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _identity = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly StackPanel _away = new() { Spacing = 4 };
    private readonly ScrollViewer _scroll;
    private PolProfile? _profile;
    private IReadOnlyList<ProfileChoice> _choices = [];
    private bool _changingTab;
    private int _viewRequest;
    private bool _closed;

    private FriendProfileDialog(XamlRoot root, int pid, PolFriend friend, SettingsService settings,
                                Func<int?> currentPid, Func<bool> gameRunning, Action<PolFriend> openMessage)
    {
        _pid = pid;
        _friend = friend;
        _currentPid = currentPid;
        _gameRunning = gameRunning;
        _viewer = new ViewerResources(settings);
        Title = $"PlayOnline profile · {friend.Name}";
        XamlRoot = root;
        CloseButtonText = "Close";
        if (friend.Row >= 0 && !friend.Pending && !friend.IsMe)
        {
            PrimaryButtonText = "Send message";
            PrimaryButtonClick += (_, _) => openMessage(friend);
        }

        var panel = new StackPanel { Spacing = 12, MinWidth = 420, MaxWidth = 680 };
        panel.Children.Add(_name);
        panel.Children.Add(_identity);
        panel.Children.Add(_tabs);
        panel.Children.Add(_status);
        panel.Children.Add(_rows);
        panel.Children.Add(_away);
        _scroll = new ScrollViewer { Content = panel, MaxHeight = 620, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = _scroll;
        _tabs.Visibility = Visibility.Collapsed;
        _tabs.SelectionChanged += async (_, _) =>
        {
            if (_changingTab || _tabs.SelectedIndex < 0 || _tabs.SelectedIndex >= _choices.Count) return;
            await SelectAsync(_choices[_tabs.SelectedIndex]);
        };
        Closed += (_, _) => _closed = true;
    }

    internal static async Task ShowAsync(XamlRoot root, int pid, PolFriend friend, SettingsService settings,
                                         Func<int?> currentPid, Func<bool> gameRunning, Action<PolFriend> openMessage)
    {
        var dialog = new FriendProfileDialog(root, pid, friend, settings, currentPid, gameRunning, openMessage);
        var shown = dialog.ShowAsync().AsTask();
        await dialog.LoadProfileAsync();
        await shown;
    }

    private bool SessionAvailable => !_closed && _currentPid() == _pid;

    private async Task LoadProfileAsync()
    {
        if (_gameRunning())
        {
            _status.Text = "Close FINAL FANTASY XI before viewing PlayOnline profiles.";
            return;
        }
        var token = _profileWatch.Begin(HookLimits.Profile, DateTime.UtcNow);
        if (!SocialRequests.RequestProfile(_pid, token, _friend.Row, _friend.Key))
        {
            _profileWatch.Forget();
            _status.Text = HookFailures.RequestWriteFailed;
            return;
        }
        _status.Text = "Loading the profile from PlayOnline…";
        while (_profileWatch.Running && SessionAvailable)
        {
            var snapshot = SocialSnapshotFiles.TryRead(_pid);
            if (snapshot is not null)
            {
                _profileWatch.WaitingTurn(snapshot.ProfileJob.Token, snapshot.ProfileServerBusy, DateTime.UtcNow);
                var state = snapshot.ProfileJob.Token == token && (snapshot.ProfileJob.State != "done" || snapshot.Profile is not null)
                    ? snapshot.ProfileJob.State : null;
                if (_profileWatch.Settle(state, "done", DateTime.UtcNow) is { } settled)
                {
                    if (settled == "done" && snapshot.Profile is { } profile)
                    {
                        _profile = profile;
                        ShowProfile(profile);
                        return;
                    }
                    if (settled == "timeout") HookFiles.Discard(_pid, HookContract.Requests.Profile);
                    _status.Text = ProfileFailure(settled);
                    return;
                }
            }
            await Task.Delay(250);
        }
        if (!SessionAvailable) _status.Text = HookFailures.Profile.NoAnswer;
    }

    private string ProfileFailure(string state) => state switch
    {
        "failed:no profile" => HookFailures.Profile.None,
        "failed:pending" => HookFailures.Profile.FriendsOnly,
        "failed:no schema" => HookFailures.Profile.NoSchema,
        "failed:no such friend" or "failed:friend list changed" => HookFailures.FriendListChanged,
        "failed:-5324" => _viewer.Text(0x4ab4, "Profile of %s's handle is hidden.").Replace("%s", _viewer.Filtered(_friend.Name)),
        "timeout" => HookFailures.Profile.NoAnswer,
        _ when state.StartsWith("failed:", StringComparison.Ordinal) => HookFailures.Profile.NotSent(SocialRequests.FailReason(state)),
        _ => HookFailures.Profile.NotAsked(SocialRequests.FailReason(state)),
    };

    private void ShowProfile(PolProfile profile)
    {
        _changingTab = true;
        var choices = new List<ProfileChoice> { new(_viewer.Text(0x4abe, "Handle Profile"), null) };
        if (_friend.Key.Length > 0)
            choices.AddRange(profile.Characters.Select((character, i) => new ProfileChoice(
                $"Character {i + 1} · {character.Character.Key}", character)));
        _choices = choices;
        _tabs.ItemsSource = choices.Select(choice => choice.Name).ToArray();
        _tabs.SelectedIndex = 0;
        _tabs.Visibility = choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _changingTab = false;
        RenderProfile(profile);
    }

    private async Task SelectAsync(ProfileChoice choice)
    {
        var request = ++_viewRequest;
        if (choice.Character is null)
        {
            if (_profile is not null) RenderProfile(_profile);
            return;
        }
        if (_gameRunning())
        {
            _status.Text = "Close FINAL FANTASY XI before viewing PlayOnline profiles.";
            return;
        }
        _rows.Children.Clear();
        _away.Children.Clear();
        _identity.Text = "";
        _name.Text = choice.Name;
        _status.Text = _viewer.Text(0x4a82, "Retrieving profile data…");
        var token = _ffxiWatch.Begin(HookLimits.FfxiProfile, DateTime.UtcNow);
        if (!SocialRequests.RequestFfxiProfile(_pid, token, _friend.Row, _friend.Key, choice.Character.Slot))
        {
            _ffxiWatch.Forget();
            _status.Text = HookFailures.RequestWriteFailed;
            return;
        }
        while (_ffxiWatch.Running && SessionAvailable && request == _viewRequest)
        {
            var snapshot = SocialSnapshotFiles.TryRead(_pid);
            if (snapshot is not null)
            {
                _ffxiWatch.WaitingTurn(snapshot.FfxiProfileJob.Token, snapshot.ProfileServerBusy, DateTime.UtcNow);
                var state = snapshot.FfxiProfileJob.Token == token && (snapshot.FfxiProfileJob.State != "done" || snapshot.FfxiProfile is not null)
                    ? snapshot.FfxiProfileJob.State : null;
                if (_ffxiWatch.Settle(state, "done", DateTime.UtcNow) is { } settled)
                {
                    if (settled == "done" && snapshot.FfxiProfile is { } profile && profile.Character.Key == choice.Character.Character.Key)
                    {
                        _status.Text = "";
                        _name.Text = profile.NameState == ProfileFieldState.Private
                            ? StateText(ProfileFieldState.Private) : _viewer.Filtered(profile.Name);
                        _identity.Text = FfxiProfileText.Title;
                        foreach (var row in FfxiProfileText.Rows(profile, StateText(ProfileFieldState.Private), StateText(ProfileFieldState.NotSet), _viewer.Filtered))
                            AddRow(row.Label, row.Value);
                        return;
                    }
                    if (settled == "timeout") HookFiles.Discard(_pid, HookContract.Requests.FfxiProfile);
                    _status.Text = settled == "failed:hidden" ? _viewer.Text(0x4ab6, "Selected profile is hidden.")
                        : settled == "failed:no profile" ? _viewer.Text(0x4a83, "No profile data found.")
                        : settled == "timeout" ? HookFailures.Profile.NoAnswer
                        : HookFailures.Profile.NotAsked(SocialRequests.FailReason(settled));
                    return;
                }
            }
            await Task.Delay(250);
        }
    }

    private void RenderProfile(PolProfile profile)
    {
        _status.Text = "";
        _name.Text = profile.NameState == ProfileFieldState.Private ? StateText(ProfileFieldState.Private) : _viewer.Filtered(profile.Name);
        _identity.Text = string.Join("   ", new[]
        {
            profile.Hid.Length > 0 ? "H-ID " + profile.Hid : "",
            profile.MailState == ProfileFieldState.Shown && profile.Mail.Length > 0 ? _viewer.Filtered(profile.Mail) : "",
            profile.Updated is > 0 and < 253402300800 ? "Updated " + DateTimeOffset.FromUnixTimeSeconds(profile.Updated).ToLocalTime().ToString("d MMM yyyy") : "",
            PrivacyText(profile.Level),
        }.Where(value => value.Length > 0));
        _rows.Children.Clear();
        foreach (var row in profile.Rows)
        {
            if (row.Field == "z_ficon")
            {
                var picture = row.State == ProfileFieldState.Shown
                    ? _viewer.Pictures?.Find(row.ProfilePictureId)?.Name ?? "Profile picture"
                    : StateText(row.State);
                AddRow(row.Label, picture);
                continue;
            }
            var lines = row.Lines.Where(line => line.Length > 0).Select(_viewer.Filtered).ToArray();
            AddRow(row.Label, row.State == ProfileFieldState.Shown && lines.Length > 0
                ? string.Join(Environment.NewLine, lines) : StateText(row.State == ProfileFieldState.Shown ? ProfileFieldState.NotSet : row.State));
        }
        _away.Children.Clear();
        if (!string.IsNullOrWhiteSpace(profile.Away))
        {
            _away.Children.Add(new TextBlock { Text = profile.AwayFrom, TextWrapping = TextWrapping.Wrap });
            _away.Children.Add(new TextBlock { Text = string.Join(Environment.NewLine, profile.Away.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)), TextWrapping = TextWrapping.Wrap });
        }
    }

    private void AddRow(string label, string value)
    {
        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        _rows.Children.Add(row);
    }

    private string StateText(ProfileFieldState state) => state switch
    {
        ProfileFieldState.Private => _viewer.Text(0x4a73, "Private"),
        ProfileFieldState.UnderTen => _viewer.Text(0x4a75, "Under age ten"),
        _ => _viewer.Text(0x4a81, "Not set"),
    };

    private string PrivacyText(PrivacyLevel level) => level switch
    {
        PrivacyLevel.Private => _viewer.Text(0x4a7d, "Private"),
        PrivacyLevel.FriendsOnly => _viewer.Text(0x4a7e, "Show to friends"),
        PrivacyLevel.Everyone => _viewer.Text(0x4a7c, "Show to all"),
        _ => "",
    };

    private sealed record ProfileChoice(string Name, PolFfxiCharacter? Character);
}

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Social;
using Serilog;

namespace Provenance.WinUI.Services;

internal sealed class SocialEnrichment : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly CharacterNames _names = new();
    private readonly CharacterLookups _lookups;
    private readonly FriendZoneSearch _zones = FriendZoneSearch.Retail();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int? _pid;
    private PolSocialSnapshot? _snapshot;
    private bool _gameRunning;
    private bool _gameFeedExpected;
    private bool _gameFeedLive;
    private DateTime _gameBegan;
    private DateTime _gameFeedAt;
    private bool _closed;

    internal SocialEnrichment(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _lookups = new CharacterLookups(_names) { Skip = game => _zones.IsAnon(game) };
        _zones.Changed += ZonesChanged;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    internal event Action? Changed;

    internal void Apply(int? pid, PolSocialSnapshot? snapshot, bool gameRunning)
    {
        var oldDisplay = DisplaySignature(_snapshot);
        var oldState = StateSignature;
        var wasGameRunning = _gameRunning;
        var previousSnapshot = _snapshot;
        var sessionChanged = _pid != pid;
        if (sessionChanged)
        {
            _zones.Reset();
            _lookups.Reset();
            ResetGameFeed();
        }
        if ((!wasGameRunning || sessionChanged) && gameRunning)
        {
            _gameBegan = DateTime.UtcNow;
            _gameFeedExpected = sessionChanged ? snapshot?.GameFriends ?? false : previousSnapshot?.GameFriends ?? false;
            _gameFeedLive = false;
        }
        else if (wasGameRunning && !gameRunning)
        {
            ResetGameFeed();
        }
        _pid = pid;
        _snapshot = snapshot;
        _gameRunning = gameRunning;
        if (pid is null || snapshot is null)
        {
            _zones.Reset();
            _lookups.Reset();
            Changed?.Invoke();
            return;
        }

        Process(snapshot);
        if (oldDisplay != DisplaySignature(snapshot) || oldState != StateSignature)
            Changed?.Invoke();
    }

    internal string Playing(PolFriend friend)
    {
        if (!friend.Online || friend.Pending || friend.Game is not { } game) return "";
        if (_zones.IsAnon(game)) return PlayingText.For("", FfxiWorlds.Name(game.World)).Long;
        var name = _names.Get(game.Character.Key)?.Name ?? "";
        var area = _zones.Area(game) is { } areaId ? FfxiNames.Area(areaId) : null;
        return PlayingText.For(name, FfxiWorlds.Name(game.World), area ?? _lookups.Zone(game.Character.Key)).Long;
    }

    internal string FriendLabel(PolFriend friend)
    {
        var state = friend.Pending ? "Request pending" : friend.Online ? friend.StatusLabel : "Offline";
        var playing = Playing(friend);
        var party = Party(friend);
        return $"{friend.Name} · {state}" + (playing.Length > 0 ? $" · {playing}" : "")
            + (party == PartyState.Leader ? " · Party leader" : party == PartyState.Member ? " · In party" : "");
    }

    internal PartyState Party(PolFriend friend) => friend.Online && !friend.Pending && friend.Game is { } game
        && !_zones.IsAnon(game) ? _zones.Party(game) : PartyState.None;

    internal bool ZoneTrouble => _zones.Troubled;
    internal bool FriendsLocked => _gameRunning && !_gameFeedLive;
    internal bool GameFeedFault => FriendsLocked && (!_gameFeedExpected || DateTime.UtcNow - _gameBegan >= TimeSpan.FromSeconds(45));
    internal bool CanEditFriends(PolSocialSnapshot? snapshot) => !HandleSwitching(snapshot)
        && (!_gameRunning || _gameFeedLive && snapshot?.GameWrites?.Edits == true);
    internal bool CanChangeStatus(PolSocialSnapshot? snapshot) => !HandleSwitching(snapshot)
        && (!_gameRunning || _gameFeedLive && snapshot?.GameWrites?.Status == true);
    internal bool CanSendMessages(PolSocialSnapshot? snapshot) => !HandleSwitching(snapshot)
        && (!_gameRunning || _gameFeedLive && snapshot?.GameWrites?.Send == true);
    internal bool CanEditGroups(PolSocialSnapshot? snapshot) => !_gameRunning && !HandleSwitching(snapshot);

    private static bool HandleSwitching(PolSocialSnapshot? snapshot) =>
        snapshot is { HandleJob.State: "working", HandleOp: "switch" };

    private (bool Locked, bool Fault, bool Trouble, bool Friends, bool Status, bool Messages) StateSignature =>
        (FriendsLocked, GameFeedFault, ZoneTrouble, CanEditFriends(_snapshot), CanChangeStatus(_snapshot), CanSendMessages(_snapshot));

    private void Process(PolSocialSnapshot snapshot)
    {
        var now = DateTime.UtcNow;
        if (_gameRunning)
        {
            if (snapshot.Sampler == "off")
            {
                _gameFeedExpected = false;
                _gameFeedLive = false;
            }
            else if (snapshot.Sampler == "live" && snapshot.FriendsLoaded)
            {
                _gameFeedAt = now;
                _gameFeedLive = true;
            }
        }
        _lookups.Answer(snapshot.CharacterJob.Token, snapshot.CharacterJob.State, snapshot.Character);
        _lookups.Waiting(snapshot.CharacterJob.Token, snapshot.ProfileServerBusy, now);
        if (snapshot.FriendsLoaded)
        {
            _lookups.Seen(snapshot.Friends);
            if (!_gameRunning) RequestNext(now);
            if (!_gameRunning || _gameFeedLive) _zones.Tick(snapshot.Friends);
            foreach (var friend in snapshot.Friends)
                if (friend.Online && !friend.Pending && friend.Game is { } game)
                    _names.Learn(game.Character.Key, _zones.Name(game));
        }
        else if (!_gameRunning)
        {
            _zones.Tick(null);
        }
    }

    private string DisplaySignature(PolSocialSnapshot? snapshot) => snapshot is null ? ""
        : string.Join("|", snapshot.Friends.Where(friend => friend.Online && !friend.Pending && friend.Game is not null)
            .Select(friend => $"{friend.Key}:{Playing(friend)}:{Party(friend)}"))
          + $"|{FriendsLocked}|{GameFeedFault}|{ZoneTrouble}";

    private void Tick()
    {
        if (_closed || _pid is null || _snapshot is not { } snapshot) return;
        var before = StateSignature;
        if (_gameRunning && _gameFeedLive && DateTime.UtcNow - _gameFeedAt > TimeSpan.FromSeconds(20))
        {
            _gameFeedExpected = false;
            _gameFeedLive = false;
            _zones.Reset();
            Changed?.Invoke();
        }
        if (!_gameRunning || _gameFeedLive) _zones.Tick(null);
        if (!_gameRunning) RequestNext(DateTime.UtcNow);
        if (_lookups.Answer(snapshot.CharacterJob.Token, snapshot.CharacterJob.State, snapshot.Character))
        {
            Changed?.Invoke();
            if (snapshot.FriendsLoaded) RequestNext(DateTime.UtcNow);
        }
        if (before != StateSignature) Changed?.Invoke();
    }

    private void ResetGameFeed()
    {
        _gameFeedExpected = false;
        _gameFeedLive = false;
        _gameBegan = default;
        _gameFeedAt = default;
    }

    private void RequestNext(DateTime now)
    {
        if (_pid is not { } pid || _gameRunning || _lookups.Next(now) is not { } game) return;
        try
        {
            if (!SocialRequests.RequestCharacter(pid, _lookups.Token, game.Character)) _lookups.Failed();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't request a friend's in-game character details");
            _lookups.Failed();
        }
    }

    private void ZonesChanged()
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_closed) return;
            if (_snapshot is { FriendsLoaded: true } snapshot)
                foreach (var friend in snapshot.Friends)
                    if (friend.Online && !friend.Pending && friend.Game is { } game)
                        _names.Learn(game.Character.Key, _zones.Name(game));
            Changed?.Invoke();
        });
    }

    public void Dispose()
    {
        _closed = true;
        _timer.Stop();
        _zones.Changed -= ZonesChanged;
        _zones.Reset();
        _lookups.Reset();
    }
}

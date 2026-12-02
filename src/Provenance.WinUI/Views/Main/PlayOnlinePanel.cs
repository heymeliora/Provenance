using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Credentials;
using Provenance.Common.Game;
using Provenance.Common.Game.ThirdParty;
using Provenance.Common.Hook;
using Provenance.Common.Login;
using Provenance.Common.Patcher;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Serilog;

namespace Provenance.WinUI.Views.Main;

internal sealed class PlayOnlinePanel : StackPanel
{
    private readonly SettingsService _settings;
    private readonly ICredentialService _credentials;
    private readonly PolSession _session;
    private readonly GameLaunch _launch;
    private readonly Button _login = new() { Content = "Log in to PlayOnline" };
    private readonly Button _play = new() { Content = "Play FINAL FANTASY XI" };
    private readonly Button _startAll = new() { Content = "Start all accounts" };
    private readonly Button _handles = new() { Content = "Handle List" };
    private readonly Button _logout = new() { Content = "Log out" };
    private readonly Button _cancel = new() { Content = "Cancel", IsEnabled = false };
    private readonly StatusTextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ToggleSwitch _autoLogin = new() { Header = "Log in automatically" };
    private readonly ToggleSwitch _startGame = new() { Header = "Start game immediately" };
    private CancellationTokenSource? _operation;
    private CancellationTokenSource? _multi;
    private bool _closed;
    private bool _playing;
    private string? _sessionAccountId;

    internal event Action? GameFinished;
    internal event Action? StateChanged;
    internal event Action? AccountIdentityChanged;
    internal event Action<string>? StatusChanged;
    internal event Action<int?, string?, PolSocialSnapshot?>? SocialChanged;
    internal bool CanChangeAccounts => _multi is null && _operation is null && _session.Pid is null;
    internal bool IsLoggedIn => _session.Pid is not null;
    internal bool IsMultiRunning => _multi is not null;
    internal bool GameRunning => _playing || PolUpdates.GameRunning();
    internal bool SaveChatPassword(string token, string password) => _session.Credentials.SaveChatPassword(token, password);
    internal void DropChatPassword() => _session.Credentials.DropChatPassword();
    internal void EndOrphans() => _session.Records.EndOrphans();

    internal PlayOnlinePanel(SettingsService settings, ICredentialService credentials)
    {
        _settings = settings;
        _credentials = credentials;
        _session = new PolSession(settings);
        _launch = new GameLaunch(_session, settings);
        _status.Changed += text => StatusChanged?.Invoke(text);
        Spacing = 8;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in new[] { _login, _play, _handles, _logout, _startAll, _cancel }) actions.Children.Add(button);
        Children.Add(actions);
        Children.Add(_status);
        _autoLogin.IsOn = settings.Current.AutoLogin;
        _startGame.IsOn = settings.Current.StartGameImmediately;
        _autoLogin.Toggled += (_, _) => settings.SaveChange(s => s.AutoLogin = _autoLogin.IsOn);
        _startGame.Toggled += (_, _) => settings.SaveChange(s => s.StartGameImmediately = _startGame.IsOn);
        Children.Add(_autoLogin);
        Children.Add(_startGame);

        _login.Click += async (_, _) => await LoginAsync();
        _cancel.Click += (_, _) => (_multi ?? _operation)?.Cancel();
        _startAll.Click += async (_, _) => await StartAllAsync();
        _play.Click += async (_, _) => await PlayAsync();
        _handles.Click += async (_, _) => await ShowHandlesAsync();
        _logout.Click += async (_, _) => await LogoutAsync();
        _session.SnapshotUpdated += snapshot =>
        {
            var pid = _session.Pid;
            if (pid is null) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_closed && _session.Pid == pid) ApplySocial(pid.Value, snapshot);
            });
        };
        _session.PidChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closed && _session.Pid is null) SocialChanged?.Invoke(null, null, null);
        });
        _poll.Tick += (_, _) => _session.Poll();
        _session.SessionEnded += text =>
        {
            _status.Text = text;
            Refresh();
        };
        Refresh();
    }

    internal void Refresh()
    {
        var idle = _multi is null && _operation is null && !_closed;
        _login.IsEnabled = idle && _session.Pid is null && _settings.Current.Profiles.Count > 0;
        _play.IsEnabled = _handles.IsEnabled = _logout.IsEnabled = idle && _session.Pid is not null;
        _startAll.IsEnabled = idle && _session.Pid is null && _settings.Current.Profiles.Count > 0;
        StateChanged?.Invoke();
    }

    internal void Close()
    {
        _closed = true;
        _multi?.Cancel();
        _poll.Stop();
        if (_playing) _session.ReleasePlayedSession();
        if (_operation is { } operation) operation.Cancel();
        else _session.Dispose();
    }

    internal void CancelCurrent() => (_multi ?? _operation)?.Cancel();

    internal bool CanAutoLogin
    {
        get
        {
            var settings = _settings.Current;
            if (!settings.AutoLogin || MultiAccountRules.StartsAtOpen(settings, suppressed: false)) return false;
            if (settings.SetupPending && _launch.GameFolders() is not null) return false;
            var account = ActiveAccount();
            return account is not null && _credentials.HasUsableDetails(account.Id);
        }
    }

    internal bool CanAutoStartLean => _settings.Current.StartGameImmediately && CanAutoLogin && _launch.GameFolders() is not null;

    private sealed class StatusTextBlock : TextBlock
    {
        internal event Action<string>? Changed;
        public new string Text
        {
            get => base.Text;
            set { base.Text = value; Changed?.Invoke(value); }
        }
    }

    private Account? ActiveAccount()
    {
        var settings = _settings.Current;
        return settings.Profiles.FirstOrDefault(p => p.Id == settings.ActiveProfileId) ?? settings.Profiles.FirstOrDefault();
    }

    internal async Task LoginAsync(CommandLineTarget? target = null, bool automatic = false, RestartTarget? restart = null, bool multi = false)
    {
        var settings = _settings.Current;
        var account = target?.Account ?? ActiveAccount();
        if (account is null || _operation is not null) return;

        using var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(_multi?.Token ?? CancellationToken.None);
        var token = operation.Token;
        Refresh();
        var claimed = false;
        var loggedIn = false;
        try
        {
            if (settings.SetupPending && _launch.GameFolders() is not null
                && !await SetupDialog.ShowAsync(XamlRoot, _settings)) return;
            token.ThrowIfCancellationRequested();
            if (restart is not null)
            {
                _session.QuickDrops = restart.QuickDrops;
                _session.SkipMovie = true;
                var wait = Restart.Delay(restart.QuickDrops);
                if (wait > TimeSpan.Zero)
                {
                    RestartStart.Done(restart.PolPid);
                    _cancel.IsEnabled = true;
                    _status.Text = $"Logging back in at {DateTime.Now + wait:HH:mm}";
                    await Task.Delay(wait, token);
                }
                if (RestartStart.StillWanted(_settings.ReadSaved() ?? settings, account.Id, SessionRecords.GameRunningFor) is { } why)
                {
                    _status.Text = why;
                    return;
                }
                if (account.UseOtp || !settings.AcceptedMemberAgreement) RestartStart.Done(restart.PolPid);
            }

            if (!settings.AcceptedMemberAgreement)
            {
                var region = _settings.DetectedRegion ?? PolRegion.UnitedStates;
                if (!await AgreementDialog.AskAsync(XamlRoot, region))
                {
                    _status.Text = "PlayOnline sign-in was cancelled because the member agreement was declined.";
                    return;
                }
                _settings.SaveChange(s => s.AcceptedMemberAgreement = true);
            }
            token.ThrowIfCancellationRequested();
            var details = AccountRules.PrepareLogIn(_credentials, account.Id);
            if (details.Pol is not { } pol || details.SquareEnix is not { } sea)
            {
                _status.Text = details.Problem ?? AccountRules.MissingDetailsText(_credentials.HasEntries(account.Id));
                return;
            }
            var retries = 0;
            while (true)
            {
                if (!_session.Records.TryClaimAccount(account.Id, out var inUse))
                {
                    _status.Text = inUse ?? "This account is in use in another copy of Provenance.";
                    return;
                }
                claimed = true;

                var otp = account.UseOtp
                    ? await OtpDialog.AskAsync(XamlRoot, account.OtpSource, account.OtpItem, account.OtpAccount,
                        "sea:" + sea.Username.Trim().ToLowerInvariant(), sea.Username)
                    : "";
                if (_closed || otp is null) return;

                string? lastFailure = null;
                var progress = new Progress<LaunchProgress>(message =>
                {
                    if (!_closed && _operation == operation)
                        _status.Text = string.IsNullOrEmpty(message.Detail) ? message.Stage : message.Detail;
                    if (message.Kind is LaunchProgressKind.Failed or LaunchProgressKind.Stopped) lastFailure = message.Detail;
                });
                _cancel.IsEnabled = true;
                _status.Text = "Logging in to PlayOnline";
                var result = await _launch.LogInAsync(new LaunchLogin(account, pol, sea, otp, account.HomeSlot,
                    false, target?.Profile, progress, () => AskHandleName(token), Platform: target?.Platform,
                    Character: target?.Character, World: target?.World), token);
                loggedIn = result.Code == 0;
                if (loggedIn && restart is null && target is null) Restart.Clear(account.Id);
                if (restart is not null)
                {
                    var outcome = Restart.Judge(result.Code, result.Refusal, lastFailure);
                    RestartStart.Done(restart.PolPid);
                    if (outcome == RestartEnd.GiveAndStop) Restart.Stop(account.Id);
                    if (outcome == RestartEnd.TryAgain && !token.IsCancellationRequested)
                    {
                        _session.Records.ReleaseClaim();
                        claimed = false;
                        var wait = Restart.Delay(++retries);
                        _status.Text = $"PlayOnline is unavailable. Trying again at {DateTime.Now + wait:HH:mm}.";
                        await Task.Delay(wait, token);
                        if (RestartStart.StillWanted(_settings.ReadSaved() ?? settings, account.Id, SessionRecords.GameRunningFor) is { } why)
                        {
                            _status.Text = why;
                            return;
                        }
                        continue;
                    }
                }
                if (_closed) return;
                if (multi && !loggedIn && AccountFailures.Classify(result.Code, result.Refusal, account.UseOtp) == AccountFailureKind.Credential)
                    _settings.SaveChange(s =>
                    {
                        if (s.MultiAccounts.FirstOrDefault(e => e.ProfileId == account.Id) is not { } entry) return;
                        entry.Enabled = false;
                        entry.CredentialsRefused = true;
                        entry.Problem = lastFailure ?? "The saved login details were refused.";
                    });
                var failure = AccountRules.LoginFailure(result.Code, lastFailure, automatic);
                if (!loggedIn && failure.AutoOff) _autoLogin.IsOn = false;
                _status.Text = loggedIn ? "Logged in to PlayOnline"
                    : result.Code == LoginCodes.Cancelled ? "The login was cancelled."
                    : failure.Text;
                if (loggedIn)
                {
                    _sessionAccountId = account.Id;
                    if (_session.Pid is { } pid && SocialSnapshotFiles.TryRead(pid) is { } snapshot)
                        ApplySocial(pid, snapshot);
                    _poll.Start();
                }
                break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed) _status.Text = "The login was cancelled.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "PlayOnline login failed");
            if (!_closed) _status.Text = "Provenance couldn't log in to PlayOnline.";
        }
        finally
        {
            if (restart is not null) RestartStart.Done(restart.PolPid);
            if (claimed && !loggedIn) _session.Records.ReleaseClaim();
            _operation = null;
            if (_closed) _session.Dispose();
            else
            {
                _cancel.IsEnabled = false;
                Refresh();
            }
        }
        if (loggedIn && !_closed && !multi && (target is not null || settings.StartGameImmediately))
            await PlayAsync();
    }

    private void ApplySocial(int pid, PolSocialSnapshot snapshot)
    {
        if (_sessionAccountId is null) return;
        LearnAccountIdentity(snapshot);
        SocialChanged?.Invoke(pid, _sessionAccountId, snapshot);
    }

    private void LearnAccountIdentity(PolSocialSnapshot snapshot)
    {
        var settings = _settings.Current;
        if (settings.Profiles.FirstOrDefault(p => p.Id == _sessionAccountId) is not { } account) return;
        var changed = AutoLogin.Learn(account, snapshot);
        if (!string.IsNullOrWhiteSpace(snapshot.MyHandle))
        {
            var key = snapshot.Handles.FirstOrDefault(handle => handle.Active)?.Key;
            if (account.HandleName != snapshot.MyHandle || account.DisplayName != snapshot.MyHandle
                || !string.IsNullOrEmpty(key) && account.HandleKey != key
                || snapshot.MyProfilePictureId >= 0 && account.ProfilePictureId != snapshot.MyProfilePictureId)
            {
                account.HandleName = account.DisplayName = snapshot.MyHandle;
                if (!string.IsNullOrEmpty(key)) account.HandleKey = key;
                if (snapshot.MyProfilePictureId >= 0) account.ProfilePictureId = snapshot.MyProfilePictureId;
                changed = true;
            }
        }
        if (!changed) return;
        _settings.Save(settings);
        AccountIdentityChanged?.Invoke();
    }

    private string? AskHandleName(CancellationToken token)
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
            {
                if (_closed || token.IsCancellationRequested)
                {
                    completion.TrySetResult(null);
                    return;
                }
                try
                {
                    var name = new TextBox { Header = "PlayOnline handle name" };
                    var dialog = new ContentDialog
                    {
                        XamlRoot = XamlRoot,
                        Title = "Create a PlayOnline handle",
                        Content = name,
                        PrimaryButtonText = "Continue",
                        CloseButtonText = "Cancel",
                    };
                    completion.TrySetResult(await dialog.ShowAsync() == ContentDialogResult.Primary ? name.Text.Trim() : null);
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            }))
            return null;

        try { return completion.Task.WaitAsync(token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
    }

    private async Task<bool> PlayAsync(bool detach = false)
    {
        if (_closed || _operation is not null || _session.Pid is not { } pid) return false;
        using var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(_multi?.Token ?? CancellationToken.None);
        var token = operation.Token;
        Refresh();
        _cancel.IsEnabled = true;
        try
        {
            if (_launch.GameFolders() is null)
            {
                _status.Text = "Provenance couldn't find the FINAL FANTASY XI installation.";
                return false;
            }
            if (AccountBlock(pid) is { } blocked)
            {
                _status.Text = blocked;
                return false;
            }

            _status.Text = "Checking for FINAL FANTASY XI updates";
            var playSwitch = await _launch.PlaySwitchAsync(token, fresh: true);
            if (!playSwitch.PlayOn && !playSwitch.PatchOn)
            {
                _status.Text = PlaySwitch.Text(playSwitch);
                return false;
            }
            var progress = new Progress<PatchProgress>(patch =>
            {
                if (!_closed && _operation == operation) _status.Text = patch.Text;
            });
            var update = await _launch.UpdateGameAsync(progress, token);
            if (!update.Done)
            {
                if (update.Error is { } ex && !update.Cancelled) Log.Error(ex, "FINAL FANTASY XI update failed");
                _status.Text = update.Cancelled ? "The FINAL FANTASY XI update was stopped."
                    : "The FINAL FANTASY XI update didn't finish.";
                return false;
            }
            if (!playSwitch.PlayOn)
            {
                _status.Text = PlaySwitch.Text(playSwitch);
                return false;
            }

            string? linkFailure = null;
            var linked = await _launch.LinkAsync(_ => false, text => linkFailure = text, text => _status.Text = text,
                () => null, null, SocialSnapshotFiles.TryRead,
                text => MessageDialog.ConfirmAsync(XamlRoot, PreLaunchLink.Title, text, "Continue"));
            if (linked != PreLaunchResult.Play)
            {
                if (linked == PreLaunchResult.ShowHandles) await ShowHandlesAsync();
                _status.Text = linkFailure ?? "Link the remaining Content IDs before starting FINAL FANTASY XI.";
                return false;
            }
            if (AccountBlock(pid) is { } held)
            {
                _status.Text = held;
                return false;
            }

            var notice = await _launch.FinishWindowerUpdateAsync(text => _status.Text = text, token);
            if (notice is not null) _status.Text = notice;
            _launch.WriteOptions(_sessionAccountId);
            var backup = await _launch.BackUpAsync(null, text => _status.Text = text);
            if (backup is not null) Log.Warning("FINAL FANTASY XI settings backup: {Problem}", backup);
            token.ThrowIfCancellationRequested();
            _cancel.IsEnabled = false;
            if (_closed || _session.Pid != pid) return false;
            _status.Text = "Starting FINAL FANTASY XI";
            var signal = _launch.SignalPlay();
            if (!signal.Sent)
            {
                Log.Error(signal.Error, "Could not signal Play");
                _status.Text = signal.KeyProblem ?? "Provenance couldn't tell PlayOnline to start the game.";
                return false;
            }

            _session.WatchGame();
            if (await _launch.WaitForPlayAnswerAsync() is { } failed)
            {
                _status.Text = failed;
                return false;
            }
            if (_closed)
            {
                _session.ReleasePlayedSession();
                return false;
            }
            if (detach)
            {
                try { await GameWindow.WaitUntilUpAsync(pid, MultiAccountRules.GameUpLimit, token); }
                finally
                {
                    _session.ReleasePlayedSession();
                    _sessionAccountId = null;
                }
                return true;
            }
            _playing = true;
            _status.Text = "FINAL FANTASY XI is running";
            try { await GameWindow.BringForwardWhenUpAsync(pid); }
            catch (Exception ex) { Log.Warning(ex, "Could not bring the game window to the front"); }
            var exit = await _session.WaitForExitAsync();
            _playing = false;
            _session.GameExited();
            _sessionAccountId = null;
            if (_closed) return false;
            var ended = HookExitText.GameEndedText(exit);
            _status.Text = ended ?? "FINAL FANTASY XI closed";
            if (ended is null && (exit == (int)HookExit.Dropped || _settings.Current.ExitAfterGameExits))
                GameFinished?.Invoke();
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed) _status.Text = "Starting FINAL FANTASY XI was cancelled.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't start FINAL FANTASY XI");
            if (!_closed) _status.Text = "Provenance couldn't start FINAL FANTASY XI.";
        }
        finally
        {
            _operation = null;
            if (_closed) _session.Dispose();
            else
            {
                _cancel.IsEnabled = false;
                Refresh();
            }
        }
        return false;
    }

    internal async Task StartAllAsync()
    {
        if (_closed || !CanChangeAccounts) return;
        var settings = _settings.Current;
        var platform = settings.ThirdPartyHookPlatform;
        if (platform is not (ThirdPartyHook.Windower or ThirdPartyHook.Ashita))
        {
            _status.Text = "Choose Windower or Ashita in Settings before starting all accounts.";
            return;
        }
        var entries = MultiAccountRules.RunEntries(settings.MultiAccounts, settings.Profiles.Select(p => p.Id));
        if (entries.Count == 0)
        {
            _status.Text = "Turn on at least one account in Multi-account settings.";
            return;
        }
        var missing = MultiAccountRules.WithoutProfile(entries);
        if (missing.Count > 0)
        {
            _status.Text = MultiAccountRules.NoProfileText(platform, missing.Select(e =>
                AccountNames.Of(settings.Profiles, settings.Profiles.First(p => p.Id == e.ProfileId))).ToArray());
            return;
        }

        using var run = _multi = new CancellationTokenSource();
        var token = run.Token;
        Refresh();
        var started = 0;
        var failed = false;
        try
        {
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (SessionRecords.GameRunningFor(entry.ProfileId)) continue;
                if (settings.Profiles.FirstOrDefault(p => p.Id == entry.ProfileId) is not { } profile) continue;
                _cancel.IsEnabled = true;
                var target = new CommandLineTarget(profile, platform, entry.ThirdPartyHookProfile);
                await LoginAsync(target, multi: true);
                var played = false;
                if (!token.IsCancellationRequested && _session.Pid is not null)
                    played = await PlayAsync(detach: true);
                if (played) started++;
                if (!played && _session.Pid is not null) await Task.Run(_session.StopHold);
                token.ThrowIfCancellationRequested();
                if (played) continue;
                failed = true;
                if (!settings.MultiContinueOnError) return;
            }
            _status.Text = failed ? $"Started {started} account(s). Some accounts couldn't start."
                : $"Started {started} account(s).";
            if (!failed && settings.MultiCloseWhenFinished) GameFinished?.Invoke();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed) _status.Text = "Stopped starting accounts.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't start all accounts");
            if (!_closed) _status.Text = "Provenance couldn't finish starting all accounts.";
        }
        finally
        {
            _multi = null;
            if (!_closed)
            {
                _cancel.IsEnabled = false;
                Refresh();
            }
        }
    }

    private Task ShowHandlesAsync() => _session.Pid is { } pid
        ? HandlesDialog.ShowAsync(XamlRoot, pid, () => !_closed && _session.Pid == pid)
        : Task.CompletedTask;

    private static string? AccountBlock(int pid) =>
        SocialSnapshotFiles.TryRead(pid) is { } snapshot ? PolAccountNotices.PlayBlockedReason(snapshot) : null;

    private async Task LogoutAsync()
    {
        using var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(_multi?.Token ?? CancellationToken.None);
        _poll.Stop();
        Refresh();
        try
        {
            await Task.Run(_session.StopHold);
            if (!_closed) _status.Text = "Logged out of PlayOnline";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "PlayOnline logout failed");
            if (!_closed) _status.Text = "Provenance couldn't log out of PlayOnline.";
        }
        finally
        {
            _operation = null;
            if (_closed) _session.Dispose();
            else
            {
                if (_session.Pid is not null) _poll.Start();
                Refresh();
            }
        }
    }
}

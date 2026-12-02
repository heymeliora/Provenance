using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Credentials;
using Provenance.Common.Login;
using Provenance.Common.Otp;
using Provenance.Common.Settings;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.ViewModels.Main;
using Serilog;

namespace Provenance.WinUI.Views.Main;

internal sealed class AccountsPage : UserControl
{
    private readonly SettingsService _settings;
    private readonly ListView _accounts = new() { DisplayMemberPath = "Name" };
    private readonly Button _add = new() { Content = "Add account" };
    private readonly Button _order = new() { Content = "Account order" };
    private readonly Button _edit = new() { Content = "Edit account" };
    private readonly ICredentialService _credentials = new CredentialService();
    private readonly PlayOnlinePanel _playOnline;
    private readonly Button _remove = new() { Content = "Remove account" };
    private bool _refreshing;

    internal AccountsPage(SettingsService settings)
    {
        _settings = settings;
        _playOnline = new PlayOnlinePanel(settings, _credentials);
        var panel = new Grid { RowSpacing = 12 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_add);
        actions.Children.Add(_order);
        actions.Children.Add(_edit);
        actions.Children.Add(_remove);
        panel.Children.Add(actions);
        Grid.SetRow(_accounts, 1);
        panel.Children.Add(_accounts);
        Grid.SetRow(_playOnline, 2);
        panel.Children.Add(_playOnline);
        Content = panel;

        _accounts.SelectionChanged += (_, _) =>
        {
            RefreshActions();
            if (!_refreshing && _accounts.SelectedItem is Row account)
                _settings.SaveChange(s => s.ActiveProfileId = account.Id);
        };
        _order.Click += async (_, _) =>
        {
            await ShowOrderAsync();
            Refresh();
        };
        _add.Click += async (_, _) =>
        {
            await AccountEditor.ShowAsync(XamlRoot, new Account(), requireAll: true, SaveNew, adding: true);
            Refresh();
        };
        _edit.Click += async (_, _) =>
        {
            if (_accounts.SelectedItem is not Row row) return;
            var account = _settings.Current.Profiles.FirstOrDefault(p => p.Id == row.Id);
            if (account is null) return;
            var problem = _settings.Current.MultiAccounts.FirstOrDefault(entry => entry.ProfileId == account.Id)?.Problem;
            var required = AccountRules.NeedsAllDetails(_credentials.HasUsableDetails(account.Id), problem);
            await AccountEditor.ShowAsync(XamlRoot, account, required, typed => SaveEdit(account, typed));
            Refresh();
        };
        _remove.Click += async (_, _) => await RemoveAsync();
        _playOnline.StateChanged += RefreshActions;
        _playOnline.AccountIdentityChanged += Refresh;
        Refresh();
    }

    internal void Close() => _playOnline.Close();
    internal void EndOrphans() => _playOnline.EndOrphans();
    internal Task RunCommandLineAsync(CommandLineTarget target) => _playOnline.LoginAsync(target);
    internal Task RunRestartAsync(RestartTarget restart) => _playOnline.LoginAsync(restart.Target, restart: restart);
    internal bool CanAutoLogin => _playOnline.CanAutoLogin;
    internal bool CanAutoStartLean => _playOnline.CanAutoStartLean;
    internal void CancelCurrent() => _playOnline.CancelCurrent();
    internal Task RunAutomaticLoginAsync() => _playOnline.LoginAsync(automatic: true);
    internal Task RunMultiAccountAsync() => _playOnline.StartAllAsync();
    internal bool CanRepair => _playOnline.CanChangeAccounts;
    internal bool IsLoggedIn => _playOnline.IsLoggedIn;
    internal bool IsMultiRunning => _playOnline.IsMultiRunning;
    internal bool GameRunning => _playOnline.GameRunning;
    internal bool SaveChatPassword(string token, string password) => _playOnline.SaveChatPassword(token, password);
    internal void DropChatPassword() => _playOnline.DropChatPassword();
    internal event Action? AccountsChanged;
    internal event Action<string>? StatusChanged
    {
        add => _playOnline.StatusChanged += value;
        remove => _playOnline.StatusChanged -= value;
    }
    internal event Action<int?, string?, PolSocialSnapshot?>? SocialChanged
    {
        add => _playOnline.SocialChanged += value;
        remove => _playOnline.SocialChanged -= value;
    }

    internal event Action? GameFinished
    {
        add => _playOnline.GameFinished += value;
        remove => _playOnline.GameFinished -= value;
    }

    private async Task RemoveAsync()
    {
        if (_accounts.SelectedItem is not Row row) return;
        var prompt = $"Remove {row.Name}, its saved passwords and its saved messages from this PC? Your PlayOnline account itself won't change.";
        if (!await MessageDialog.ConfirmAsync(XamlRoot, "Remove account", prompt, "Remove", safeDefault: true)) return;

        if (Remove(row.Id) is { } problem)
            await MessageDialog.ShowNoticeAsync(XamlRoot, "Remove account", problem, offerLogs: true);
        Refresh();
    }

    private string? Remove(string id)
    {
        try
        {
            using var gate = _settings.HoldLock();
            if (gate is null) return "Provenance couldn't lock the settings file. Try again.";

            _credentials.DeleteProfile(id);
            AccountMessages.Delete(id);

            var settings = _settings.Current;
            settings.Profiles.RemoveAll(p => p.Id == id);
            settings.MultiAccounts.RemoveAll(e => e.ProfileId == id);
            if (settings.ActiveProfileId == id)
                settings.ActiveProfileId = settings.Profiles.FirstOrDefault()?.Id ?? "";
            if (!_settings.Save(settings)) return "Provenance couldn't save the updated account list.";
            KeePassXc.ForgetIfUnused(_settings.ReadSaved()?.Profiles ?? settings.Profiles);
            return null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't remove the account {Id}", id);
            return "Provenance couldn't remove this account's saved details.";
        }
    }

    private string? SaveNew(AccountDialogResult typed)
    {
        var account = new Account();
        var polSaved = false;
        var seaSaved = false;
        var committed = false;
        var settings = _settings.Current;
        var previousSelection = settings.ActiveProfileId;
        var previousLastSlot = settings.LastHomeSlot;
        var previousSlots = settings.Profiles.Select(p => (Profile: p, Slot: p.HomeSlot)).ToArray();
        try
        {
            using var gate = _settings.HoldLock();
            if (gate is null) return "Provenance couldn't lock the settings file. Try again.";
            var saved = _settings.ReadSaved();
            var profiles = saved?.Profiles ?? _settings.Current.Profiles;
            if (profiles.Any(p => string.Equals(_credentials.ReadPolId(p.Id), typed.PolId, StringComparison.OrdinalIgnoreCase)))
                return "This PlayOnline ID is already saved on another account.";

            var masked = AccountRules.MaskedId(typed.PolId);
            var name = masked;
            for (int n = 2; profiles.Any(p => string.Equals(p.DisplayName, name, StringComparison.Ordinal)); n++)
                name = $"{masked} {n}";

            _credentials.SavePolAccount(account.Id, new PolAccount(typed.PolId, typed.PolPassword));
            polSaved = true;
            _credentials.SaveSquareEnixAccount(account.Id, new SquareEnixAccount(typed.SeaId, typed.SeaPassword));
            seaSaved = true;

            account.DisplayName = name;
            account.UseOtp = typed.UseOtp;
            account.OtpSource = typed.OtpSource;
            account.OtpItem = typed.OtpItem;
            account.OtpAccount = typed.OtpAccount;
            settings.Profiles.Add(account);
            HomeSlots.Assign(settings, saved);
            settings.ActiveProfileId = account.Id;
            committed = _settings.Save(settings);
            return committed ? null : "Provenance couldn't save the account settings.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't add an account");
            return "Provenance couldn't add the account.";
        }
        finally
        {
            if (!committed)
            {
                settings.Profiles.Remove(account);
                settings.ActiveProfileId = previousSelection;
                settings.LastHomeSlot = previousLastSlot;
                foreach (var (profile, slot) in previousSlots) profile.HomeSlot = slot;
                if (polSaved || seaSaved)
                {
                    try { _credentials.DeleteProfile(account.Id); }
                    catch (Exception ex) { Log.Warning(ex, "Couldn't remove credentials after an unsuccessful account save"); }
                }
            }
        }
    }

    private string? SaveEdit(Account account, AccountDialogResult typed)
    {
        try
        {
            if (typed.PolId.Length > 0 && _settings.Current.Profiles.Any(p => p.Id != account.Id &&
                    string.Equals(_credentials.ReadPolId(p.Id), typed.PolId, StringComparison.OrdinalIgnoreCase)))
                return "This PlayOnline ID is already saved on another account.";

            var polEdit = AccountRules.SideEditOf(typed.PolId, typed.PolPassword);
            var seaEdit = AccountRules.SideEditOf(typed.SeaId, typed.SeaPassword);
            var pol = polEdit == AccountRules.SideEdit.Keep ? null : _credentials.LoadPolAccount(account.Id);
            var sea = seaEdit == AccountRules.SideEdit.Fill ? _credentials.LoadSquareEnixAccount(account.Id) : null;
            if (AccountRules.FillFailed(polEdit, pol, seaEdit, sea))
                return "Some saved login details are unavailable. Enter both the ID and password to replace them.";

            var changedLogin = AccountRules.ChangesLogIn(typed, _credentials.ReadIds(account.Id),
                account.UseOtp, account.OtpSource, account.OtpItem, account.OtpAccount);
            if (polEdit != AccountRules.SideEdit.Keep)
                _credentials.SavePolAccount(account.Id, new PolAccount(
                    typed.PolId.Length > 0 ? typed.PolId : pol!.PolId,
                    typed.PolPassword.Length > 0 ? typed.PolPassword : pol!.Password));
            try
            {
                if (seaEdit != AccountRules.SideEdit.Keep)
                    _credentials.SaveSquareEnixAccount(account.Id, new SquareEnixAccount(
                        typed.SeaId.Length > 0 ? typed.SeaId : sea!.Username,
                        typed.SeaPassword.Length > 0 ? typed.SeaPassword : sea!.Password));
            }
            catch
            {
                if (polEdit != AccountRules.SideEdit.Keep)
                {
                    if (pol is null) _credentials.DeletePolAccount(account.Id);
                    else _credentials.SavePolAccount(account.Id, pol);
                }
                throw;
            }

            _settings.SaveChange(settings =>
            {
                if (settings.Profiles.FirstOrDefault(p => p.Id == account.Id) is not { } profile) return;
                profile.UseOtp = typed.UseOtp;
                profile.OtpSource = typed.OtpSource;
                profile.OtpItem = typed.OtpItem;
                profile.OtpAccount = typed.OtpAccount;
                if (!changedLogin || settings.MultiAccounts.FirstOrDefault(e => e.ProfileId == account.Id && e.CredentialsRefused) is not { } blocked)
                    return;
                blocked.CredentialsRefused = false;
                blocked.Problem = null;
                blocked.Enabled = true;
            });
            return _settings.SaveProblem;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't save the account details");
            return "Provenance couldn't save the account details.";
        }
    }

    private Row[] Rows()
    {
        var profiles = _settings.Current.Profiles;
        return profiles.Select(p => new Row(p.Id, AccountNames.Of(profiles, p))).ToArray();
    }

    private void Refresh()
    {
        _refreshing = true;
        var rows = Rows();
        _accounts.ItemsSource = rows;
        _accounts.SelectedItem = rows.FirstOrDefault(row => row.Id == _settings.Current.ActiveProfileId) ?? rows.FirstOrDefault();
        _refreshing = false;
        _playOnline.Refresh();
        AccountsChanged?.Invoke();
    }

    private void RefreshActions()
    {
        var idle = _playOnline.CanChangeAccounts;
        _accounts.IsEnabled = _add.IsEnabled = idle;
        _order.IsEnabled = idle && _accounts.Items.Count > 1;
        _edit.IsEnabled = _remove.IsEnabled = idle && _accounts.SelectedItem is Row;
    }

    private async Task ShowOrderAsync()
    {
        var list = new ListView { DisplayMemberPath = "Name", MaxHeight = 320, ItemsSource = Rows(), SelectedIndex = 0 };
        var up = new Button { Content = "Move up" };
        var down = new Button { Content = "Move down" };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(up);
        buttons.Children.Add(down);
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(list);
        content.Children.Add(buttons);

        void RefreshButtons()
        {
            up.IsEnabled = list.SelectedIndex > 0;
            down.IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex < list.Items.Count - 1;
        }

        void Move(int offset)
        {
            if (list.SelectedItem is not Row row) return;
            _settings.SaveChange(settings =>
            {
                var profiles = settings.Profiles;
                var from = profiles.FindIndex(p => p.Id == row.Id);
                var to = from + offset;
                if (from < 0 || to < 0 || to >= profiles.Count) return;
                (profiles[from], profiles[to]) = (profiles[to], profiles[from]);
            });
            var rows = Rows();
            list.ItemsSource = rows;
            list.SelectedItem = rows.FirstOrDefault(item => item.Id == row.Id);
            RefreshButtons();
        }

        list.SelectionChanged += (_, _) => RefreshButtons();
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        RefreshButtons();

        await new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Account order",
            Content = content,
            CloseButtonText = "Close",
        }.ShowAsync();
    }

    public sealed record Row(string Id, string Name);
}

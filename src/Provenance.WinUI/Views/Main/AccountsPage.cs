using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Provenance.Common.Game;
using Provenance.Common.Install;
using Provenance.Common.PolFormat;
using Provenance.Common.Credentials;
using Provenance.Common.Login;
using Provenance.Common.Otp;
using Provenance.Common.Settings;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Services;
using Provenance.WinUI.ViewModels.Main;
using Provenance.WinUI.Controls;
using Serilog;

namespace Provenance.WinUI.Views.Main;

internal sealed class AccountsPage : UserControl
{
    private readonly SettingsService _settings;
    private readonly ListView _accounts = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly Grid _accountActions = new() { ColumnSpacing = 8, RowSpacing = 6 };
    private readonly Grid _accountList = new();
    private readonly Border _accountCard;
    private readonly Border _emptyState;
    private readonly Button _add = new() { Content = "Add account" };
    private readonly Button _order = new() { Content = "Account order" };
    private readonly Button _edit = new() { Content = "Edit account" };
    private readonly ICredentialService _credentials = new CredentialService();
    private readonly PlayOnlinePanel _playOnline;
    private readonly Button _remove = new() { Content = "Remove account" };
    private bool _refreshing;
    private bool? _wideLayout;

    internal AccountsPage(SettingsService settings, SocialEnrichment enrichment)
    {
        _settings = settings;
        _playOnline = new PlayOnlinePanel(settings, _credentials, enrichment);
        FluentSurface.Accent(_add);
        var content = new Grid
        {
            Padding = new Thickness(20),
            RowSpacing = 16,
            ColumnSpacing = 16,
            MaxWidth = 1120,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var accountSection = new StackPanel { Spacing = 10 };
        var accountHeader = new Grid { ColumnSpacing = 8 };
        accountHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        accountHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        accountHeader.Children.Add(new TextBlock
        {
            Text = "Saved accounts",
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(_add, 1);
        accountHeader.Children.Add(_add);
        accountSection.Children.Add(accountHeader);
        _accountActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _accountActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _accountActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _accountActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _accountActions.Children.Add(_order);
        Grid.SetColumn(_edit, 1);
        _accountActions.Children.Add(_edit);
        Grid.SetRow(_remove, 1);
        Grid.SetColumnSpan(_remove, 2);
        _accountActions.Children.Add(_remove);
        accountSection.Children.Add(_accountActions);
        _accountList.MinHeight = 168;
        _accountList.MaxHeight = 360;
        _accountList.Height = 168;
        _accounts.MaxHeight = 360;
        _accountList.Children.Add(_accounts);
        accountSection.Children.Add(_accountList);
        _accountCard = FluentSurface.Card(accountSection);
        content.Children.Add(_accountCard);
        Grid.SetColumn(_playOnline, 1);
        content.Children.Add(_playOnline);
        var welcome = new StackPanel
        {
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 560,
        };
        welcome.Children.Add(new SymbolIcon(Symbol.Contact) { Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Center });
        welcome.Children.Add(new TextBlock
        {
            Text = "Your accounts, ready to play",
            Style = (Style)Application.Current.Resources["TitleTextBlockStyle"],
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        welcome.Children.Add(new TextBlock
        {
            Text = "Add a PlayOnline account to sign in, launch FINAL FANTASY XI, and manage your friends. Your login details are stored securely in Windows Credential Manager.",
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        var addFirstAccount = new Button { Content = "Add PlayOnline account", MinWidth = 220, MinHeight = 42 };
        FluentSurface.Accent(addFirstAccount);
        addFirstAccount.Click += async (_, _) => await AddAccountAsync();
        welcome.Children.Add(addFirstAccount);
        _emptyState = FluentSurface.Card(welcome, new Thickness(32));
        _emptyState.MinHeight = 300;
        _emptyState.MaxWidth = 760;
        _emptyState.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumnSpan(_emptyState, 2);
        content.Children.Add(_emptyState);
        void SetLayout(double width)
        {
            var wide = width >= 940;
            if (_wideLayout == wide) return;
            _wideLayout = wide;
            content.RowDefinitions.Clear();
            if (wide)
            {
                if (content.ColumnDefinitions.Count < 2)
                {
                    content.ColumnDefinitions.Clear();
                    content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
                    content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                }
                Grid.SetColumn(_accountCard, 0);
                Grid.SetRow(_accountCard, 0);
                Grid.SetColumn(_playOnline, 1);
                Grid.SetRow(_playOnline, 0);
                Grid.SetColumnSpan(_emptyState, 2);
            }
            else
            {
                content.ColumnDefinitions.Clear();
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(_accountCard, 0);
                Grid.SetColumn(_playOnline, 0);
                Grid.SetRow(_accountCard, 0);
                Grid.SetRow(_playOnline, 1);
                Grid.SetColumnSpan(_emptyState, 1);
            }
        }
        content.SizeChanged += (_, args) => SetLayout(args.NewSize.Width);
        SetLayout(ActualWidth);
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content,
        };


        _accounts.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid ColumnSpacing="10" Padding="4">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="Auto" />
                        <ColumnDefinition Width="*" />
                    </Grid.ColumnDefinitions>
                    <PersonPicture DisplayName="{Binding Name}" ProfilePicture="{Binding Avatar}" Width="40" Height="40" />
                    <TextBlock Grid.Column="1" Text="{Binding Name}" VerticalAlignment="Center" />
                </Grid>
            </DataTemplate>
            """);
        _accounts.SelectionChanged += (_, _) =>
        {
            RefreshActions();
            if (!_refreshing && _accounts.SelectedItem is Row account)
            {
                _settings.SaveChange(s => s.ActiveProfileId = account.Id);
                _playOnline.Refresh();
            }
        };
        _order.Click += async (_, _) =>
        {
            await ShowOrderAsync();
            Refresh();
        };
        _add.Click += async (_, _) => await AddAccountAsync();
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
        _playOnline.FriendActivated += friend => FriendActivated?.Invoke(friend);
        _accounts.IsEnabled = _add.IsEnabled = _order.IsEnabled = _edit.IsEnabled = _remove.IsEnabled = true;
        Refresh();
    }

    internal void Close() => _playOnline.Close();
    internal void EndOrphans() => _playOnline.EndOrphans();
    internal void StartEarly(bool loginComing) => _playOnline.StartEarly(loginComing);
    internal Task RunCommandLineAsync(CommandLineTarget target) => _playOnline.LoginAsync(target);
    internal Task RunRestartAsync(RestartTarget restart) => _playOnline.LoginAsync(restart.Target, restart: restart);
    internal bool CanAutoLogin => _playOnline.CanAutoLogin;
    internal bool CanAutoStartLean => _playOnline.CanAutoStartLean;
    internal string PrimaryActionText => _playOnline.PrimaryActionText;
    internal bool CanRunPrimaryAction => _playOnline.CanRunPrimaryAction;
    internal bool CanStartAllAccounts => _playOnline.CanStartAllAccounts;
    internal string SelectedProfileName => _settings.Current.Profiles.FirstOrDefault(p => p.Id == _settings.Current.ActiveProfileId) is { } active
        ? AccountNames.Of(_settings.Current.Profiles, active) : _settings.Current.Profiles.FirstOrDefault() is { } first
            ? AccountNames.Of(_settings.Current.Profiles, first) : "No account added";
    internal Task RunPrimaryActionAsync() => _playOnline.RunPrimaryActionAsync();
    internal void CancelCurrent() => _playOnline.CancelCurrent();
    internal async Task CancelCurrentAndWaitAsync(TimeSpan timeout)
    {
        _playOnline.CancelCurrent();
        var started = DateTime.UtcNow;
        while ((_playOnline.IsLoggingIn || _playOnline.IsMultiRunning) && DateTime.UtcNow - started < timeout)
            await Task.Delay(100);
    }
    internal Task RunAutomaticLoginAsync() => _playOnline.LoginAsync(automatic: true);
    internal Task RunMultiAccountAsync() => _playOnline.StartAllAsync();
    internal Task LogoutAsync() => _playOnline.LogoutAsync();
    internal bool CanRepair => _playOnline.CanChangeAccounts;
    internal bool IsLoggedIn => _playOnline.IsLoggedIn;
    internal bool IdleForTrayReuse => !_playOnline.IsLoggedIn && !_playOnline.IsLoggingIn && !_playOnline.IsMultiRunning;
    internal bool PolInUse => _playOnline.PolInUse;
    internal string? LargeAddressAwareBlocked => _playOnline.LargeAddressAwareBlocked;
    internal IDisposable HoldPrestarts() => _playOnline.HoldPrestarts();
    internal int? CurrentPid => _playOnline.CurrentPid;
    internal bool IsMultiRunning => _playOnline.IsMultiRunning;
    internal bool IsLoggingIn => _playOnline.IsLoggingIn;
    internal bool GameRunning => _playOnline.GameRunning;
    internal bool SaveChatPassword(string token, string password) => _playOnline.SaveChatPassword(token, password);
    internal void DropChatPassword() => _playOnline.DropChatPassword();
    internal Task OpenHandlesAsync() => _playOnline.OpenHandlesAsync();
    internal event Action? AccountsChanged;
    internal event Action<PolFriend>? FriendActivated;
    internal event Action? ManageAccountsRequested
    {
        add => _playOnline.ManageAccountsRequested += value;
        remove => _playOnline.ManageAccountsRequested -= value;
    }
    internal event Action<string>? StatusChanged
    {
        add => _playOnline.StatusChanged += value;
        remove => _playOnline.StatusChanged -= value;
    }
    internal event Action? StateChanged
    {
        add => _playOnline.StateChanged += value;
        remove => _playOnline.StateChanged -= value;
    }
    internal event Action<int?, string?, PolSocialSnapshot?>? SocialChanged
    {
        add => _playOnline.SocialChanged += value;
        remove => _playOnline.SocialChanged -= value;
    }

    internal event Action? CloseRequested
    {
        add => _playOnline.CloseRequested += value;
        remove => _playOnline.CloseRequested -= value;
    }

    internal event Action? GameStarted
    {
        add => _playOnline.GameStarted += value;
        remove => _playOnline.GameStarted -= value;
    }

    internal event Action? GameReturned
    {
        add => _playOnline.GameReturned += value;
        remove => _playOnline.GameReturned -= value;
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
        return profiles.Select(p => new Row(p.Id, AccountNames.Of(profiles, p), p.ProfilePictureId)).ToArray();
    }

    private async Task AddAccountAsync()
    {
        await AccountEditor.ShowAsync(XamlRoot, new Account(), requireAll: true, SaveNew, adding: true,
            check: async (typed, lockoutConfirmed, otpCode, token) =>
            {
                if (_settings.Current.Profiles.Any(profile => string.Equals(_credentials.ReadPolId(profile.Id), typed.PolId,
                        StringComparison.OrdinalIgnoreCase))) return new AccountEditor.CheckOutcome(true);
                return await _playOnline.CheckNewAccountAsync(typed, lockoutConfirmed, otpCode, token);
            },
            afterSave: (typed, snapshot) =>
            {
                var created = _settings.Current.Profiles.FirstOrDefault(profile =>
                    string.Equals(_credentials.ReadPolId(profile.Id), typed.PolId, StringComparison.OrdinalIgnoreCase));
                if (created is not null) _playOnline.LearnNewIdentity(created.Id, snapshot);
            });
        Refresh();
    }

    private void Refresh()
    {
        _refreshing = true;
        var rows = Rows();
        _accounts.ItemsSource = rows;
        _accountList.Height = Math.Clamp(rows.Length * 56, 112, 360);
        _accounts.SelectedItem = rows.FirstOrDefault(row => row.Id == _settings.Current.ActiveProfileId) ?? rows.FirstOrDefault();
        _accounts.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _add.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _accountActions.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _accountCard.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _playOnline.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _emptyState.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _refreshing = false;
        _playOnline.Refresh();
        if (_settings.DetectedRegion is { } region
            && PolPaths.TryGetInstallFolder(region, GameProduct.Viewer) is { } viewer)
            _ = LoadAvatarsAsync(rows, viewer);
        AccountsChanged?.Invoke();
    }

    private async Task LoadAvatarsAsync(Row[] rows, string viewer)
    {
        var updated = await Task.WhenAll(rows.Select(async row => row with
        {
            Avatar = await ProfilePictureLoader.LoadAsync(viewer, row.PictureId),
        }));
        if (_accounts.ItemsSource is not Row[] current || !current.SequenceEqual(rows)) return;
        var selectedId = (_accounts.SelectedItem as Row)?.Id;
        _refreshing = true;
        _accounts.ItemsSource = updated;
        _accounts.SelectedItem = updated.FirstOrDefault(row => row.Id == selectedId);
        _refreshing = false;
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

    public sealed record Row(string Id, string Name, int PictureId, Microsoft.UI.Xaml.Media.ImageSource? Avatar = null);
}

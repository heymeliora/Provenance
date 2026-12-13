using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Login;
using Provenance.Common.Otp;
using Provenance.Common.Social;
using Provenance.Common.Settings;
using Serilog;

namespace Provenance.WinUI.Views.Dialogs;

internal static class AccountEditor
{
    internal sealed record CheckOutcome(bool Ready, string? Problem = null, bool ConfirmLockout = false,
        bool AddAnyway = false, bool NeedOtp = false, PolSocialSnapshot? Snapshot = null);

    internal static async Task ShowAsync(XamlRoot root, Account account, bool requireAll,
        Func<AccountDialogResult, string?> save, bool adding = false,
        Func<AccountDialogResult, bool, string?, CancellationToken, Task<CheckOutcome>>? check = null,
        Action<AccountDialogResult, PolSocialSnapshot>? afterSave = null)
    {
        string[] sources = ["", OtpSources.Bitwarden, OtpSources.OnePassword, OtpSources.KeePassXC];
        var polId = new TextBox { Header = "PlayOnline ID", MaxLength = 8, CharacterCasing = CharacterCasing.Upper };
        var polPassword = new PasswordBox { Header = "PlayOnline password", MaxLength = HookExitText.MaxPolPasswordLength };
        var seaId = new TextBox { Header = "Square Enix ID" };
        var seaPassword = new PasswordBox { Header = "Square Enix password" };
        var useOtp = new CheckBox { Content = "This account uses a one-time password", IsChecked = account.UseOtp };
        var source = new ComboBox
        {
            Header = "Get the code from",
            ItemsSource = new[] { "Type the code in", "Bitwarden", "1Password", "KeePassXC" },
            SelectedIndex = Math.Max(0, Array.IndexOf(sources, account.OtpSource)),
        };
        var item = new TextBox { Header = "Authenticator item", Text = account.OtpItem, MaxLength = 200 };
        var otpHelp = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var onePasswordAccount = new ComboBox { Header = "1Password account", DisplayMemberPath = nameof(OnePasswordAccountLabel.Label) };
        var toolStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var toolProgress = new ProgressBar { Height = 4, Visibility = Visibility.Collapsed };
        var toolAction = new Button { Visibility = Visibility.Collapsed };
        var toolPanel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        toolPanel.Children.Add(toolStatus);
        toolPanel.Children.Add(toolProgress);
        toolPanel.Children.Add(toolAction);
        var bitwardenPanel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        var bwServer = new ComboBox
        {
            Header = "Bitwarden server",
            ItemsSource = new[] { "bitwarden.com", "bitwarden.eu", "Self-hosted" },
            SelectedIndex = 0,
        };
        var bwServerUrl = new TextBox { Header = "Server address", MaxLength = 300, Visibility = Visibility.Collapsed };
        var bwLogin = new Button { Content = "Log in to Bitwarden" };
        var bwLoginText = new TextBlock { Text = Bitwarden.LoginText, TextWrapping = TextWrapping.Wrap };
        bitwardenPanel.Children.Add(bwServer);
        bitwardenPanel.Children.Add(bwServerUrl);
        bitwardenPanel.Children.Add(bwLogin);
        bitwardenPanel.Children.Add(bwLoginText);
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var checkStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var checkProgress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var confirmLockout = new Button { Content = "Continue verification", Visibility = Visibility.Collapsed };
        var addAnyway = new Button { Content = "Add account anyway", Visibility = Visibility.Collapsed };
        var verificationCode = new TextBox
        {
            Header = "One-time code for verification",
            MaxLength = 6,
            InputScope = new Microsoft.UI.Xaml.Input.InputScope
            {
                Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number) },
            },
            Visibility = Visibility.Collapsed,
        };
        var form = new StackPanel { Spacing = 8 };
        var formHost = new ContentControl { Content = form };
        if (!requireAll)
            form.Children.Add(new TextBlock { Text = "Your IDs and passwords are kept in Windows Credential Manager and are never shown again. Leave any saved login detail blank to keep it; fill in only what you want to change.", TextWrapping = TextWrapping.Wrap });
        else
            form.Children.Add(new TextBlock { Text = "Provenance needs this account's login details again.", TextWrapping = TextWrapping.Wrap });
        AutomationProperties.SetName(polId, "PlayOnline ID");
        AutomationProperties.SetName(polPassword, "PlayOnline password");
        AutomationProperties.SetName(seaId, "Square Enix ID");
        AutomationProperties.SetName(seaPassword, "Square Enix password");
        AutomationProperties.SetName(source, "Get the code from");
        AutomationProperties.SetName(verificationCode, "One-time code for verification");
        foreach (var control in new UIElement[] { polId, polPassword, seaId, seaPassword, useOtp, source, item,
                     otpHelp, onePasswordAccount, toolPanel, bitwardenPanel, error, checkStatus, checkProgress,
                     verificationCode, confirmLockout, addAnyway })
            form.Children.Add(control);

        CancellationTokenSource? toolWork = null;
        IReadOnlyList<OnePasswordAccount>? onePasswordAccounts = null;
        var savedOnePasswordAccount = account.OtpAccount;
        var toolView = ToolView.Hidden;
        string? activeTool = null;

        void SetToolView(ToolView view, string tool)
        {
            toolView = view;
            toolPanel.Visibility = view == ToolView.Hidden ? Visibility.Collapsed : Visibility.Visible;
            toolStatus.Text = ToolFix.Text(view, tool);
            toolProgress.Visibility = view == ToolView.Installing ? Visibility.Visible : Visibility.Collapsed;
            toolProgress.IsIndeterminate = view == ToolView.Installing;
            var fix = ToolFix.Button(view, tool);
            toolAction.Visibility = fix is null ? Visibility.Collapsed : Visibility.Visible;
            toolAction.Content = fix is { } action ? ToolFix.Label(action) : "";
            bitwardenPanel.Visibility = view == ToolView.Ready && tool == ToolFacts.Bitwarden
                ? Visibility.Visible : Visibility.Collapsed;
            if (bitwardenPanel.Visibility == Visibility.Visible && Bitwarden.LoginRunning is { } running)
                _ = WatchBitwardenLoginAsync(running);
        }

        async Task LookForToolAsync()
        {
            toolWork?.Cancel();
            toolWork?.Dispose();
            onePasswordAccounts = null;
            onePasswordAccount.Visibility = Visibility.Collapsed;
            activeTool = ToolFacts.ForSource(source.SelectedIndex >= 0 ? sources[source.SelectedIndex] : "");
            if (activeTool is not { } tool)
            {
                toolPanel.Visibility = bitwardenPanel.Visibility = Visibility.Collapsed;
                return;
            }
            var cts = toolWork = new CancellationTokenSource();
            toolPanel.Visibility = Visibility.Visible;
            toolStatus.Text = $"Checking the {ToolFacts.Name(tool)} command-line tool…";
            toolProgress.Visibility = Visibility.Visible;
            toolProgress.IsIndeterminate = true;
            try
            {
                var found = await Task.Run(() => ToolFinder.Find(tool), cts.Token);
                using (found)
                {
                    if (cts.IsCancellationRequested || !ReferenceEquals(toolWork, cts)) return;
                    if (found.Path is null)
                    {
                        SetToolView(ToolFix.ViewFor(found.State), tool);
                        return;
                    }
                    SetToolView(ToolView.Ready, tool);
                    if (tool == ToolFacts.OnePassword)
                    {
                        try { onePasswordAccounts = await OnePassword.AccountsAsync(found.Path, cts.Token); }
                        catch (OperationCanceledException) { return; }
                        catch (Exception ex) { Log.Warning(ex, "Couldn't list 1Password accounts"); }
                        if (cts.IsCancellationRequested || !ReferenceEquals(toolWork, cts)) return;
                        if (onePasswordAccounts is { Count: > 1 })
                        {
                            var choices = onePasswordAccounts.Select(a => new OnePasswordAccountLabel(a.Id,
                                a.Email.Length > 0 ? $"{a.Url} ({a.Email})" : a.Url)).ToArray();
                            onePasswordAccount.ItemsSource = choices;
                            onePasswordAccount.SelectedItem = choices.FirstOrDefault(c => c.Id == savedOnePasswordAccount) ?? choices[0];
                            onePasswordAccount.Visibility = Visibility.Visible;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Warning(ex, "Looking for the {Tool} command-line tool failed", tool);
                if (ReferenceEquals(toolWork, cts)) SetToolView(ToolView.CantCheck, tool);
            }
        }

        async Task InstallToolAsync()
        {
            if (activeTool is not { } tool) return;
            var cts = toolWork = new CancellationTokenSource();
            SetToolView(ToolView.Installing, tool);
            try
            {
                var result = await ToolInstaller.InstallAsync(tool, new Progress<double>(p =>
                {
                    toolProgress.IsIndeterminate = false;
                    toolProgress.Value = p * 100;
                }), cts.Token);
                if (cts.IsCancellationRequested || !ReferenceEquals(toolWork, cts)) return;
                if (result == ToolInstall.Installed) await LookForToolAsync();
                else SetToolView(ToolFix.ViewFor(result), tool);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Warning(ex, "Installing the {Tool} command-line tool failed", tool);
                if (ReferenceEquals(toolWork, cts)) SetToolView(ToolView.DownloadFailed, tool);
            }
        }

        async Task WatchBitwardenLoginAsync(Task<BitwardenLogin> login)
        {
            toolWork?.Cancel();
            toolWork?.Dispose();
            var cts = toolWork = new CancellationTokenSource();
            bwLogin.IsEnabled = false;
            bwLoginText.Text = "Waiting for Bitwarden to finish its sign-in window…";
            BitwardenLogin result;
            try { result = await login.WaitAsync(cts.Token); }
            catch (OperationCanceledException) { bwLogin.IsEnabled = true; return; }
            catch (Exception ex) { Log.Warning(ex, "Bitwarden login failed"); result = BitwardenLogin.NotLoggedIn; }
            if (cts.IsCancellationRequested || !ReferenceEquals(toolWork, cts)) return;
            bwLogin.IsEnabled = true;
            bwLoginText.Text = result switch
            {
                BitwardenLogin.LoggedIn => "Logged in to Bitwarden.",
                BitwardenLogin.AlreadyLoggedIn => "Bitwarden is already logged in.",
                BitwardenLogin.ServerRefused => "Bitwarden didn't accept that server address.",
                BitwardenLogin.NoAnswer => "Bitwarden didn't answer.",
                BitwardenLogin.NoTool => "Provenance couldn't find Bitwarden's command-line tool.",
                _ => "Bitwarden didn't log in.",
            };
            if (result == BitwardenLogin.NoTool) await LookForToolAsync();
        }

        void RefreshOtp()
        {
            source.Visibility = useOtp.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            item.Visibility = useOtp.IsChecked == true && source.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (OtpSources.Describe(source.SelectedIndex >= 0 ? sources[source.SelectedIndex] : "") is var description)
            {
                item.Header = description.Hint;
                otpHelp.Text = description.Help;
                otpHelp.Visibility = useOtp.IsChecked == true && source.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            onePasswordAccount.Visibility = useOtp.IsChecked == true && activeTool == ToolFacts.OnePassword
                && onePasswordAccounts is { Count: > 1 } ? Visibility.Visible : Visibility.Collapsed;
        }

        useOtp.Checked += (_, _) => RefreshOtp();
        useOtp.Unchecked += (_, _) => RefreshOtp();
        source.SelectionChanged += async (_, _) => { RefreshOtp(); await LookForToolAsync(); };
        RefreshOtp();
        _ = LookForToolAsync();
        toolAction.Click += async (_, _) =>
        {
            if (toolView == ToolView.Ready)
            {
                if (ToolFix.OpenSettings() is { } problem) toolStatus.Text = problem;
                return;
            }
            await InstallToolAsync();
        };
        bwServer.SelectionChanged += (_, _) => bwServerUrl.Visibility = bwServer.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        bwLogin.Click += async (_, _) =>
        {
            var server = bwServer.SelectedIndex switch
            {
                0 => "bitwarden.com",
                1 => "https://vault.bitwarden.eu",
                _ => "",
            };
            if (Bitwarden.Server(server, bwServerUrl.Text) is not { } url)
            {
                bwLoginText.Text = "Enter the server's address, starting with https://";
                return;
            }
            await WatchBitwardenLoginAsync(Bitwarden.LogInAsync(url));
        };

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = adding ? "Add account" : "Edit account",
            Content = new ScrollViewer { Content = formHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        CancellationTokenSource? activeCheck = null;
        var closeAfterCheck = false;
        var lockoutConfirmed = false;
        var needsLockoutConfirmation = false;
        PolSocialSnapshot? verifiedSnapshot = null;

        polId.TextChanged += (_, _) =>
        {
            lockoutConfirmed = false;
            needsLockoutConfirmation = false;
            confirmLockout.Visibility = Visibility.Collapsed;
            checkStatus.Visibility = Visibility.Collapsed;
            verificationCode.Text = "";
            verificationCode.Visibility = Visibility.Collapsed;
        };

        AccountDialogResult? ReadForm(out string? problem)
        {
            var id = polId.Text.Trim().ToUpperInvariant();
            var username = seaId.Text.Trim();
            var otp = useOtp.IsChecked == true;
            var otpSource = source.SelectedIndex >= 0 ? sources[source.SelectedIndex] : "";
            var otpItem = item.Text.Trim();
            var selectedOnePasswordAccount = onePasswordAccount.SelectedItem is OnePasswordAccountLabel selectedAccount
                ? selectedAccount.Id : onePasswordAccounts is null ? savedOnePasswordAccount
                : onePasswordAccounts.Count > 1 ? savedOnePasswordAccount : "";
            problem = AccountRules.CheckForm(requireAll, id, polPassword.Password, username, seaPassword.Password,
                otp, otpSource, otpItem)?.Text;
            return problem is null
                ? new AccountDialogResult(id, polPassword.Password, username, seaPassword.Password,
                    otp, otpSource, otpSource.Length > 0 ? otpItem : "",
                    otpSource == OtpSources.OnePassword ? selectedOnePasswordAccount : "")
                : null;
        }

        string? Save(AccountDialogResult typed)
        {
            var problem = save(typed);
            if (problem is null && verifiedSnapshot is { } snapshot)
            {
                try { afterSave?.Invoke(typed, snapshot); }
                catch (Exception ex) { Log.Warning(ex, "Couldn't save the identity returned while checking this account"); }
            }
            return problem;
        }

        async Task<CheckOutcome> RunCheckAsync(AccountDialogResult typed, bool lockoutConfirmed)
        {
            var cts = activeCheck = new CancellationTokenSource();
            closeAfterCheck = false;
            formHost.IsEnabled = false;
            dialog.IsPrimaryButtonEnabled = false;
            confirmLockout.Visibility = addAnyway.Visibility = Visibility.Collapsed;
            checkStatus.Text = "Checking your PlayOnline account details…";
            checkStatus.Visibility = checkProgress.Visibility = Visibility.Visible;
            try { return await check!(typed, lockoutConfirmed, verificationCode.Text, cts.Token); }
            catch (OperationCanceledException) { return new CheckOutcome(false); }
            catch (Exception ex)
            {
                Log.Error(ex, "Checking the account details failed");
                return new CheckOutcome(false, "Provenance couldn't check these details. You can try again or add the account anyway.", AddAnyway: true);
            }
            finally
            {
                if (ReferenceEquals(activeCheck, cts)) activeCheck = null;
                cts.Dispose();
                checkProgress.Visibility = Visibility.Collapsed;
                formHost.IsEnabled = true;
                dialog.IsPrimaryButtonEnabled = true;
            }
        }

        async Task<bool> CheckAndSaveAsync(AccountDialogResult typed, bool lockoutConfirmed,
            Microsoft.UI.Xaml.Controls.ContentDialogButtonClickEventArgs? primaryArgs = null)
        {
            var outcome = await RunCheckAsync(typed, lockoutConfirmed);
            if (closeAfterCheck)
            {
                dialog.Hide();
                return false;
            }
            if (outcome.ConfirmLockout)
            {
                lockoutConfirmed = false;
                needsLockoutConfirmation = true;
                verificationCode.Visibility = Visibility.Collapsed;
                confirmLockout.Content = "Continue verification";
                checkStatus.Text = outcome.Problem ?? "PlayOnline has refused this password several times.";
                confirmLockout.Visibility = Visibility.Visible;
                return false;
            }
            if (outcome.NeedOtp)
            {
                needsLockoutConfirmation = false;
                verificationCode.Visibility = Visibility.Visible;
                verificationCode.Focus(FocusState.Programmatic);
                confirmLockout.Content = "Verify account";
                checkStatus.Text = outcome.Problem ?? "Enter a one-time code to verify this account.";
                confirmLockout.Visibility = Visibility.Visible;
                return false;
            }
            if (outcome.AddAnyway)
            {
                checkStatus.Text = outcome.Problem ?? "The account couldn't be verified.";
                addAnyway.Visibility = Visibility.Visible;
                return false;
            }
            if (!outcome.Ready)
            {
                checkStatus.Text = outcome.Problem ?? "Account verification was cancelled. You can try again.";
                checkStatus.Visibility = Visibility.Visible;
                return false;
            }

            verifiedSnapshot = outcome.Snapshot;
            var problem = Save(typed);
            error.Message = problem ?? "";
            error.IsOpen = problem is not null;
            if (problem is not null) return false;
            if (primaryArgs is not null) primaryArgs.Cancel = false;
            else dialog.Hide();
            return true;
        }

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            args.Cancel = true;
            try
            {
                var typed = ReadForm(out var problem);
                if (typed is null)
                {
                    error.Message = problem ?? "Check the account details.";
                    error.IsOpen = true;
                    return;
                }
                error.IsOpen = false;
                checkStatus.Visibility = Visibility.Collapsed;
                confirmLockout.Visibility = addAnyway.Visibility = Visibility.Collapsed;
                if (check is not null)
                {
                    await CheckAndSaveAsync(typed, lockoutConfirmed, args);
                    return;
                }
                problem = Save(typed);
                error.Message = problem ?? "";
                error.IsOpen = problem is not null;
                args.Cancel = problem is not null;
            }
            finally { deferral.Complete(); }
        };

        confirmLockout.Click += async (_, _) =>
        {
            confirmLockout.Visibility = Visibility.Collapsed;
            var typed = ReadForm(out var problem);
            if (typed is null)
            {
                error.Message = problem ?? "Check the account details.";
                error.IsOpen = true;
                return;
            }
            if (needsLockoutConfirmation) lockoutConfirmed = true;
            await CheckAndSaveAsync(typed, lockoutConfirmed);
        };
        addAnyway.Click += (_, _) =>
        {
            var typed = ReadForm(out var problem);
            if (typed is null)
            {
                error.Message = problem ?? "Check the account details.";
                error.IsOpen = true;
                return;
            }
            problem = save(typed);
            error.Message = problem ?? "";
            error.IsOpen = problem is not null;
            if (problem is null) dialog.Hide();
        };
        dialog.CloseButtonClick += (_, args) =>
        {
            if (activeCheck is null) return;
            args.Cancel = true;
            closeAfterCheck = true;
            checkStatus.Text = "Cancelling account verification…";
            activeCheck.Cancel();
        };
        dialog.Closing += (_, args) =>
        {
            if (activeCheck is null) return;
            args.Cancel = true;
            closeAfterCheck = true;
            checkStatus.Text = "Cancelling account verification…";
            activeCheck.Cancel();
        };

        try { await dialog.ShowAsync(); }
        finally
        {
            toolWork?.Cancel();
            toolWork?.Dispose();
            activeCheck?.Cancel();
            polPassword.Password = "";
            seaPassword.Password = "";
        }
    }

    private sealed record OnePasswordAccountLabel(string Id, string Label);
}

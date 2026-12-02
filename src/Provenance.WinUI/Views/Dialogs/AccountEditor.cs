using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Login;
using Provenance.Common.Otp;
using Provenance.Common.Settings;

namespace Provenance.WinUI.Views.Dialogs;

internal static class AccountEditor
{
    internal static async Task ShowAsync(XamlRoot root, Account account, bool requireAll,
        Func<AccountDialogResult, string?> save, bool adding = false)
    {
        string[] sources = ["", OtpSources.Bitwarden, OtpSources.OnePassword, OtpSources.KeePassXC];
        var polId = new TextBox { Header = "PlayOnline ID", MaxLength = 8 };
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
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var form = new StackPanel { Spacing = 8 };
        if (!requireAll)
            form.Children.Add(new TextBlock { Text = "Leave any saved login detail blank to keep it.", TextWrapping = TextWrapping.Wrap });
        foreach (var control in new Control[] { polId, polPassword, seaId, seaPassword, useOtp, source, item, error })
            form.Children.Add(control);

        void RefreshOtp()
        {
            source.Visibility = useOtp.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            item.Visibility = useOtp.IsChecked == true && source.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        useOtp.Checked += (_, _) => RefreshOtp();
        useOtp.Unchecked += (_, _) => RefreshOtp();
        source.SelectionChanged += (_, _) => RefreshOtp();
        RefreshOtp();

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = adding ? "Add account" : "Edit account",
            Content = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var id = polId.Text.Trim().ToUpperInvariant();
            var username = seaId.Text.Trim();
            var otp = useOtp.IsChecked == true;
            var otpSource = source.SelectedIndex >= 0 ? sources[source.SelectedIndex] : "";
            var otpItem = item.Text.Trim();
            string? problem = AccountRules.CheckForm(requireAll, id, polPassword.Password, username, seaPassword.Password,
                otp, otpSource, otpItem)?.Text;
            if (problem is null)
            {
                var typed = new AccountDialogResult(id, polPassword.Password, username, seaPassword.Password,
                    otp, otpSource, otpItem, otpSource == account.OtpSource ? account.OtpAccount : "");
                problem = save(typed);
            }

            args.Cancel = problem is not null;
            error.Message = problem ?? "";
            error.IsOpen = args.Cancel;
        };

        try { await dialog.ShowAsync(); }
        finally
        {
            polPassword.Password = "";
            seaPassword.Password = "";
        }
    }
}

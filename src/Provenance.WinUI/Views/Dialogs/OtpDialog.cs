using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.WinUI.ViewModels.Dialogs;

namespace Provenance.WinUI.Views.Dialogs;

internal static class OtpDialog
{
    internal static async Task<string?> AskAsync(XamlRoot root, string source, string item, string account,
        string reuseKey, string squareEnixId)
    {
        var code = new TextBox
        {
            Header = "Six-digit code",
            InputScope = new Microsoft.UI.Xaml.Input.InputScope
            {
                Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number) },
            },
        };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var progress = new ProgressRing { Width = 24, Height = 24 };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var retry = new Button();
        var password = new PasswordBox { Header = "Master password" };
        var unlock = new Button { Content = "Unlock" };
        var panel = new StackPanel { Spacing = 8 };
        foreach (var element in new UIElement[] { code, progress, status, password, unlock, retry, error })
            panel.Children.Add(element);

        var dialog = new ContentDialog
        {
            Title = "One-time password",
            XamlRoot = root,
            Content = panel,
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        var showing = false;
        var submitting = false;
        var prompt = new OtpPromptViewModel(source, item, account, reuseKey, squareEnixId, () => showing);

        void Refresh()
        {
            status.Visibility = Visible(prompt.PanelVisible);
            status.Text = prompt.SourceText;
            progress.Visibility = Visible(prompt.SpinnerVisible);
            progress.IsActive = prompt.SpinnerVisible;
            error.Message = prompt.ErrorText ?? "";
            error.IsOpen = prompt.ErrorVisible;
            retry.Visibility = Visible(prompt.RetryLabel is not null);
            retry.Content = prompt.RetryLabel;
            password.Visibility = unlock.Visibility = Visible(prompt.MasterVisible);
            dialog.IsPrimaryButtonEnabled = prompt.CanSubmit;
        }

        prompt.PropertyChanged += (_, _) => Refresh();
        prompt.Fill += digits => code.Text = digits;
        prompt.ClearBoxes += () => code.Text = "";
        prompt.FocusFirstBox += () => code.Focus(FocusState.Programmatic);
        prompt.FocusEmptyBox += () => code.Focus(FocusState.Programmatic);
        prompt.FocusMaster += () => password.Focus(FocusState.Programmatic);
        prompt.Finished += _ =>
        {
            if (!submitting) dialog.Hide();
        };
        code.TextChanged += (_, _) => prompt.ClearError();
        retry.Click += (_, _) => prompt.Retry();
        unlock.Click += (_, _) =>
        {
            var typed = password.Password;
            password.Password = "";
            prompt.Unlock(typed);
        };
        dialog.Opened += (_, _) =>
        {
            showing = true;
            code.Focus(FocusState.Programmatic);
            prompt.Start();
        };
        dialog.Closing += (_, _) =>
        {
            showing = false;
            prompt.Close();
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            var deferral = args.GetDeferral();
            try
            {
                submitting = true;
                var digits = new string(code.Text.Where(char.IsAsciiDigit).ToArray());
                await prompt.SubmitAsync(digits);
                args.Cancel = prompt.Code is null;
            }
            finally
            {
                submitting = false;
                deferral.Complete();
            }
        };

        Refresh();
        try { await dialog.ShowAsync(); }
        finally
        {
            showing = false;
            prompt.Close();
            password.Password = "";
            code.Text = "";
        }
        return prompt.Code;
    }

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
}

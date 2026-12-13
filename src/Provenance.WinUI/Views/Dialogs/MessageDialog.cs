using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.WinUI.Services;

namespace Provenance.WinUI.Views.Dialogs;

internal static class MessageDialog
{
    internal static async Task ShowNoticeAsync(XamlRoot root, string title, string body, bool offerLogs = false)
    {
        var dialog = Create(root, title, Body(body));
        dialog.CloseButtonText = "OK";
        dialog.DefaultButton = ContentDialogButton.Close;

        if (offerLogs)
        {
            dialog.SecondaryButtonText = "Open logs";
            dialog.SecondaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                var dir = App.LogsFolder;
                if (Directory.Exists(dir)) Explorer.ShowFolder(dir);
            };
        }

        await dialog.ShowAsync();
    }

    internal static async Task<bool> ConfirmAsync(
        XamlRoot root, string title, string body, string ok, bool safeDefault = false, string cancel = "Cancel")
    {
        var dialog = CreateConfirmation(root, title, Body(body), ok, safeDefault, cancel);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    internal static async Task<ContentDialogResult> ConfirmAppDataRetryAsync(XamlRoot root, string body)
    {
        var dialog = CreateConfirmation(root, "Provenance can't access its app data", Body(body),
            "Try again", safeDefault: true, cancel: "Close");
        dialog.SecondaryButtonText = "Open logs";
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            var dir = App.LogsFolder;
            if (Directory.Exists(dir)) Explorer.ShowFolder(dir);
        };
        return await dialog.ShowAsync();
    }

    internal static async Task<int?> ChooseAsync(
        XamlRoot root, string title, string body, string ok, string first, string second, bool safeDefault = false)
    {
        var choices = new RadioButtons { SelectedIndex = 0 };
        choices.Items.Add(first);
        choices.Items.Add(second);
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(Body(body));
        content.Children.Add(choices);

        var dialog = CreateConfirmation(root, title, content, ok, safeDefault, "Cancel");
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? choices.SelectedIndex : null;
    }

    private static ContentDialog Create(XamlRoot root, string title, FrameworkElement content) =>
        new() { XamlRoot = root, Title = title, Content = content };

    private static ContentDialog CreateConfirmation(
        XamlRoot root, string title, FrameworkElement content, string ok, bool safeDefault, string cancel) =>
        new()
        {
            XamlRoot = root,
            Title = title,
            Content = content,
            PrimaryButtonText = ok,
            CloseButtonText = cancel,
            DefaultButton = safeDefault ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };

    private static TextBlock Body(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}

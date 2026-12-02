using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Install;
using Provenance.Common.PolFormat;

namespace Provenance.WinUI.Views.Dialogs;

internal static class AgreementDialog
{
    internal static async Task<bool> AskAsync(XamlRoot root, PolRegion region)
    {
        var strings = await Task.Run(() => PolPaths.TryGetInstallFolder(region, GameProduct.Viewer) is { } viewer
            ? PolStringTable.Load(viewer) : null);
        string Get(int id) => strings is not null && strings.TryGetValue(id, out var text) ? text : "";
        var terms = Get(PolStringTable.AgreementText);
        var article = Get(PolStringTable.AgreementArticle8);
        var notice = Get(PolStringTable.AgreementNotice);
        if (terms == "\u672a\u7ffb\u8a33") terms = article = notice = "";

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = (notice.Length > 0 ? notice + ": " : "") + "Read and accept this agreement before logging in to PlayOnline.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = terms.Length > 0 ? terms + (article.Length > 0 ? "\n\n" + article : "")
                : "Provenance couldn't find the PlayOnline Member Agreement in your PlayOnline Viewer install. If you don't accept it, Provenance won't log in.",
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "PlayOnline Member Agreement",
            Content = new ScrollViewer { Content = panel, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Accept",
            CloseButtonText = "Decline",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}

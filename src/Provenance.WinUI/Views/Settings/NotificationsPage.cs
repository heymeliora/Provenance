using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.WinUI.ViewModels.Settings;
using Provenance.WinUI.Controls;

namespace Provenance.WinUI.Views.Settings;

internal sealed class NotificationsPage : UserControl
{
    internal NotificationsPage(NotificationSettings settings)
    {
        var form = new StackPanel { Spacing = 12, Padding = new Thickness(12), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Center };
        Content = new ScrollViewer
        {
            Content = form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        form.Children.Add(FluentSurface.Card(Text(NotificationSettings.IntroText)));

        foreach (var row in settings.Rows)
        {
            var group = new StackPanel { Spacing = 4 };
            group.Children.Add(new TextBlock
            {
                Text = row.Label,
                Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            group.Children.Add(Text(row.Help));
            group.Children.Add(Check("Show a notice", row.ShowsName, row.Shows, value => row.Shows = value));
            if (row.HasFlash)
                group.Children.Add(Check("Flash the taskbar", row.FlashesName, row.Flashes, value => row.Flashes = value));
            form.Children.Add(FluentSurface.Card(group));
        }

        var inGame = new StackPanel { Spacing = 6 };
        inGame.Children.Add(new TextBlock
        {
            Text = "In the game",
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            Margin = new Thickness(0, 0, 0, 4),
        });
        inGame.Children.Add(Check("Message sound", "Message sound in the game", settings.GameSound, value => settings.GameSound = value));
        inGame.Children.Add(Check("Friends online and offline", "Friend online and offline lines in the game",
            settings.GameFriendLines, value => settings.GameFriendLines = value));
        inGame.Children.Add(Check("Friends playing FINAL FANTASY XI", "Friend playing lines in the game",
            settings.GamePlayingLines, value => settings.GamePlayingLines = value));
        form.Children.Add(FluentSurface.Card(inGame));
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static CheckBox Check(string label, string name, bool initial, Action<bool> save)
    {
        var check = new CheckBox { Content = label, IsChecked = initial };
        AutomationProperties.SetName(check, name);
        check.Checked += (_, _) => save(true);
        check.Unchecked += (_, _) => save(false);
        return check;
    }
}

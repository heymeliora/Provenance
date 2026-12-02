using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.WinUI.ViewModels.Settings;

namespace Provenance.WinUI.Views.Settings;

internal sealed class NotificationsPage : UserControl
{
    internal NotificationsPage(NotificationSettings settings)
    {
        var form = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 16, 16) };
        Content = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        form.Children.Add(Text(NotificationSettings.IntroText));

        foreach (var row in settings.Rows)
        {
            var group = new StackPanel { Spacing = 4 };
            group.Children.Add(Text(row.Label));
            group.Children.Add(Text(row.Help));
            group.Children.Add(Check("Show a notice", row.ShowsName, row.Shows, value => row.Shows = value));
            if (row.HasFlash)
                group.Children.Add(Check("Flash the taskbar", row.FlashesName, row.Flashes, value => row.Flashes = value));
            form.Children.Add(group);
        }

        form.Children.Add(Text("In the game"));
        form.Children.Add(Check("Message sound", "Message sound in the game", settings.GameSound, value => settings.GameSound = value));
        form.Children.Add(Check("Friends online and offline", "Friend online and offline lines in the game",
            settings.GameFriendLines, value => settings.GameFriendLines = value));
        form.Children.Add(Check("Friends playing FINAL FANTASY XI", "Friend playing lines in the game",
            settings.GamePlayingLines, value => settings.GamePlayingLines = value));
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

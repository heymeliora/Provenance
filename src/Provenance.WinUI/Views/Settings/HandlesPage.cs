using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.WinUI.Views.Main;
using Provenance.WinUI.Controls;

namespace Provenance.WinUI.Views.Settings;

internal sealed class HandlesPage : UserControl
{
    private readonly AccountsPage _accounts;
    private readonly InfoBar _status = new() { IsClosable = false, IsOpen = true };
    private readonly Button _open = new() { Content = "Manage PlayOnline handles", MinHeight = 44 };

    internal HandlesPage(AccountsPage accounts)
    {
        _accounts = accounts;
        FluentSurface.Accent(_open);
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(20), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = "Handles", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] });
        panel.Children.Add(new TextBlock
        {
            Text = "Choose the active PlayOnline handle, link characters and Content IDs, create or delete handles, and change character order.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(_status);
        panel.Children.Add(_open);
        var card = FluentSurface.Card(panel);
        card.MaxWidth = 1000;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        Content = card;
        _open.Click += async (_, _) => await _accounts.OpenHandlesAsync();
        _accounts.SocialChanged += (_, _, _) => Refresh();
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        if (_accounts.GameRunning)
        {
            _status.Title = "Close the game first";
            _status.Message = "Handle changes are unavailable while FINAL FANTASY XI is running.";
            _status.Severity = InfoBarSeverity.Warning;
            _open.IsEnabled = false;
        }
        else if (_accounts.CurrentPid is null)
        {
            _status.Title = "Log in to PlayOnline";
            _status.Message = "Your PlayOnline handle list is available after you log in.";
            _status.Severity = InfoBarSeverity.Informational;
            _open.IsEnabled = false;
        }
        else
        {
            _status.Title = "Manage your handles";
            _status.Message = "Choose the active handle, link characters and Content IDs, create or delete handles, and change character order.";
            _status.Severity = InfoBarSeverity.Success;
            _open.IsEnabled = true;
        }
    }

    internal void RefreshPage() => Refresh();
}

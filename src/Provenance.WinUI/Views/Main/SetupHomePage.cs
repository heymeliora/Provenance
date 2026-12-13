using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Settings;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Views.Dialogs;

namespace Provenance.WinUI.Views.Main;

internal sealed class SetupHomePage : UserControl
{
    private readonly SettingsService _settings;
    private readonly Action _changed;
    private readonly InfoBar _status = new() { IsClosable = true, IsOpen = false };

    internal SetupHomePage(SettingsService settings, Action changed)
    {
        _settings = settings;
        _changed = changed;
        var panel = new StackPanel { Spacing = 20, MaxWidth = 760 };
        var hero = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        hero.Children.Add(new SymbolIcon(Symbol.Setting) { Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Center });
        var introduction = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        introduction.Children.Add(new TextBlock { Text = "Choose your game launcher", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        introduction.Children.Add(new TextBlock { Text = "Start FINAL FANTASY XI through Windower 4, Ashita v4, or the standard PlayOnline viewer. Provenance will use your existing setup and account settings.", TextWrapping = TextWrapping.Wrap, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        hero.Children.Add(introduction);
        panel.Children.Add(hero);
        var setup = new Button { Content = "Choose Windower, Ashita, or PlayOnline", HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
        FluentSurface.Accent(setup);
        panel.Children.Add(setup);
        panel.Children.Add(_status);
        var card = FluentSurface.Card(panel, new Thickness(28));
        card.MaxWidth = 760;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        Content = card;
        setup.Click += async (_, _) =>
        {
            if (await SetupDialog.ShowAsync(XamlRoot, _settings))
            {
                _status.Title = "Setup complete";
                _status.Message = "Your game launcher choice has been saved.";
                _status.Severity = InfoBarSeverity.Success;
                _status.IsOpen = true;
                _changed();
            }
        };
    }
}

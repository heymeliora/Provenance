using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Game;
using Provenance.Common.Install;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Views.Dialogs;
using Windows.Storage.Pickers;

namespace Provenance.WinUI.Views.Main;

internal sealed class InstallHomePage : UserControl
{
    private readonly SettingsService _settings;
    private readonly CancellationToken _closing;
    private readonly Func<bool> _canChange;
    private readonly Action _changed;
    private readonly InfoBar _status = new() { IsClosable = true, IsOpen = false };

    internal InstallHomePage(SettingsService settings, CancellationToken closing, Func<bool> canChange, Action changed)
    {
        _settings = settings;
        _closing = closing;
        _canChange = canChange;
        _changed = changed;
        var panel = new StackPanel { Spacing = 20, MaxWidth = 760 };
        var hero = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        hero.Children.Add(new SymbolIcon(Symbol.Download) { Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Center });
        var introduction = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        introduction.Children.Add(new TextBlock { Text = "FINAL FANTASY XI isn't installed", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        introduction.Children.Add(new TextBlock { Text = "Set up a new installation or connect Provenance to the PlayOnline folders already on this PC.", TextWrapping = TextWrapping.Wrap, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        hero.Children.Add(introduction);
        panel.Children.Add(hero);
        var install = new Button { Content = "Download and install", HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
        FluentSurface.Accent(install);
        var locate = new Button { Content = "Locate existing installation", HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
        var actions = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        actions.Children.Add(install);
        Grid.SetColumn(locate, 1);
        actions.Children.Add(locate);
        void SetActionLayout(double width)
        {
            actions.ColumnDefinitions.Clear();
            actions.RowDefinitions.Clear();
            if (width >= 520)
            {
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(install, 0);
                Grid.SetRow(install, 0);
                Grid.SetColumn(locate, 1);
                Grid.SetRow(locate, 0);
            }
            else
            {
                actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(install, 0);
                Grid.SetRow(install, 0);
                Grid.SetColumn(locate, 0);
                Grid.SetRow(locate, 1);
            }
        }
        actions.SizeChanged += (_, args) => SetActionLayout(args.NewSize.Width);
        SetActionLayout(ActualWidth);
        panel.Children.Add(actions);
        panel.Children.Add(_status);
        var card = FluentSurface.Card(panel, new Thickness(28));
        card.MaxWidth = 760;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        Content = card;
        install.Click += async (_, _) =>
        {
            if (!_canChange()) { ShowStatus("Log out of PlayOnline before installing.", InfoBarSeverity.Warning); return; }
            await InstallDialog.ShowAsync(XamlRoot, _settings, _closing);
            _settings.RedetectRegion();
            _changed();
        };
        locate.Click += async (_, _) => await LocateAsync();
    }

    private async Task LocateAsync()
    {
        if (!_canChange()) { ShowStatus("Log out of PlayOnline before locating an installation.", InfoBarSeverity.Warning); return; }
        if (App.ActiveWindow is not { } window) return;
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder, CommitButtonText = "Choose folder" };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        if (await picker.PickSingleFolderAsync() is not { } folder) return;
        var region = _settings.DetectedRegion ?? PolRegion.UnitedStates;
        var problem = GameInstaller.LocateExisting(folder.Path, region);
        if (problem is not null) { ShowStatus(problem, InfoBarSeverity.Error); return; }
        _settings.RedetectRegion();
        _changed();
        ShowStatus("Installation found.", InfoBarSeverity.Success);
    }

    private void ShowStatus(string message, InfoBarSeverity severity)
    {
        _status.Message = message;
        _status.Severity = severity;
        _status.IsOpen = true;
    }
}

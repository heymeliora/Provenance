using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Settings;
using Provenance.WinUI.ViewModels.Settings;
using Provenance.WinUI.Controls;

namespace Provenance.WinUI.Views.Settings;

internal sealed class AutoLoginPage : UserControl
{
    private readonly SettingsService _settings;
    private readonly StackPanel _form = new() { Spacing = 12, Padding = new Thickness(12), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Center };
    private AutoLoginSettings? _model;

    internal AutoLoginPage(SettingsService settings)
    {
        _settings = settings;
        Content = new ScrollViewer
        {
            Content = _form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Loaded += (_, _) => Refresh();
    }

    internal void Refresh()
    {
        if (!IsLoaded) return;
        _model ??= new AutoLoginSettings(_settings);
        _model.Load();
        _form.Children.Clear();
        _form.Children.Add(FluentSurface.Card(Text(AutoLoginSettings.IntroText)));

        var licenceGroup = new StackPanel { Spacing = 6 };
        var licence = new ToggleSwitch { Header = "Accept the licence agreement" };
        var licenceHelp = Text("");
        licenceGroup.Children.Add(licence);
        licenceGroup.Children.Add(licenceHelp);
        var updating = false;

        void UpdateLicence()
        {
            updating = true;
            licence.IsOn = _model.AcceptLicence;
            licence.IsEnabled = !_model.LicenceForced;
            licenceHelp.Text = _model.LicenceHelp;
            updating = false;
        }

        UpdateLicence();
        licence.Toggled += (_, _) =>
        {
            if (!updating) _model.AcceptLicence = licence.IsOn;
        };
        _form.Children.Add(FluentSurface.Card(licenceGroup));

        if (_model.Rows.Count == 0) _form.Children.Add(FluentSurface.Card(new InfoBar
        {
            Title = "No accounts available",
            Message = "Add an account and log in once to choose its character for automatic login.",
            Severity = InfoBarSeverity.Informational,
            IsOpen = true,
            IsClosable = false,
        }));
        foreach (var row in _model.Rows)
        {
            var group = new StackPanel { Spacing = 4 };
            group.Children.Add(Text(row.Name));
            var character = new ComboBox { Header = "Character", ItemsSource = row.Choices, SelectedIndex = row.Index };
            AutomationProperties.SetName(character, row.DropdownName);
            character.SelectionChanged += (_, _) =>
            {
                if (character.SelectedIndex < 0) return;
                row.Index = character.SelectedIndex;
                UpdateLicence();
            };
            group.Children.Add(character);
            if (!row.HasCharacters) group.Children.Add(Text(AutoLoginSettings.NoCharactersText));

            var restart = new ToggleSwitch { Header = AutoLoginSettings.RestartText, IsOn = row.Restart };
            AutomationProperties.SetName(restart, row.RestartName);
            restart.Toggled += (_, _) =>
            {
                row.Restart = restart.IsOn;
                UpdateLicence();
            };
            group.Children.Add(restart);
            group.Children.Add(Text($"{AutoLoginSettings.RestartHelpText} {AutoLoginSettings.RestartNeedsText}"));
            if (row.UsesOtp) group.Children.Add(Text(AutoLoginSettings.RestartOtpText));
            _form.Children.Add(FluentSurface.Card(group));
        }
        _form.Children.Add(FluentSurface.Card(Text(AutoLoginSettings.OthersText)));
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}

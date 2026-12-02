using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Provenance.Common.Game;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.WinUI.Services;
using Provenance.WinUI.ViewModels.Settings;
using Windows.Storage.Pickers;

namespace Provenance.WinUI.Views.Settings;

internal sealed class GameSettingsPage : UserControl
{
    private readonly GameSettingsViewModel _model;
    private readonly StackPanel _form = new() { Spacing = 12, Padding = new Thickness(20) };
    private readonly ScrollViewer _scroll;
    private readonly List<Action> _refreshers = [];
    private bool _refreshing;

    internal GameSettingsPage(SettingsService settings)
    {
        _model = new GameSettingsViewModel(settings.DetectedRegion);
        _scroll = new ScrollViewer { Content = _form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = _scroll;

        if (_model.HasProfile) AddText(_model.ProfileHeading + ": " + _model.ProfileShown);
        if (!string.IsNullOrWhiteSpace(_model.ReadOnlyNote)) AddText(_model.ReadOnlyNote);
        AddText(_model.IntroText);

        AddSection("Display");
        AddCombo("Resolution", _model.Resolutions, _model.Resolution, value => _model.Resolution = value, () => _model.Resolution);
        AddCombo("Window mode", _model.WindowModes, _model.WindowModeIndex, value => _model.WindowModeIndex = value, () => _model.WindowModeIndex);
        AddSlider("UI size", 1, () => _model.UiScaleMax, 0.05, () => _model.UiScale, value => _model.UiScale = value, () => _model.UiScaleText);
        AddText("Higher values make the menus bigger.");
        var uiSize = AddText(_model.UiSizeText);
        _refreshers.Add(() => uiSize.Text = _model.UiSizeText);
        AddSlider("Brightness", -1, () => 1, 0.1, () => _model.Brightness, value => _model.Brightness = value, () => _model.BrightnessText);

        AddSection("Graphics");
        AddCombo("3D resolution", _model.RenderSizes, _model.RenderSize, value => _model.RenderSize = value, () => _model.RenderSize);
        AddCombo("Textures", _model.Quality3, _model.Textures, value => _model.Textures = value, () => _model.Textures);
        AddCombo("Fonts", _model.Quality3, _model.Fonts, value => _model.Fonts = value, () => _model.Fonts);
        AddCombo("Map quality", _model.Quality2, _model.Maps2D, value => _model.Maps2D = value, () => _model.Maps2D);
        AddCombo("Vegetation movement", _model.VegetationLevels, _model.Vegetation, value => _model.Vegetation = value, () => _model.Vegetation);
        AddToggle("Distant textures", _model.DrawDistance, value => _model.DrawDistance = value, () => _model.DrawDistance);
        AddToggle("Enhanced shading", _model.EnhancedShading, value => _model.EnhancedShading = value, () => _model.EnhancedShading);

        AddSection("Sound");
        AddToggle("Sound", _model.Sound, value => _model.Sound = value, () => _model.Sound);
        AddSlider("Simultaneous sound effects", 12, () => 20, 1, () => _model.SoundEffects, value => _model.SoundEffects = value, () => _model.SoundEffects.ToString("0"));
        AddToggle("Sound in the background", _model.BackgroundSound, value => _model.BackgroundSound = value, () => _model.BackgroundSound);

        AddSection("Gamepad");
        AddToggle("Gamepad", _model.PadEnabled, value => _model.PadEnabled = value, () => _model.PadEnabled);
        AddToggle("Force feedback", _model.PadForceFeedback, value => _model.PadForceFeedback = value, () => _model.PadForceFeedback);
        AddToggle("Analogue sliders", _model.PadSlider, value => _model.PadSlider = value, () => _model.PadSlider);
        AddToggle("Hat switches", _model.PadHat, value => _model.PadHat = value, () => _model.PadHat);
        AddToggle("Gamepad in the background", _model.PadBackground, value => _model.PadBackground = value, () => _model.PadBackground);
        AddToggle("XInput controller", _model.PadXInput, value => _model.PadXInput = value, () => _model.PadXInput);
        var padTool = new Button { Content = "Set up gamepad buttons", Command = _model.OpenPadConfigCommand };
        _form.Children.Add(padTool);

        AddSection("Screenshots");
        AddToggle("Full-size screenshots", _model.FullResScreenshots, value => _model.FullResScreenshots = value, () => _model.FullResScreenshots);
        AddText("The game saves screenshots and some settings in this folder.");
        var path = new TextBox { Header = "Screenshots and settings folder", Text = _model.ScreenshotFolder };
        path.LostFocus += (_, _) => _model.ScreenshotFolder = path.Text;
        _refreshers.Add(() => path.Text = _model.ScreenshotFolder);
        _form.Children.Add(path);
        var browse = new Button { Content = "Choose folder" };
        browse.Click += async (_, _) => await PickScreenshotFolderAsync();
        _form.Children.Add(browse);
        var openFolder = new Button { Content = "Open screenshot folder" };
        openFolder.Click += (_, _) =>
        {
            var folder = path.Text.Trim();
            if (Directory.Exists(folder)) Explorer.ShowFolder(folder);
        };
        _form.Children.Add(openFolder);

        AddSection("Other");
        AddToggle("Opening movie", _model.OpeningMovie, value => _model.OpeningMovie = value, () => _model.OpeningMovie);
        AddToggle("Hardware mouse cursor", _model.HardwareMouse, value => _model.HardwareMouse = value, () => _model.HardwareMouse);
        AddToggle("Legacy settings", _model.LegacySettings, value => _model.LegacySettings = value, () => _model.LegacySettings);
        AddToggle("Simple character creation", _model.SimpleCharSelect, value => _model.SimpleCharSelect = value, () => _model.SimpleCharSelect);
        AddToggle("Graphics card fix", _model.GraphicsFix, value => _model.GraphicsFix = value, () => _model.GraphicsFix);

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        void UpdateStatus() => status.Text = _model.Status.Text;
        _model.Status.PropertyChanged += (_, _) => UpdateStatus();
        _model.PropertyChanged += (_, _) =>
        {
            _refreshing = true;
            try { foreach (var refresh in _refreshers) refresh(); }
            finally { _refreshing = false; }
        };
        UpdateStatus();
        _form.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(new Button { Content = "Revert", Command = _model.RevertCommand });
        buttons.Children.Add(new Button { Content = "Save", Command = _model.SaveCommand });
        _form.Children.Add(buttons);
        _scroll.IsEnabled = _model.Editable;
    }

    private async Task PickScreenshotFolderAsync()
    {
        if (App.ActiveWindow is not { } window) return;
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        if (await picker.PickSingleFolderAsync() is { } folder)
        {
            _model.ScreenshotFolder = folder.Path;
            var box = _form.Children.OfType<TextBox>().FirstOrDefault();
            if (box is not null) box.Text = folder.Path;
        }
    }

    private void AddSection(string label) => _form.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });

    private TextBlock AddText(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        _form.Children.Add(block);
        return block;
    }

    private void AddCombo(string header, IEnumerable<string> values, string selected, Action<string> change, Func<string> current)
    {
        var combo = new ComboBox { Header = header, ItemsSource = values, SelectedItem = selected };
        combo.SelectionChanged += (_, _) => { if (!_refreshing && combo.SelectedItem is string value) change(value); };
        _refreshers.Add(() => combo.SelectedItem = current());
        _form.Children.Add(combo);
    }

    private void AddCombo(string header, IEnumerable<string> values, int selected, Action<int> change, Func<int> current)
    {
        var combo = new ComboBox { Header = header, ItemsSource = values, SelectedIndex = selected };
        combo.SelectionChanged += (_, _) => { if (!_refreshing && combo.SelectedIndex >= 0) change(combo.SelectedIndex); };
        _refreshers.Add(() => combo.SelectedIndex = current());
        _form.Children.Add(combo);
    }

    private void AddToggle(string label, bool initial, Action<bool> change, Func<bool> current)
    {
        var toggle = new ToggleSwitch { Header = label, IsOn = initial };
        AutomationProperties.SetName(toggle, label);
        toggle.Toggled += (_, _) => { if (!_refreshing) change(toggle.IsOn); };
        _refreshers.Add(() => toggle.IsOn = current());
        _form.Children.Add(toggle);
    }

    private void AddSlider(string label, double min, Func<double> max, double step, Func<double> get, Action<double> change, Func<string> shown)
    {
        var group = new StackPanel { Spacing = 4 };
        group.Children.Add(new TextBlock { Text = label });
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var slider = new Slider { Minimum = min, Maximum = max(), StepFrequency = step, Value = get() };
        AutomationProperties.SetName(slider, label);
        var value = new TextBlock { Text = shown(), VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => { if (!_refreshing) change(e.NewValue); value.Text = shown(); };
        _refreshers.Add(() => { slider.Maximum = max(); slider.Value = get(); value.Text = shown(); });
        row.Children.Add(slider);
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        group.Children.Add(row);
        _form.Children.Add(group);
    }
}

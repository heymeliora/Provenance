using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Provenance.Common.Game;
using Provenance.Common.PolFormat;
using Provenance.Common.Settings;
using Provenance.WinUI.Services;
using Provenance.WinUI.ViewModels.Settings;
using Provenance.WinUI.Views.Main;
using Provenance.WinUI.Controls;
using Windows.Storage.Pickers;

namespace Provenance.WinUI.Views.Settings;

internal sealed class GameSettingsPage : UserControl
{
    private readonly GameSettingsViewModel _model;
    private readonly StackPanel _form = new() { Spacing = 12, Padding = new Thickness(12), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Center };
    private StackPanel? _section;
    private readonly ScrollViewer _scroll;
    private readonly List<Action> _refreshers = [];
    private bool _refreshing;
    private readonly SettingsService _settings;
    private readonly AccountsPage _accounts;
    private ToggleSwitch? _largeAddressAwareToggle;
    private TextBlock? _largeAddressAwareStatus;
    private bool _largeAddressAwareBusy;
    private string? _lastLargeAddressAwareBlock;
    private int _largeAddressAwareReads;

    internal GameSettingsPage(SettingsService settings, AccountsPage accounts)
    {
        _settings = settings;
        _accounts = accounts;
        _model = new GameSettingsViewModel(settings.DetectedRegion);
        _scroll = new ScrollViewer
        {
            Content = _form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Content = _scroll;

        AddSection("Current profile");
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
        AddSlider("Simultaneous sound effects", 12, () => 20, 1, () => _model.SoundEffects, value => _model.SoundEffects = value, () => _model.SoundEffects.ToString("0"), () => _model.Sound);
        AddToggle("Sound in the background", _model.BackgroundSound, value => _model.BackgroundSound = value, () => _model.BackgroundSound, () => _model.Sound);

        AddSection("Gamepad");
        AddToggle("Gamepad", _model.PadEnabled, value => _model.PadEnabled = value, () => _model.PadEnabled);
        AddToggle("Force feedback", _model.PadForceFeedback, value => _model.PadForceFeedback = value, () => _model.PadForceFeedback, () => _model.PadEnabled);
        AddToggle("Analogue sliders", _model.PadSlider, value => _model.PadSlider = value, () => _model.PadSlider, () => _model.PadEnabled);
        AddToggle("Hat switches", _model.PadHat, value => _model.PadHat = value, () => _model.PadHat, () => _model.PadEnabled);
        AddToggle("Gamepad in the background", _model.PadBackground, value => _model.PadBackground = value, () => _model.PadBackground, () => _model.PadEnabled);
        AddToggle("XInput controller", _model.PadXInput, value => _model.PadXInput = value, () => _model.PadXInput, () => _model.PadEnabled);
        var padTool = new Button { Content = "Set up gamepad buttons", Command = _model.OpenPadConfigCommand, IsEnabled = _model.Editable };
        Add(padTool);
        _refreshers.Add(() => padTool.IsEnabled = _model.Editable);

        AddSection("Screenshots");
        AddToggle("Full-size screenshots", _model.FullResScreenshots, value => _model.FullResScreenshots = value, () => _model.FullResScreenshots);
        AddText("The game saves screenshots and some settings in this folder.");
        var path = new TextBox { Header = "Screenshots and settings folder", Text = _model.ScreenshotFolder, IsEnabled = _model.Editable };
        path.LostFocus += (_, _) => _model.ScreenshotFolder = path.Text;
        _refreshers.Add(() => path.Text = _model.ScreenshotFolder);
        Add(path);
        var browse = new Button { Content = "Choose folder", IsEnabled = _model.Editable };
        browse.Click += async (_, _) => await PickScreenshotFolderAsync();
        Add(browse);
        var openFolder = new Button { Content = "Open screenshot folder", IsEnabled = _model.Editable };
        openFolder.Click += (_, _) =>
        {
            var folder = path.Text.Trim();
            if (Directory.Exists(folder)) Explorer.ShowFolder(folder);
        };
        Add(openFolder);

        AddSection("Other");
        AddToggle("Opening movie", _model.OpeningMovie, value => _model.OpeningMovie = value, () => _model.OpeningMovie);
        AddToggle("Hardware mouse cursor", _model.HardwareMouse, value => _model.HardwareMouse = value, () => _model.HardwareMouse);
        AddToggle("Legacy settings", _model.LegacySettings, value => _model.LegacySettings = value, () => _model.LegacySettings);
        AddToggle("Simple character creation", _model.SimpleCharSelect, value => _model.SimpleCharSelect = value, () => _model.SimpleCharSelect, () => _model.LegacySettings);
        AddToggle("Graphics card fix", _model.GraphicsFix, value => _model.GraphicsFix = value, () => _model.GraphicsFix, () => _model.LegacySettings);

        AddSection("Memory");
        AddText("This applies straight away, to every profile.");
        _largeAddressAwareToggle = new ToggleSwitch { Header = "Large Address Aware", IsOn = settings.Current.LargeAddressAware };
        AutomationProperties.SetName(_largeAddressAwareToggle, "Large Address Aware");
        _largeAddressAwareToggle.Toggled += async (_, _) =>
        {
            if (!_refreshing && !_largeAddressAwareBusy) await ChangeLargeAddressAwareAsync(_largeAddressAwareToggle.IsOn);
        };
        Add(_largeAddressAwareToggle);
        _largeAddressAwareStatus = AddText("");
        _ = ReadLargeAddressAwareAsync();

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        void UpdateStatus() => status.Text = _model.Status.Text;
        _model.Status.PropertyChanged += (_, _) => UpdateStatus();
        _model.PropertyChanged += (_, _) =>
        {
            _refreshing = true;
            try { foreach (var refresh in _refreshers) refresh(); }
            finally { _refreshing = false; }
        };
        AddSection("Apply game settings");
        UpdateStatus();
        Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(new Button { Content = "Revert", Command = _model.RevertCommand, IsEnabled = _model.Editable });
        buttons.Children.Add(new Button { Content = "Save", Command = _model.SaveCommand, IsEnabled = _model.Editable });
        Add(buttons);
    }

    internal void RefreshLargeAddressAwareAvailability()
    {
        var blocked = _accounts.LargeAddressAwareBlocked;
        if (blocked == _lastLargeAddressAwareBlock) return;
        _lastLargeAddressAwareBlock = blocked;
        _ = ReadLargeAddressAwareAsync();
    }

    private LargeAddressAwareSwitch.Target LargeAddressAwareTarget() =>
        LargeAddressAwareSwitch.For(_settings.DetectedRegion, () => _accounts.LargeAddressAwareBlocked);

    private async Task<LargeAddressAwareSwitch.Reading> ReadLargeAddressAware()
    {
        try
        {
            var on = _settings.Current.LargeAddressAware;
            var clear = _settings.Current.LargeAddressAwareClearAtStart;
            return await Task.Run(() => LargeAddressAwareSwitch.Read(LargeAddressAwareTarget(), on, clear));
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Could not read Large Address Aware");
            return new(true, null);
        }
    }

    private async Task ReadLargeAddressAwareAsync()
    {
        var mine = ++_largeAddressAwareReads;
        var reading = await ReadLargeAddressAware();
        if (mine != _largeAddressAwareReads || _largeAddressAwareBusy) return;
        if (_largeAddressAwareToggle is not null) _largeAddressAwareToggle.IsEnabled = reading.Available;
        if (_largeAddressAwareStatus is not null) _largeAddressAwareStatus.Text = reading.Note ?? "";
    }

    private async Task ChangeLargeAddressAwareAsync(bool on)
    {
        _largeAddressAwareBusy = true;
        ++_largeAddressAwareReads;
        if (_largeAddressAwareToggle is not null) _largeAddressAwareToggle.IsEnabled = false;
        if (_largeAddressAwareStatus is not null) _largeAddressAwareStatus.Text = LargeAddressAwareSwitch.WaitText;
        _settings.SaveChange(s =>
        {
            s.LargeAddressAware = on;
            s.LargeAddressAwareClearAtStart = false;
        });
        LargeAddressAwareSwitch.Outcome outcome;
        try
        {
            outcome = await Task.Run(() => LargeAddressAwareSwitch.Change(LargeAddressAwareTarget(), on, _accounts.HoldPrestarts));
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Large Address Aware change failed");
            outcome = LargeAddressAwareSwitch.Outcome.NextStart;
        }
        if (outcome != LargeAddressAwareSwitch.Outcome.Done && !on)
            _settings.SaveChange(s => s.LargeAddressAwareClearAtStart = true);
        var reading = await ReadLargeAddressAware();
        _largeAddressAwareBusy = false;
        if (_largeAddressAwareToggle is not null) _largeAddressAwareToggle.IsEnabled = reading.Available;
        if (_largeAddressAwareStatus is not null)
            _largeAddressAwareStatus.Text = reading.Available && outcome == LargeAddressAwareSwitch.Outcome.Denied
                ? LargeAddressAwareSwitch.DeniedText : reading.Note ?? "";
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

    private void AddSection(string label)
    {
        var section = new StackPanel { Spacing = 10 };
        section.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
        });
        _form.Children.Add(FluentSurface.Card(section));
        _section = section;
    }

    private void Add(UIElement element) => (_section ?? _form).Children.Add(element);

    private TextBlock AddText(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        Add(block);
        return block;
    }

    private void AddCombo(string header, IEnumerable<string> values, string selected, Action<string> change, Func<string> current)
    {
        var combo = new ComboBox { Header = header, ItemsSource = values, SelectedItem = selected, IsEnabled = _model.Editable };
        combo.SelectionChanged += (_, _) => { if (!_refreshing && combo.SelectedItem is string value) change(value); };
        _refreshers.Add(() => combo.SelectedItem = current());
        Add(combo);
    }

    private void AddCombo(string header, IEnumerable<string> values, int selected, Action<int> change, Func<int> current)
    {
        var combo = new ComboBox { Header = header, ItemsSource = values, SelectedIndex = selected, IsEnabled = _model.Editable };
        combo.SelectionChanged += (_, _) => { if (!_refreshing && combo.SelectedIndex >= 0) change(combo.SelectedIndex); };
        _refreshers.Add(() => combo.SelectedIndex = current());
        Add(combo);
    }

    private void AddToggle(string label, bool initial, Action<bool> change, Func<bool> current, Func<bool>? enabled = null)
    {
        var toggle = new ToggleSwitch { Header = label, IsOn = initial, IsEnabled = _model.Editable && (enabled?.Invoke() ?? true) };
        AutomationProperties.SetName(toggle, label);
        toggle.Toggled += (_, _) => { if (!_refreshing) change(toggle.IsOn); };
        _refreshers.Add(() =>
        {
            toggle.IsOn = current();
            toggle.IsEnabled = _model.Editable && (enabled?.Invoke() ?? true);
        });
        Add(toggle);
    }

    private void AddSlider(string label, double min, Func<double> max, double step, Func<double> get, Action<double> change, Func<string> shown, Func<bool>? enabled = null)
    {
        var group = new StackPanel { Spacing = 4 };
        group.Children.Add(new TextBlock { Text = label });
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var slider = new Slider { Minimum = min, Maximum = max(), StepFrequency = step, Value = get(), IsEnabled = _model.Editable && (enabled?.Invoke() ?? true) };
        AutomationProperties.SetName(slider, label);
        var value = new TextBlock { Text = shown(), VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => { if (!_refreshing) change(e.NewValue); value.Text = shown(); };
        _refreshers.Add(() => { slider.Maximum = max(); slider.Value = get(); slider.IsEnabled = _model.Editable && (enabled?.Invoke() ?? true); value.Text = shown(); });
        row.Children.Add(slider);
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        group.Children.Add(row);
        Add(group);
    }
}

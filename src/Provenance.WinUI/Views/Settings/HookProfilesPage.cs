using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Game.Ashita;
using Provenance.Common.Game.ThirdParty;
using Provenance.Common.Game.Windower;
using Provenance.Common.PolFormat;
using Provenance.Common.Security;
using Provenance.Common.Settings;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Controls;
using Serilog;

namespace Provenance.WinUI.Views.Settings;

internal sealed class HookProfilesPage : UserControl
{
    private readonly SettingsService _settings;
    private readonly StackPanel _form = new() { Spacing = 12, Padding = new Thickness(12), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Center };
    private StackPanel? _section;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    internal HookProfilesPage(SettingsService settings)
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
        _form.Children.Clear();
        _section = null;
        var current = _settings.Current;
        var platform = current.ThirdPartyHookPlatform;
        _form.Children.Add(FluentSurface.Card(new TextBlock
        {
            Text = "Choose the Windower profile or Ashita boot configuration used for a normal account launch. Multi-account launches can use a different choice for each account.",
            TextWrapping = TextWrapping.Wrap,
        }));
        if (platform is not (ThirdPartyHook.Windower or ThirdPartyHook.Ashita))
        {
            _form.Children.Add(FluentSurface.Card(new InfoBar
            {
                Title = "Choose a game hook first",
                Message = "Choose Windower or Ashita in General Settings first.",
                Severity = InfoBarSeverity.Informational,
                IsOpen = true,
                IsClosable = false,
            }));
            return;
        }

        BeginSection(platform == ThirdPartyHook.Ashita ? "Ashita configuration" : "Windower profile");

        var target = PlayTarget.For(current, null, platform);
        string? directory = target.Dir;
        if (directory is null)
        {
            Add(new InfoBar
            {
                Title = "Installation folder not found",
                Message = "The configured folder could not be found. Update it in General Settings.",
                Severity = InfoBarSeverity.Warning,
                IsOpen = true,
                IsClosable = false,
            });
            return;
        }

        ILaunchProfiles manager = platform == ThirdPartyHook.Ashita
            ? new AshitaProfiles(_settings, directory, _settings.DetectedRegion switch { PolRegion.Japan => 1, PolRegion.Europe => 3, _ => 2 })
            : new WindowerProfiles(_settings, directory);
        (string Name, string Display)[] choices;
        try
        {
            var names = manager.List();
            choices = names.Select(n => (n, platform == ThirdPartyHook.Ashita
                ? AshitaBootFiles.ShownName(directory, n)
                : WindowerInstall.DisplayName(n, names))).ToArray();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't load {Platform} profiles from {Folder}", platform, directory);
            choices = [];
        }

        var label = platform == ThirdPartyHook.Ashita ? "Ashita boot configuration" : "Windower profile";
        var picker = new ComboBox
        {
            Header = label,
            ItemsSource = choices.Select(c => c.Display).ToArray(),
            SelectedIndex = Array.FindIndex(choices, c => string.Equals(c.Name, target.Profile, StringComparison.OrdinalIgnoreCase)),
            MinWidth = 280,
        };
        AutomationProperties.SetName(picker, label);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex < 0 || picker.SelectedIndex >= choices.Length) return;
            var name = choices[picker.SelectedIndex].Name;
            _settings.SaveChange(s =>
            {
                if (platform == ThirdPartyHook.Ashita) s.AshitaBootConfig = name;
                else s.WindowerProfile = name;
            });
        };
        Add(picker);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        AddAction(actions, "New", async () =>
        {
            var name = await AskNameAsync($"Add {label}", $"What should the new {label.ToLowerInvariant()} be called?", manager.NewName(), n => manager.NameProblem(n));
            if (name is not null) Change(() => manager.Add(name));
        });
        var selected = picker.SelectedIndex >= 0 && picker.SelectedIndex < choices.Length ? choices[picker.SelectedIndex] : default;
        if (selected.Name is not null)
        {
            AddAction(actions, "Duplicate", async () =>
            {
                var name = await AskNameAsync($"Duplicate {label}", $"What should the copy of {selected.Display} be called?",
                    manager.CopyName(selected.Name, selected.Display), n => manager.NameProblem(n));
                if (name is not null) Change(() => manager.Duplicate(selected.Name, name));
            });
            AddAction(actions, "Rename", async () =>
            {
                var name = await AskNameAsync($"Rename {label}", $"What should {selected.Display} be called?", selected.Name,
                    n => manager.NameProblem(n, selected.Name));
                if (name is not null && manager.Canonical(name) != selected.Name) Change(() => manager.Rename(selected.Name, name));
            });
            AddAction(actions, "Delete", async () =>
            {
                var confirm = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = $"Delete {label}",
                    Content = platform == ThirdPartyHook.Ashita
                        ? $"Delete {selected.Display} and remove its file from Ashita's config\\boot folder? This can't be undone."
                        : $"Delete {selected.Display} and remove its settings from Windower? This can't be undone.",
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                };
                if (await confirm.ShowAsync() == ContentDialogResult.Primary) Change(() => { manager.Delete(selected.Name); return null; });
            });
        }
        Add(actions);
        if (selected.Name is not null && platform == ThirdPartyHook.Windower)
            AddWindowerProfile(directory, selected.Name);
        else if (selected.Name is not null && platform == ThirdPartyHook.Ashita)
            AddAshitaProfile(directory, selected.Name);

        if (platform == ThirdPartyHook.Windower) AddWindowerUpdates(directory);
        Add(_status);
        if (choices.Length == 0)
            Add(new InfoBar
            {
                Title = "No profiles found",
                Message = "Create a profile or check the configured Windower or Ashita folder.",
                Severity = InfoBarSeverity.Informational,
                IsOpen = true,
                IsClosable = false,
            });
    }

    private void AddWindowerProfile(string directory, string name)
    {
        WindowerSettingsFile file;
        try { file = WindowerSettingsFile.Load(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Add(new InfoBar { Title = "Windower settings unavailable", Message = "Couldn't read Windower's settings.xml.", Severity = InfoBarSeverity.Warning, IsOpen = true, IsClosable = false });
            Log.Warning(ex, "Couldn't load Windower profile settings");
            return;
        }
        if (file.LoadError is { } why)
        {
            var linked = FolderPins.Linked(directory);
            Add(new TextBlock
            {
                Text = file.Unreadable(linked
                    ? "fix the file before changing profile settings."
                    : "choose Start a new settings file to preserve the old file and create a fresh Default profile."),
                TextWrapping = TextWrapping.Wrap,
            });
            Log.Warning("Windower settings file is invalid: {Reason}", why);
            if (!linked)
            {
                var startFresh = new Button { Content = "Start a new settings file" };
                startFresh.Click += async (_, _) =>
                {
                    if (!await MessageDialog.ConfirmAsync(XamlRoot, "Start a new settings file",
                            "Windower's settings.xml can't be read. Provenance will keep it next to the new one, which starts with just the Default profile.",
                            "Start a new one", safeDefault: true)) return;
                    try
                    {
                        var moved = await Task.Run(() =>
                        {
                            var fresh = WindowerSettingsFile.Load(directory);
                            var previous = fresh.MoveBadFileAside(directory);
                            fresh.Save(directory);
                            return previous;
                        });
                        _settings.Save(_settings.Current);
                        _status.Text = moved is null ? "A new Windower settings file was created." :
                            $"Windower's old settings.xml is kept as {Path.GetFileName(moved)}.";
                        Refresh();
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Could not set Windower's settings.xml aside");
                        _status.Text = "Provenance couldn't preserve Windower's old settings file and start a new one.";
                    }
                };
                Add(startFresh);
            }
            return;
        }
        var profile = file.Find(name) ?? (name.Length == 0 ? file.Unnamed : null);
        if (profile is null) return;

        var keys = WindowerKeyNames.Pickable();
        var keyPicker = new ComboBox
        {
            Header = "Windower console key",
            ItemsSource = keys,
            DisplayMemberPath = nameof(ConsoleKeyChoice.Display),
            SelectedItem = keys.FirstOrDefault(k => k.Key.ScanCode == profile.ConsoleKey.ScanCode),
            MinWidth = 280,
        };
        keyPicker.SelectionChanged += (_, _) =>
        {
            if (keyPicker.SelectedItem is ConsoleKeyChoice choice)
                SaveWindower(directory, name, p => p.ConsoleKey = choice.Key);
        };
        Add(keyPicker);

        var allowWindows = new ToggleSwitch { Header = "Allow the Windows key", IsOn = profile.AllowWinKey };
        allowWindows.Toggled += (_, _) => SaveWindower(directory, name, p => p.AllowWinKey = allowWindows.IsOn);
        Add(allowWindows);
    }

    private void SaveWindower(string directory, string profileName, Action<WindowerProfile> change)
    {
        try
        {
            WindowerSettingsFile.Update(directory, _settings.Current.WindowerAddonLists, (file, _) =>
            {
                if (file.LoadError is not null) throw new InvalidDataException("Windower's settings.xml is invalid.");
                var profile = file.Find(profileName) ?? (profileName.Length == 0 ? file.Unnamed : null)
                    ?? throw new InvalidOperationException("That Windower profile no longer exists.");
                change(profile);
            });
            _settings.Save(_settings.Current);
            _status.Text = "Windower profile setting saved.";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't save Windower profile {Profile}", profileName);
            _status.Text = "Couldn't save that Windower profile setting. Check settings.xml and try again.";
        }
    }

    private void AddWindowerUpdates(string directory)
    {
        var branch = new ComboBox
        {
            Header = "Windower branch",
            ItemsSource = new[] { "Stable", "Development" },
            SelectedIndex = 0,
            MinWidth = 280,
        };
        try { branch.SelectedIndex = WindowerSettingsFile.Load(directory).Dev ? 1 : 0; }
        catch (Exception ex) { Log.Warning(ex, "Couldn't read Windower branch"); }
        branch.SelectionChanged += async (_, _) =>
        {
            if (!branch.IsEnabled || branch.SelectedIndex < 0) return;
            var dev = branch.SelectedIndex == 1;
            branch.IsEnabled = false;
            try
            {
                var updater = new WindowerUpdater(directory, dev ? "dev" : "stable");
                if (!await Task.Run(() => updater.PrepareBranchSwitchAsync()))
                {
                    _status.Text = "Couldn't switch Windower's branch. Try again in a moment.";
                    branch.SelectedIndex = dev ? 0 : 1;
                    return;
                }
                WindowerSettingsFile.Update(directory, _settings.Current.WindowerAddonLists, (file, _) => file.Dev = dev);
                _settings.Save(_settings.Current);
                _status.Text = "Windower will update to this branch the next time you log in.";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Couldn't switch Windower branch");
                _status.Text = "Couldn't switch Windower's branch. Check settings.xml and try again.";
                branch.SelectedIndex = dev ? 0 : 1;
            }
            finally { branch.IsEnabled = true; }
        };
        Add(branch);
        Add(new TextBlock
        {
            Text = "Stable is recommended. Development switches Windower, its plugins and addons to the development branch at the next login.",
            TextWrapping = TextWrapping.Wrap,
        });
    }

    private void AddAshitaProfile(string directory, string name)
    {
        try
        {
            var path = Path.Combine(AshitaBootFiles.Folder(directory), name);
            var config = AshitaBootConfig.Load(path);
            var scriptsDir = Path.Combine(directory, "scripts");
            var scripts = (Directory.Exists(scriptsDir) ? Directory.GetFiles(scriptsDir, "*.txt").Select(Path.GetFileName).OfType<string>() : [])
                .Order(StringComparer.OrdinalIgnoreCase).ToList();
            const string none = "None";
            if (config.Script is { Length: > 0 } script && !scripts.Contains(script, StringComparer.OrdinalIgnoreCase)) scripts.Add(script);
            var displayScripts = new[] { none }.Concat(scripts).ToArray();

            var label = new TextBox { Header = "Ashita configuration name", Text = config.Name ?? "" };
            label.LostFocus += (_, _) => SaveAshita(path, c => c.Name = label.Text.Trim(), () => Refresh());
            Add(label);
            var scriptPicker = new ComboBox
            {
                Header = "Startup script",
                ItemsSource = displayScripts,
                SelectedItem = string.IsNullOrWhiteSpace(config.Script) ? none : displayScripts.FirstOrDefault(s => s.Equals(config.Script, StringComparison.OrdinalIgnoreCase)) ?? config.Script,
                MinWidth = 280,
            };
            scriptPicker.SelectionChanged += (_, _) =>
            {
                if (scriptPicker.SelectedItem is string value) SaveAshita(path, c => c.Script = value == none ? "" : value);
            };
            Add(scriptPicker);
            var args = new TextBox { Header = "Startup script arguments", Text = config.ScriptArgs ?? "" };
            args.LostFocus += (_, _) => SaveAshita(path, c => c.ScriptArgs = args.Text.Trim());
            Add(args);
            if (AshitaBootFiles.IsShippedExample(name))
                Add(new TextBlock { Text = "The bundled example configuration is read-only. Duplicate it to change these settings.", TextWrapping = TextWrapping.Wrap });
            if (AshitaBootFiles.IsShippedExample(name))
            {
                label.IsEnabled = scriptPicker.IsEnabled = args.IsEnabled = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning(ex, "Couldn't load Ashita boot configuration {Name}", name);
            Add(new InfoBar { Title = "Ashita configuration unavailable", Message = "Couldn't read this Ashita boot configuration.", Severity = InfoBarSeverity.Warning, IsOpen = true, IsClosable = false });
        }
    }

    private void SaveAshita(string path, Action<AshitaBootConfig> change, Action? after = null)
    {
        try
        {
            var config = AshitaBootConfig.Load(path);
            change(config);
            if (config.Ini.Changed) config.Save(path);
            _status.Text = "Ashita boot configuration saved.";
            after?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't save Ashita boot configuration");
            _status.Text = "Couldn't save this Ashita boot configuration. Check that the file is writable.";
        }
    }

    private void BeginSection(string title)
    {
        var section = new StackPanel { Spacing = 10 };
        section.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
        });
        _form.Children.Add(FluentSurface.Card(section));
        _section = section;
    }

    private void Add(UIElement element) => (_section ?? _form).Children.Add(element);

    private void AddAction(Panel actions, string title, Func<Task> run)
    {
        var button = new Button { Content = title };
        button.Click += async (_, _) => await run();
        actions.Children.Add(button);
    }

    private async Task<string?> AskNameAsync(string title, string prompt, string initial, Func<string, string?> validate)
    {
        var name = new TextBox { Header = prompt, Text = initial, MaxLength = WindowerSettingsFile.MaxNameLength };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(name);
        panel.Children.Add(error);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = panel,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var problem = validate(name.Text.Trim());
            error.Message = problem ?? "";
            error.IsOpen = problem is not null;
            args.Cancel = problem is not null;
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? managerName(name.Text) : null;

        static string managerName(string value) => value.Trim();
    }

    private void Change(Func<string?> action)
    {
        try
        {
            var chosen = action();
            _status.Text = "";
            if (chosen is not null)
                _settings.SaveChange(s =>
                {
                    if (s.ThirdPartyHookPlatform == ThirdPartyHook.Ashita) s.AshitaBootConfig = chosen;
                    else s.WindowerProfile = chosen;
                });
            Refresh();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Changing the Windower profile or Ashita boot configuration failed");
            _status.Text = "Provenance couldn't change that profile. Check that the folder is writable and try again.";
        }
    }
}

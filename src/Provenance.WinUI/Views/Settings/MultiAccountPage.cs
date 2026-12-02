using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Game.Ashita;
using Provenance.Common.Game.ThirdParty;
using Provenance.Common.Game.Windower;
using Provenance.Common.Settings;
using Serilog;

namespace Provenance.WinUI.Views.Settings;

internal sealed class MultiAccountPage : UserControl
{
    private readonly SettingsService _settings;
    private readonly StackPanel _form = new() { Spacing = 12 };

    internal MultiAccountPage(SettingsService settings)
    {
        _settings = settings;
        Content = new ScrollViewer { Content = _form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += (_, _) => Refresh();
    }

    internal void Refresh()
    {
        if (!IsLoaded) return;
        _form.Children.Clear();
        var settings = _settings.Current;
        var platform = settings.ThirdPartyHookPlatform;
        var supported = platform is ThirdPartyHook.Windower or ThirdPartyHook.Ashita;
        _form.Children.Add(Text("Choose which accounts to start and the order in which they launch."));
        if (!supported)
            _form.Children.Add(Text("Multi-account login needs Windower or Ashita. Choose one in General Settings."));

        AddToggle("Continue after a login error", settings.MultiContinueOnError, (s, value) => s.MultiContinueOnError = value, supported);
        AddToggle("Close Provenance when finished", settings.MultiCloseWhenFinished, (s, value) => s.MultiCloseWhenFinished = value, supported);
        AddToggle("Start all accounts when Provenance opens", settings.MultiStartAtOpen, (s, value) => s.MultiStartAtOpen = value, supported);

        var profiles = ProfilesInOrder(settings);
        var choices = Choices(settings);
        if (profiles.Length == 0) _form.Children.Add(Text("Add an account to configure multi-account login."));

        for (int i = 0; i < profiles.Length; i++)
        {
            var profile = profiles[i];
            var entry = settings.MultiAccounts.FirstOrDefault(e => e.ProfileId == profile.Id);
            var name = AccountNames.Of(settings.Profiles, profile);
            var row = new StackPanel { Spacing = 4 };
            var enabled = new CheckBox { Content = name, IsChecked = entry?.Enabled == true, IsEnabled = supported && entry?.CredentialsRefused != true };
            AutomationProperties.SetName(enabled, $"Start {name}");
            enabled.Checked += (_, _) => Save(profile.Id, e => { if (!e.CredentialsRefused) e.Enabled = true; });
            enabled.Unchecked += (_, _) => Save(profile.Id, e => e.Enabled = false);
            row.Children.Add(enabled);
            if (entry?.Problem is { } problem) row.Children.Add(Text(problem));
            if (entry?.CredentialsRefused == true) row.Children.Add(Text("Edit this account's login details to turn it on again."));

            var label = platform == ThirdPartyHook.Ashita ? "Ashita boot configuration" : "Windower profile";
            var picker = new ComboBox
            {
                Header = label,
                ItemsSource = new[] { "Select a profile" }.Concat(choices.Select(c => c.Display)).ToArray(),
                SelectedIndex = Array.FindIndex(choices, c => string.Equals(c.Name, entry?.ThirdPartyHookProfile, StringComparison.OrdinalIgnoreCase)) + 1,
                IsEnabled = supported,
            };
            AutomationProperties.SetName(picker, $"{label} for {name}");
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedIndex < 0) return;
                var selected = picker.SelectedIndex == 0 ? null : choices[picker.SelectedIndex - 1].Name;
                Save(profile.Id, e => e.ThirdPartyHookProfile = selected);
            };
            row.Children.Add(picker);
            var order = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            order.Children.Add(MoveButton("Move up", name, profile.Id, -1, supported && i > 0));
            order.Children.Add(MoveButton("Move down", name, profile.Id, 1, supported && i < profiles.Length - 1));
            row.Children.Add(order);
            _form.Children.Add(row);
        }
    }

    private Button MoveButton(string label, string name, string id, int offset, bool enabled)
    {
        var button = new Button { Content = label, IsEnabled = enabled };
        AutomationProperties.SetName(button, $"{label}: {name}");
        button.Click += (_, _) =>
        {
            _settings.SaveChange(s =>
            {
                var ordered = ProfilesInOrder(s).Select(p => s.MultiAccounts.FirstOrDefault(e => e.ProfileId == p.Id)
                    ?? new MultiAccountEntry { ProfileId = p.Id }).ToList();
                var from = ordered.FindIndex(e => e.ProfileId == id);
                var to = from + offset;
                if (from < 0 || to < 0 || to >= ordered.Count) return;
                (ordered[from], ordered[to]) = (ordered[to], ordered[from]);
                s.MultiAccounts = ordered;
            });
            Refresh();
        };
        return button;
    }

    private void Save(string id, Action<MultiAccountEntry> change) => _settings.SaveChange(s =>
    {
        if (!s.Profiles.Any(p => p.Id == id)) return;
        var entry = s.MultiAccounts.FirstOrDefault(e => e.ProfileId == id);
        if (entry is null)
        {
            s.MultiAccounts = ProfilesInOrder(s).Select(p => s.MultiAccounts.FirstOrDefault(e => e.ProfileId == p.Id)
                ?? new MultiAccountEntry { ProfileId = p.Id }).ToList();
            entry = s.MultiAccounts.First(e => e.ProfileId == id);
        }
        change(entry);
    });

    private static Account[] ProfilesInOrder(LauncherSettings s)
    {
        var profiles = s.Profiles.DistinctBy(p => p.Id).ToDictionary(p => p.Id);
        return s.MultiAccounts.Select(e => e.ProfileId).Concat(s.Profiles.Select(p => p.Id)).Distinct()
            .Where(profiles.ContainsKey).Select(id => profiles[id]).ToArray();
    }

    private static (string Name, string Display)[] Choices(LauncherSettings settings)
    {
        try
        {
            var target = PlayTarget.For(settings, null);
            if (target.Dir is not { } directory) return [];
            if (target.Platform == ThirdPartyHook.Ashita)
                return AshitaBootFiles.Names(directory).Select(n => (n.File, n.Shown)).ToArray();
            if (target.Platform != ThirdPartyHook.Windower) return [];
            var names = WindowerInstall.Profiles(directory);
            return names.Select(n => (n, WindowerInstall.DisplayName(n, names))).ToArray();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't load multi-account launch profiles");
            return [];
        }
    }

    private void AddToggle(string label, bool initial, Action<LauncherSettings, bool> change, bool enabled)
    {
        var toggle = new ToggleSwitch { Header = label, IsOn = initial, IsEnabled = enabled };
        toggle.Toggled += (_, _) => _settings.SaveChange(s => change(s, toggle.IsOn));
        _form.Children.Add(toggle);
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}

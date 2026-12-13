using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.IO;
using Provenance.Common.Game.Ashita;
using Provenance.Common.Game.ThirdParty;
using Provenance.Common.Game.Windower;
using Provenance.Common.Login;
using Provenance.Common.Security;
using Provenance.Common.Settings;
using Provenance.WinUI.Services;
using Provenance.WinUI.Views.Dialogs;
using Serilog;
using Provenance.WinUI.Controls;

namespace Provenance.WinUI.Views.Settings;

internal sealed class AddonsPluginsPage : UserControl
{
    private const string InitTxtGroup = "Loaded by your init.txt";
    private const string InitCommandGroup = "Loaded by this profile's init command";
    private const string AshitaScriptGroup = "Set by your script";

    private sealed record Entry(AddonKind Kind, AddonListing Listing, bool Enabled, bool CanChange,
        string? Note = null, bool CanInstall = false, string? Group = null);

    private readonly SettingsService _settings;
    private readonly StackPanel _form = new() { Spacing = 12, Padding = new Thickness(12), MaxWidth = 1120, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly ComboBox _category = new() { MinWidth = 210 };
    private readonly TextBox _search = new() { Header = "Search" };
    private readonly ToggleSwitch _global = new() { Header = "Use the same addon and plugin lists for every Windower profile" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private Entry[] _entries = [];
    private int _request;
    private bool _updatingGlobal;
    private bool _syncingSections;
    private bool _busy;
    private readonly List<Expander> _sectionExpanders = [];

    internal AddonsPluginsPage(SettingsService settings)
    {
        _settings = settings;
        Content = new ScrollViewer
        {
            Content = _form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _form.Children.Add(FluentSurface.Card(new TextBlock
        {
            Text = "Turn installed addons and plugins on or off for the selected Windower profile or Ashita boot configuration. Changes save to that profile's settings.",
            TextWrapping = TextWrapping.Wrap,
        }));
        var filters = new StackPanel { Spacing = 10 };
        filters.Children.Add(new TextBlock { Text = "Browse installed content", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        filters.Children.Add(_category);
        filters.Children.Add(_global);
        filters.Children.Add(_search);
        _form.Children.Add(FluentSurface.Card(filters));
        var results = new StackPanel { Spacing = 8 };
        results.Children.Add(_status);
        results.Children.Add(_rows);
        _form.Children.Add(FluentSurface.Card(results));
        _category.SelectionChanged += (_, _) => Render();
        _search.TextChanged += (_, _) => Render();
        _global.Toggled += async (_, _) =>
        {
            if (_updatingGlobal || _busy) return;
            if (_settings.Current.ThirdPartyHookPlatform != ThirdPartyHook.Windower) return;
            var target = PlayTarget.For(_settings.Current, null);
            if (target.Dir is null) return;
            _busy = true;
            Render();
            string? problem = null;
            try
            {
                await Task.Run(() => AddonSwitches.SetUseGlobal(_settings, target.Dir, target.Profile, _global.IsOn));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Couldn't change Windower's shared addon list setting");
                problem = "Provenance couldn't save this setting. Check that the Windower folder is writable.";
            }
            _busy = false;
            await RefreshAsync();
            if (problem is not null) _status.Text = problem;
        };
        Loaded += async (_, _) => await RefreshAsync();
    }

    internal async Task RefreshAsync()
    {
        if (!IsLoaded) return;
        int request = ++_request;
        _status.Text = "Scanning addons and plugins…";
        _rows.Children.Clear();
        var current = _settings.Current;
        var target = PlayTarget.For(current, null);
        var category = target.Platform == ThirdPartyHook.Ashita
            ? new[] { "Addons", "Plugins", "PlayOnline plugins" }
            : new[] { "Addons", "Plugins" };
        _category.ItemsSource = category;
        if (_category.SelectedIndex < 0 || _category.SelectedIndex >= category.Length) _category.SelectedIndex = 0;
        _global.Visibility = target.Platform == ThirdPartyHook.Windower ? Visibility.Visible : Visibility.Collapsed;
        _global.IsEnabled = false;
        if (target.Platform is not (ThirdPartyHook.Ashita or ThirdPartyHook.Windower) || target.Dir is not { } dir)
        {
            _entries = [];
            _status.Text = "Choose Windower or Ashita and its folder in General Settings first.";
            return;
        }

        try
        {
            _entries = await Task.Run(() => Scan(current, target, dir));
            if (request != _request) return;
            if (target.Platform == ThirdPartyHook.Windower)
            {
                var own = current.WindowerAddonLists?.GetValueOrDefault(target.Profile);
                _updatingGlobal = true;
                _global.IsOn = own is not { UseGlobal: false };
                _updatingGlobal = false;
                _global.IsEnabled = !FolderPins.Linked(dir) && !_busy;
            }
            _status.Text = _entries.Length == 0 ? "No addons or plugins were found for this profile." : "Changes save immediately.";
            Render();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't scan addons and plugins in {Folder}", dir);
            _entries = [];
            _status.Text = "Provenance couldn't read addons and plugins in that folder.";
        }
    }

    private static Entry[] Scan(LauncherSettings settings, PlayTarget target, string dir)
    {
        if (target.Platform == ThirdPartyHook.Windower)
        {
            if (FolderPins.Linked(dir)) return [];
            var config = WindowerSettingsFile.Load(dir);
            var effective = WindowerAddonList.Effective(config, settings.WindowerAddonLists, target.Profile, settings.WindowerSharedExtras);
            var plugins = WindowerPlugins.Scan(dir);
            var addonMetadata = WindowerAddons.AddonsXml(dir);
            var addons = WindowerAddons.Scan(dir, addonMetadata, readmes: true);
            var profile = config.Find(target.Profile) ?? new WindowerProfile();
            var pluginLaunch = WindowerAddonList.ForLaunch(dir, profile,
                new WindowerAddonList { Plugins = effective.Plugins }, plugins, addons);
            var addonLaunch = WindowerAddonList.ForLaunch(dir, profile,
                new WindowerAddonList { Addons = effective.Addons }, plugins, addons);
            var pluginGroups = LoadedGroups(pluginLaunch.Skipped);
            var addonGroups = LoadedGroups(addonLaunch.Skipped);
            foreach (var name in pluginLaunch.InitCommandPlugins) pluginGroups[name] = InitCommandGroup;
            foreach (var name in addonLaunch.InitCommandAddons) addonGroups[name] = InitCommandGroup;
            var manifest = WindowerManifest.LoadCached(dir);
            var tree = WindowerAddonTree.Load(WindowerAddonTree.CachePath(dir));
            var entries = plugins.Where(p => !p.Hidden || p.Installed || effective.Plugins.Contains(p.Listing.Key, StringComparer.OrdinalIgnoreCase)).Select(p =>
                {
                    var enabled = effective.Plugins.Contains(p.Listing.Key, StringComparer.OrdinalIgnoreCase);
                    return new Entry(AddonKind.Plugin, p.Listing, enabled,
                        !p.Required && p.IsWindowerPlugin && p.Installed && (!p.Outdated && !p.NeedsNewerWindower || enabled) && !pluginGroups.ContainsKey(p.Listing.Key),
                        p.Required ? "Required by Windower" : !p.IsWindowerPlugin ? "This DLL is not a Windower plugin" :
                        p.Outdated || p.NeedsNewerWindower ? "This plugin is incompatible with the installed Windower version" :
                        pluginGroups.GetValueOrDefault(p.Listing.Key),
                        !p.Installed && p.InManifest,
                        pluginGroups.GetValueOrDefault(p.Listing.Key));
                })
                .Concat((manifest?.Plugins ?? []).Where(p => plugins.All(found => !found.Listing.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase)))
                    .Select(p => new Entry(AddonKind.Plugin, AddonListing.Named(p.Name), false, false, "Not installed", true)))
                .Concat(addons.Select(a => new Entry(AddonKind.Addon, a.Listing,
                    effective.Addons.Contains(a.Listing.Key, StringComparer.OrdinalIgnoreCase)
                        && !(AutoLogin.AcceptsLicence(settings) && a.Listing.Key.Equals(AutoLogin.WindowerAddon, StringComparison.OrdinalIgnoreCase)),
                    !(AutoLogin.AcceptsLicence(settings) && a.Listing.Key.Equals(AutoLogin.WindowerAddon, StringComparison.OrdinalIgnoreCase))
                        && !addonGroups.ContainsKey(a.Listing.Key),
                    AutoLogin.AcceptsLicence(settings) && a.Listing.Key.Equals(AutoLogin.WindowerAddon, StringComparison.OrdinalIgnoreCase)
                        ? "Replaced by Provenance auto-login" : addonGroups.GetValueOrDefault(a.Listing.Key),
                    false, addonGroups.GetValueOrDefault(a.Listing.Key))))
                .ToList();
            var installedAddons = addons.Select(a => a.Listing.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var offered in tree?.Addons.Where(a => !installedAddons.Contains(a.Name)) ?? [])
            {
                addonMetadata.TryGetValue(offered.Name, out var metadata);
                entries.Add(new(AddonKind.Addon,
                    new AddonListing(offered.Name, offered.Name, null, metadata?.Author, metadata?.Description, null)
                    {
                        Docs = WindowerAddonTree.ReadmeLink(offered, config.Branch) is { } link ? new AddonDocs(AddonDocsKind.Link, link) : null,
                    },
                    effective.Addons.Contains(offered.Name, StringComparer.OrdinalIgnoreCase), true, "Not installed", true));
            }
            foreach (var name in effective.Plugins.Where(n => entries.All(e => e.Kind != AddonKind.Plugin || !e.Listing.Key.Equals(n, StringComparison.OrdinalIgnoreCase))))
                entries.Add(new(AddonKind.Plugin, AddonListing.Named(name), true, true, "Not installed"));
            foreach (var name in effective.Addons.Where(n => entries.All(e => e.Kind != AddonKind.Addon || !e.Listing.Key.Equals(n, StringComparison.OrdinalIgnoreCase))))
                entries.Add(new(AddonKind.Addon, AddonListing.Named(name), true, true, "Not installed"));
            return entries.ToArray();
        }

        if (string.IsNullOrWhiteSpace(target.Profile) || !File.Exists(AddonSwitches.BootPath(dir, target.Profile))) return [];
        var boot = AshitaBootConfig.Load(AddonSwitches.BootPath(dir, target.Profile));
        var script = AddonSwitches.OpenScript(dir, boot.Script) ?? AshitaScript.FromBytes([]);
        bool readOnly = AshitaBootFiles.IsShippedExample(target.Profile);
        bool acceptsLicence = AutoLogin.AcceptsLicence(settings);
        var ashitaPlugins = AshitaPlugins.Scan(dir);
        var entriesAshita = AshitaAddons.Scan(dir).Select(a =>
            {
                var state = script.Addon(a.Listing.Key);
                var replaced = acceptsLicence && a.Listing.Key.Equals(AutoLogin.AshitaAddon, StringComparison.OrdinalIgnoreCase);
                bool enabled = state == AshitaLoad.On && !replaced;
                bool incompatible = a.NotForAshitaV4 || replaced;
                return new Entry(AddonKind.Addon, a.Listing, enabled,
                    !readOnly && state != AshitaLoad.ByScript && (!incompatible || enabled)
                        && (enabled || AddonSwitches.Loadable(AddonKind.Addon, a.Listing.Key)),
                    a.NotForAshitaV4 ? "Made for another Ashita version" : replaced ? "Replaced by Provenance auto-login" :
                        state == AshitaLoad.ByScript ? "Loaded or unloaded by the Ashita script; Provenance leaves it unchanged" : null,
                    Group: state == AshitaLoad.ByScript ? AshitaScriptGroup : null);
            })
            .Concat(ashitaPlugins.Where(p => p.Kind == AshitaPluginKind.Plugin).Select(p => new Entry(AddonKind.Plugin,
                p.Listing,
                script.Plugin(p.Listing.Key) == AshitaLoad.On,
                !readOnly && script.Plugin(p.Listing.Key) != AshitaLoad.ByScript
                    && (!(p.ForOtherAshita || p.Outdated) || script.Plugin(p.Listing.Key) != AshitaLoad.Off)
                    && (script.Plugin(p.Listing.Key) != AshitaLoad.Off || AddonSwitches.Loadable(AddonKind.Plugin, p.Listing.Key)),
                p.ForOtherAshita ? "Built for another Ashita version" : p.Outdated ? "Out of date" :
                    script.Plugin(p.Listing.Key) == AshitaLoad.ByScript ? "Loaded or unloaded by the Ashita script; Provenance leaves it unchanged" : null,
                Group: script.Plugin(p.Listing.Key) == AshitaLoad.ByScript ? AshitaScriptGroup : null)))
            .ToList();
        foreach (var name in script.Addons.Where(a => entriesAshita.All(e => e.Kind != AddonKind.Addon || !e.Listing.Key.Equals(a.Name, StringComparison.OrdinalIgnoreCase))))
            entriesAshita.Add(new(AddonKind.Addon, AddonListing.Named(name.Name), name.State == AshitaLoad.On, !readOnly && name.State != AshitaLoad.ByScript,
                name.State == AshitaLoad.ByScript ? "Loaded or unloaded by the Ashita script; Provenance leaves it unchanged" : "Not installed",
                Group: name.State == AshitaLoad.ByScript ? AshitaScriptGroup : null));
        foreach (var name in script.Plugins.Where(p => entriesAshita.All(e => e.Kind != AddonKind.Plugin || !e.Listing.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase))))
            entriesAshita.Add(new(AddonKind.Plugin, AddonListing.Named(name.Name), name.State == AshitaLoad.On, !readOnly && name.State != AshitaLoad.ByScript,
                name.State == AshitaLoad.ByScript ? "Loaded or unloaded by the Ashita script; Provenance leaves it unchanged" : "Not installed",
                Group: name.State == AshitaLoad.ByScript ? AshitaScriptGroup : null));
        foreach (var plugin in ashitaPlugins.Where(p => p.Kind == AshitaPluginKind.PolPlugin).Select(p => p.Listing.Key)
                     .Where(AshitaPolPlugins.IsTakeover).Distinct(StringComparer.OrdinalIgnoreCase))
            entriesAshita.Add(new(AddonKind.PolPlugin, AddonListing.Named(plugin), false, false, AshitaPolPlugins.IncompatibleReason(plugin)));
        foreach (var plugin in boot.PolPlugins.Where(p => !AshitaPolPlugins.IsTakeover(p.Name)
                     && entriesAshita.All(e => e.Kind != AddonKind.PolPlugin || !e.Listing.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase))))
            entriesAshita.Add(new(AddonKind.PolPlugin, AddonListing.Named(plugin.Name), plugin.On, !readOnly, "Not installed"));
        foreach (var plugin in ashitaPlugins.Where(p => p.Kind == AshitaPluginKind.PolPlugin && !AshitaPolPlugins.IsTakeover(p.Listing.Key)))
        {
            var isOn = boot.PolPlugins.Any(p => p.On && p.Name.Equals(plugin.Listing.Key, StringComparison.OrdinalIgnoreCase));
            if (entriesAshita.All(e => e.Kind != AddonKind.PolPlugin || !e.Listing.Key.Equals(plugin.Listing.Key, StringComparison.OrdinalIgnoreCase)))
                entriesAshita.Add(new(AddonKind.PolPlugin, plugin.Listing, isOn, !readOnly, plugin.ForOtherAshita || plugin.Outdated ? "This plugin is incompatible with the installed Ashita version" : null));
        }
        return entriesAshita.ToArray();
    }

    private static Dictionary<string, string> LoadedGroups(IEnumerable<string> skipped)
    {
        var groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in skipped)
        {
            var suffix = item.LastIndexOf(" (", StringComparison.Ordinal);
            if (suffix <= 0 || !item.EndsWith(')')) continue;
            var name = item[..suffix];
            var reason = item[(suffix + 2)..^1];
            if (!reason.StartsWith("already loaded by ", StringComparison.Ordinal)) continue;
            groups[name] = reason.EndsWith("init.txt", StringComparison.OrdinalIgnoreCase) ? InitTxtGroup : InitCommandGroup;
        }
        return groups;
    }

    private void Render()
    {
        if (!IsLoaded) return;
        var category = _category.SelectedItem?.ToString() switch
        {
            "Plugins" => AddonKind.Plugin,
            "PlayOnline plugins" => AddonKind.PolPlugin,
            _ => AddonKind.Addon,
        };
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _rows.Children.Clear();
        _sectionExpanders.Clear();
        var visible = _entries.Where(e => e.Kind == category)
                     .Where(e => words.All(w => e.Listing.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                         || e.Listing.Key.Contains(w, StringComparison.OrdinalIgnoreCase)
                         || e.Listing.Author?.Contains(w, StringComparison.OrdinalIgnoreCase) == true
                         || e.Listing.Description?.Contains(w, StringComparison.OrdinalIgnoreCase) == true))
                     .OrderBy(e => e.Listing.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var entry in visible.Where(e => e.Group is null))
            _rows.Children.Add(BuildEntryRow(entry));
        foreach (var group in visible.Where(e => e.Group is not null).GroupBy(e => e.Group!, StringComparer.Ordinal))
        {
            var expander = new Expander
            {
                Header = $"{group.Key} ({group.Count()})",
                IsExpanded = !_settings.Current.AddonSectionsFolded,
                Content = new StackPanel { Spacing = 8 },
            };
            var groupRows = (StackPanel)expander.Content;
            groupRows.Children.Add(new TextBlock { Text = GroupHelp(group.Key), TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
            foreach (var entry in group) groupRows.Children.Add(BuildEntryRow(entry));
            expander.Expanding += (_, _) => SetSectionsExpanded(true);
            expander.Collapsed += (_, _) => SetSectionsExpanded(false);
            _sectionExpanders.Add(expander);
            _rows.Children.Add(expander);
        }
    }

    private void SetSectionsExpanded(bool expanded)
    {
        if (_syncingSections) return;
        _settings.SaveChange(settings => settings.AddonSectionsFolded = !expanded);
        _syncingSections = true;
        foreach (var expander in _sectionExpanders)
            if (expander.IsExpanded != expanded) expander.IsExpanded = expanded;
        _syncingSections = false;
    }

    private static string GroupHelp(string group) => group switch
    {
        InitTxtGroup => "Windower's scripts\\init.txt loads these itself, or runs a script that does, so they load regardless of this list. Remove the loading line from that script to control them here.",
        InitCommandGroup => "This profile's init command loads these itself, so they load regardless of this list.",
        AshitaScriptGroup => "The Ashita script controls these. Provenance leaves their state unchanged because it can't safely manage them.",
        _ => "",
    };

    private UIElement BuildEntryRow(Entry entry)
    {
            var row = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 0, 4) };
            var title = entry.Listing.Version is { Length: > 0 } version ? $"{entry.Listing.Name}  {version}" : entry.Listing.Name;
            var toggle = new ToggleSwitch { Header = title, IsOn = entry.Enabled, IsEnabled = entry.CanChange };
            AutomationProperties.SetName(toggle, $"Enable {entry.Kind.ToString().ToLowerInvariant()} {entry.Listing.Name}");
            toggle.Toggled += async (_, _) => await SwitchAsync(entry, toggle.IsOn);
            toggle.IsEnabled = entry.CanChange && !_busy;
            row.Children.Add(toggle);
            if (entry.Listing.Author is { Length: > 0 } author) row.Children.Add(new TextBlock { Text = author, Opacity = 0.8 });
            if (entry.Listing.Description is { Length: > 0 } description) row.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
            if (entry.Note is { Length: > 0 } note) row.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
            var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (entry.Listing.Location is { } location && (Directory.Exists(location) || File.Exists(location)))
            {
                var open = new Button { Content = entry.Kind == AddonKind.Addon ? "Open folder" : "Show file" };
                open.Click += (_, _) =>
                {
                    try
                    {
                        if (Directory.Exists(location)) Explorer.ShowFolder(location);
                        else if (File.Exists(location)) Explorer.ShowFile(location);
                        else _status.Text = $"{entry.Listing.Name} isn't installed any more.";
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Couldn't open the location of {Name}", entry.Listing.Name);
                        _status.Text = "Windows couldn't open that location.";
                    }
                };
                links.Children.Add(open);
            }
            if (entry.Listing.Docs is { } docs)
            {
                var open = new Button { Content = "Documentation" };
                open.Click += async (_, _) => await OpenDocsAsync(entry.Listing.Name, docs);
                links.Children.Add(open);
            }
            if (links.Children.Count > 0) row.Children.Add(links);
            if (entry.CanInstall)
            {
                var install = new Button { Content = "Install", IsEnabled = !_busy };
                AutomationProperties.SetName(install, $"Install {entry.Listing.Name}");
                install.Click += async (_, _) => await InstallAsync(entry);
                row.Children.Add(install);
            }
        return row;
    }

    private async Task OpenDocsAsync(string name, AddonDocs docs)
    {
        try
        {
            if (docs.Kind == AddonDocsKind.Link)
                Explorer.OpenLink(new Uri(docs.Target, UriKind.Absolute));
            else if (docs.Kind == AddonDocsKind.Page)
                Explorer.OpenFile(docs.Target);
            else if (ReadmeFiles.ReadText(docs.Target) is { } text)
                await ReadmeDialog.ShowAsync(XamlRoot, $"{name} documentation", text, ReadmeFiles.IsMarkdown(docs.Target));
            else
                _status.Text = $"Provenance couldn't read the documentation for {name}.";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't open the documentation for {Name}", name);
            _status.Text = $"Windows couldn't open the documentation for {name}.";
        }
    }

    private async Task SwitchAsync(Entry entry, bool enabled)
    {
        if (_busy) return;
        var current = _settings.Current;
        var target = PlayTarget.For(current, null);
        if (target.Dir is not { } dir) return;
        _busy = true;
        _status.Text = $"Saving {entry.Listing.Name}…";
        Render();
        string? problem = null;
        try
        {
            await Task.Run(() =>
            {
                if (target.Platform == ThirdPartyHook.Windower)
                    AddonSwitches.SwitchWindower(_settings, dir, target.Profile, entry.Kind, entry.Listing.Key, enabled, null);
                else if (target.Platform == ThirdPartyHook.Ashita)
                    _ = AddonSwitches.SwitchAshita(dir, target.Profile, entry.Kind, entry.Listing.Key, entry.Listing.Name, enabled);
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't change {AddonKind} {AddonName}", entry.Kind, entry.Listing.Name);
            problem = "Provenance couldn't save that change. Check that the folder is writable.";
        }
        _busy = false;
        await RefreshAsync();
        if (problem is not null) _status.Text = problem;
    }

    private async Task InstallAsync(Entry entry)
    {
        if (_busy || entry.Kind == AddonKind.PolPlugin) return;
        var target = PlayTarget.For(_settings.Current, null);
        if (target.Platform != ThirdPartyHook.Windower || target.Dir is not { } dir) return;
        _busy = true;
        string? resultMessage = null;
        _status.Text = $"Installing {entry.Listing.Name}…";
        Render();
        try
        {
            var branch = WindowerSettingsFile.Load(dir).Branch;
            var updater = new WindowerUpdater(dir, branch);
            var result = await (entry.Kind == AddonKind.Plugin
                ? updater.InstallPluginAsync(entry.Listing.Key)
                : updater.InstallAddonAsync(entry.Listing.Key));
            if (result.Installed) resultMessage = $"{entry.Listing.Name} is installed.";
            else
            {
                Log.Warning("Could not install {Addon}: {Errors}", entry.Listing.Key, string.Join(" | ", result.Errors));
                resultMessage = $"{entry.Listing.Name} couldn't be installed. {result.Errors.FirstOrDefault() ?? "Windower's servers didn't send it."}";
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not install {Addon}", entry.Listing.Key);
            resultMessage = $"{entry.Listing.Name} couldn't be installed. Check your connection and try again.";
        }
        finally
        {
            _busy = false;
            await RefreshAsync();
            if (resultMessage is not null) _status.Text = resultMessage;
        }
    }
}

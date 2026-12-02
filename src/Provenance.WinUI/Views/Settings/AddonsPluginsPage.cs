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

namespace Provenance.WinUI.Views.Settings;

internal sealed class AddonsPluginsPage : UserControl
{
    private sealed record Entry(AddonKind Kind, AddonListing Listing, bool Enabled, bool CanChange, string? Note = null, bool CanInstall = false);

    private readonly SettingsService _settings;
    private readonly StackPanel _form = new() { Spacing = 10, Padding = new Thickness(16) };
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly ComboBox _category = new() { MinWidth = 210 };
    private readonly TextBox _search = new() { Header = "Search" };
    private readonly ToggleSwitch _global = new() { Header = "Use the same addon and plugin lists for every Windower profile" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private Entry[] _entries = [];
    private int _request;
    private bool _updatingGlobal;
    private bool _busy;

    internal AddonsPluginsPage(SettingsService settings)
    {
        _settings = settings;
        Content = new ScrollViewer { Content = _form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _form.Children.Add(new TextBlock
        {
            Text = "Turn installed addons and plugins on or off for the selected Windower profile or Ashita boot configuration. Changes save to that profile's settings.",
            TextWrapping = TextWrapping.Wrap,
        });
        _form.Children.Add(_category);
        _form.Children.Add(_global);
        _form.Children.Add(_search);
        _form.Children.Add(_status);
        _form.Children.Add(_rows);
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
            var launch = WindowerAddonList.ForLaunch(dir, profile, effective, plugins, addons);
            var initPlugins = launch.InitCommandPlugins.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var initAddons = launch.InitCommandAddons.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var manifest = WindowerManifest.LoadCached(dir);
            var tree = WindowerAddonTree.Load(WindowerAddonTree.CachePath(dir));
            var entries = plugins.Where(p => !p.Hidden || p.Installed || effective.Plugins.Contains(p.Listing.Key, StringComparer.OrdinalIgnoreCase)).Select(p =>
                {
                    var enabled = effective.Plugins.Contains(p.Listing.Key, StringComparer.OrdinalIgnoreCase);
                    return new Entry(AddonKind.Plugin, p.Listing, enabled,
                        !p.Required && p.IsWindowerPlugin && p.Installed && (!p.Outdated && !p.NeedsNewerWindower || enabled) && !initPlugins.Contains(p.Listing.Key),
                        p.Required ? "Required by Windower" : !p.IsWindowerPlugin ? "This DLL is not a Windower plugin" :
                        p.Outdated || p.NeedsNewerWindower ? "This plugin is incompatible with the installed Windower version" :
                        initPlugins.Contains(p.Listing.Key) ? "Loaded by the profile's init command" : null,
                        !p.Installed && p.InManifest);
                })
                .Concat((manifest?.Plugins ?? []).Where(p => plugins.All(found => !found.Listing.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase)))
                    .Select(p => new Entry(AddonKind.Plugin, AddonListing.Named(p.Name), false, false, "Not installed", true)))
                .Concat(addons.Select(a => new Entry(AddonKind.Addon, a.Listing,
                    effective.Addons.Contains(a.Listing.Key, StringComparer.OrdinalIgnoreCase)
                        && !(AutoLogin.AcceptsLicence(settings) && a.Listing.Key.Equals(AutoLogin.WindowerAddon, StringComparison.OrdinalIgnoreCase)),
                    !(AutoLogin.AcceptsLicence(settings) && a.Listing.Key.Equals(AutoLogin.WindowerAddon, StringComparison.OrdinalIgnoreCase))
                        && !initAddons.Contains(a.Listing.Key),
                    AutoLogin.AcceptsLicence(settings) && a.Listing.Key.Equals(AutoLogin.WindowerAddon, StringComparison.OrdinalIgnoreCase)
                        ? "Replaced by Provenance auto-login" : initAddons.Contains(a.Listing.Key) ? "Loaded by the profile's init command" : null)))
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
                bool enabled = state != AshitaLoad.Off && !replaced;
                bool incompatible = a.NotForAshitaV4 || replaced;
                return new Entry(AddonKind.Addon, a.Listing, enabled,
                    !readOnly && state != AshitaLoad.ByScript && (!incompatible || enabled)
                        && (enabled || AddonSwitches.Loadable(AddonKind.Addon, a.Listing.Key)),
                    a.NotForAshitaV4 ? "Made for another Ashita version" : replaced ? "Replaced by Provenance auto-login" : null);
            })
            .Concat(ashitaPlugins.Where(p => p.Kind == AshitaPluginKind.Plugin).Select(p => new Entry(AddonKind.Plugin,
                p.Listing,
                script.Plugin(p.Listing.Key) != AshitaLoad.Off,
                !readOnly && script.Plugin(p.Listing.Key) != AshitaLoad.ByScript
                    && (!(p.ForOtherAshita || p.Outdated) || script.Plugin(p.Listing.Key) != AshitaLoad.Off)
                    && (script.Plugin(p.Listing.Key) != AshitaLoad.Off || AddonSwitches.Loadable(AddonKind.Plugin, p.Listing.Key)),
                p.ForOtherAshita ? "Built for another Ashita version" : p.Outdated ? "Out of date" : null)))
            .ToList();
        foreach (var name in script.Addons.Where(a => entriesAshita.All(e => e.Kind != AddonKind.Addon || !e.Listing.Key.Equals(a.Name, StringComparison.OrdinalIgnoreCase))))
            entriesAshita.Add(new(AddonKind.Addon, AddonListing.Named(name.Name), name.State != AshitaLoad.Off, !readOnly && name.State != AshitaLoad.ByScript, "Not installed"));
        foreach (var name in script.Plugins.Where(p => entriesAshita.All(e => e.Kind != AddonKind.Plugin || !e.Listing.Key.Equals(p.Name, StringComparison.OrdinalIgnoreCase))))
            entriesAshita.Add(new(AddonKind.Plugin, AddonListing.Named(name.Name), name.State != AshitaLoad.Off, !readOnly && name.State != AshitaLoad.ByScript, "Not installed"));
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
        foreach (var entry in _entries.Where(e => e.Kind == category)
                     .Where(e => words.All(w => e.Listing.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                         || e.Listing.Key.Contains(w, StringComparison.OrdinalIgnoreCase)
                         || e.Listing.Author?.Contains(w, StringComparison.OrdinalIgnoreCase) == true
                         || e.Listing.Description?.Contains(w, StringComparison.OrdinalIgnoreCase) == true))
                     .OrderBy(e => e.Listing.Name, StringComparer.OrdinalIgnoreCase))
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
            _rows.Children.Add(row);
        }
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

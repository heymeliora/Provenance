using System.IO;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common;
using Provenance.Common.Game;
using Provenance.Common.Install;
using Provenance.Common.PolFormat;
using Provenance.Common.Security;
using Provenance.Common.Settings;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Services;
using Provenance.WinUI.Controls;

namespace Provenance.WinUI.Views.Settings;

internal sealed class GeneralPage : UserControl
{
    private static readonly string[] FeedRegions = ["auto", "na", "eu", "jp"];
    private readonly StackPanel _form = new() { Spacing = 14, Padding = new Thickness(12), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Center };
    private StackPanel? _section;
    private readonly TextBlock _logsStatus = new() { TextWrapping = TextWrapping.Wrap };

    internal GeneralPage(SettingsService settings, Func<Task> reloadFeeds, Func<Task> repair, Func<Task> install)
    {
        Content = new ScrollViewer
        {
            Content = _form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var region = settings.DetectedRegion;
        var viewer = region is { } r ? PolPaths.TryGetInstallFolder(r, GameProduct.Viewer) : null;
        var game = region is { } gameRegion ? PolPaths.TryGetInstallFolder(gameRegion, GameProduct.Game) : null;
        AddSection("Installation");
        AddText(region switch
        {
            PolRegion.UnitedStates => "North America",
            PolRegion.Europe => "Europe",
            PolRegion.Japan => "Japan",
            _ => "No PlayOnline install found",
        });
        AddFolder("PlayOnline Viewer folder", viewer);
        AddFolder("FINAL FANTASY XI folder", game);
        AddFolder("Logs folder", AppPaths.Logs);
        var openLogs = new Button { Content = "Open logs folder" };
        openLogs.Click += (_, _) =>
        {
            try
            {
                if (!Directory.Exists(AppPaths.Logs)) { _logsStatus.Text = $"There's no logs folder at {AppPaths.Logs}."; return; }
                Explorer.ShowFolder(AppPaths.Logs);
                _logsStatus.Text = "";
            }
            catch { _logsStatus.Text = "Windows couldn't open the logs folder."; }
        };
        Add(openLogs);
        Add(_logsStatus);
        var repairFiles = new Button { Content = "Repair game files" };
        repairFiles.Click += async (_, _) => await repair();
        Add(repairFiles);
        var installGame = new Button { Content = "Install FINAL FANTASY XI" };
        installGame.Click += async (_, _) => await install();
        Add(installGame);

        AddSection("News and region");
        var feed = new ComboBox
        {
            Header = "News region",
            ItemsSource = new[] { "Automatic (matches your install)", "North America", "Europe", "Japan" },
            SelectedIndex = Math.Max(0, Array.IndexOf(FeedRegions, settings.Current.FeedRegion?.Trim().ToLowerInvariant())),
        };
        feed.SelectionChanged += async (_, _) =>
        {
            if (feed.SelectedIndex < 0) return;
            settings.SaveChange(s => s.FeedRegion = FeedRegions[feed.SelectedIndex]);
            await reloadFeeds();
        };
        Add(feed);

        AddToggle("Show timestamps", settings.Current.ShowTimestamps, value => settings.SaveChange(s => s.ShowTimestamps = value));

        AddSection("Windower and Ashita");
        var setup = new Button { Content = "Windower and Ashita setup" };
        setup.Click += async (_, _) => await SetupDialog.ShowAsync(XamlRoot, settings);
        Add(setup);

        AddSection("App behaviour");
        var disconnectChoices = PolOptions.AutoDisconnectChoices;
        var autoDisconnect = new ComboBox
        {
            Header = "Auto-disconnect",
            ItemsSource = disconnectChoices.Select(minutes => minutes < 0 ? "Off" : $"{minutes} minutes").ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(disconnectChoices, PolOptions.AutoDisconnect(settings.Current))),
        };
        autoDisconnect.SelectionChanged += (_, _) =>
        {
            if (autoDisconnect.SelectedIndex < 0 || autoDisconnect.SelectedIndex >= disconnectChoices.Length) return;
            settings.SaveChange(s =>
            {
                s.AutoDisconnectMinutes = disconnectChoices[autoDisconnect.SelectedIndex];
                s.ChatLanguageFilter ??= PolOptions.ChatFilter(s);
            });
        };
        Add(autoDisconnect);
        AddText("After this time, the game disconnects automatically. The change applies to every profile immediately.");
        AddToggle("Chat language filter", PolOptions.ChatFilter(settings.Current), value => settings.SaveChange(s =>
        {
            s.ChatLanguageFilter = value;
            s.AutoDisconnectMinutes ??= PolOptions.AutoDisconnect(s);
        }));
        if (viewer is not null && FolderPins.Linked(viewer)) AddText(PolOptions.LinkedText);
        AddToggle("Close Provenance when the game exits", settings.Current.ExitAfterGameExits,
            value => settings.SaveChange(s => s.ExitAfterGameExits = value));
        AddToggle("Minimise to the tray", settings.Current.MinimizeToTray,
            value => settings.SaveChange(s => s.MinimizeToTray = value));
        AddToggle("Keep me logged in to PlayOnline in the tray when I close the window", settings.Current.KeepSignedInInTray,
            value => settings.SaveChange(s => s.KeepSignedInInTray = value));

        AddSection("About Provenance");
        var version = typeof(GeneralPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+')[0] ?? "dev";
        AddText($"Version {version}");
    }

    private void AddText(string text) => Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });

    private void AddSection(string text)
    {
        var section = new StackPanel { Spacing = 12 };
        section.Children.Add(new TextBlock
        {
            Text = text,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            Margin = new Thickness(0, 0, 0, 2),
        });
        _form.Children.Add(FluentSurface.Card(section));
        _section = section;
    }

    private void Add(UIElement element) => (_section ?? _form).Children.Add(element);

    private void AddFolder(string label, string? folder)
    {
        AddText($"{label}\n{folder ?? "Not found"}");
        if (folder is null || !Directory.Exists(folder)) return;
        var open = new Button { Content = $"Open {label}" };
        open.Click += (_, _) => Explorer.ShowFolder(folder);
        Add(open);
    }

    private void AddToggle(string label, bool initial, Action<bool> save)
    {
        var toggle = new ToggleSwitch
        {
            Header = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
            IsOn = initial,
        };
        toggle.Toggled += (_, _) => save(toggle.IsOn);
        Add(toggle);
    }
}

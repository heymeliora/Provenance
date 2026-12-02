using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Game.Ashita;
using Provenance.Common.Game.ThirdParty;
using Provenance.Common.Game.Windower;
using Provenance.Common.Security;
using Provenance.Common.Settings;
using Serilog;
using Windows.Storage.Pickers;

namespace Provenance.WinUI.Views.Dialogs;

internal static class SetupDialog
{
    internal static async Task<bool> ShowAsync(XamlRoot root, SettingsService settings)
    {
        var current = settings.Current;
        var found = await FindAsync();
        var platform = new ComboBox
        {
            Header = "Launch FINAL FANTASY XI through",
            ItemsSource = new[] { "Neither", "Windower 4", "Ashita v4" },
            SelectedIndex = current.ThirdPartyHookPlatform switch
            {
                ThirdPartyHook.Windower => 1,
                ThirdPartyHook.Ashita => 2,
                _ => 0,
            },
        };
        var windower = new TextBox { Header = "Windower folder", Text = FirstUsable(current.WindowerPath, found.Windower, WindowerProblem) };
        var ashita = new TextBox { Header = "Ashita folder", Text = FirstUsable(current.AshitaPath, found.Ashita, AshitaProblem) };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = "Provenance logs you in to PlayOnline. You can start the game through Windower or Ashita to use your existing setup.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(platform);
        panel.Children.Add(FolderField(windower, "Browse for Windower"));
        panel.Children.Add(FolderField(ashita, "Browse for Ashita"));
        panel.Children.Add(error);

        void Refresh()
        {
            windower.Visibility = platform.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            ashita.Visibility = platform.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            error.IsOpen = false;
        }

        platform.SelectionChanged += (_, _) => Refresh();
        Refresh();
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Windower and Ashita setup",
            Content = panel,
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var choice = platform.SelectedIndex switch
            {
                1 => ThirdPartyHook.Windower,
                2 => ThirdPartyHook.Ashita,
                _ => ThirdPartyHook.None,
            };
            var path = choice == ThirdPartyHook.Windower ? windower.Text.Trim() : ashita.Text.Trim();
            var problem = choice switch
            {
                ThirdPartyHook.Windower => WindowerProblem(path),
                ThirdPartyHook.Ashita => AshitaProblem(path),
                _ => null,
            };
            if (problem is null)
            {
                settings.SaveChange(s =>
                {
                    s.ThirdPartyHookPlatform = choice;
                    if (choice == ThirdPartyHook.Windower) s.WindowerPath = path;
                    else if (choice == ThirdPartyHook.Ashita) s.AshitaPath = path;
                    s.SetupPending = false;
                });
                problem = settings.SaveProblem;
            }
            args.Cancel = problem is not null;
            error.Message = problem ?? "";
            error.IsOpen = args.Cancel;
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static async Task<FoundHooks> FindAsync()
    {
        try { return await Task.Run(ThirdPartyHookFinder.Find); }
        catch (Exception ex)
        {
            Log.Warning(ex, "Looking for Windower and Ashita failed");
            return new([], []);
        }
    }

    private static string FirstUsable(string? configured, IReadOnlyList<string> found, Func<string?, string?> problem) =>
        problem(configured) is null ? configured ?? "" : found.FirstOrDefault(dir => problem(dir) is null) ?? "";

    private static string? WindowerProblem(string? directory) =>
        ThirdPartyHooks.Usable(directory) is not { } usable || !WindowerInstall.IsFolder(usable)
            ? ThirdPartyHooks.DriveProblem(directory) ?? WindowerInstall.NotFoundText
            : FolderPins.Linked(usable) ? WindowerInstall.LinkedText : null;

    private static string? AshitaProblem(string? directory) =>
        ThirdPartyHooks.Usable(directory) is { } usable && AshitaInstall.IsFolder(usable)
            ? null : ThirdPartyHooks.DriveProblem(directory) ?? AshitaInstall.NotFoundText;

    private static UIElement FolderField(TextBox input, string title)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(input);
        var browse = new Button { Content = "Browse…", VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);
        browse.Click += async (_, _) =>
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder, CommitButtonText = "Choose folder" };
            picker.FileTypeFilter.Add("*");
            if (App.ActiveWindow is { } owner)
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(owner));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null) input.Text = folder.Path;
        };
        AutomationProperties.SetName(browse, title);
        return new StackPanel { Spacing = 4, Children = { new TextBlock { Text = input.Header?.ToString() }, row } };
    }
}

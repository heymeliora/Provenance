using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Provenance.Common.Feeds;
using Provenance.Common.Settings;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Views.Dialogs;
using Windows.UI;

namespace Provenance.WinUI.Views.Main;

internal sealed class HomePage : UserControl
{
    private readonly SettingsService _settings;
    private readonly AccountsPage _accounts;
    private readonly Action<string> _navigate;
    private readonly Image _featureImage = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _featureTitle = new() { Text = "Loading PlayOnline news…", TextWrapping = TextWrapping.Wrap, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _featureDate = new() { Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };
    private readonly TextBlock _featureSummary = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 3 };
    private readonly Button _readFeature = new() { Content = "Read on PlayOnline", IsEnabled = false };
    private readonly Button _previousFeature = new() { Content = "‹", MinWidth = 36, IsEnabled = false };
    private readonly Button _nextFeature = new() { Content = "›", MinWidth = 36, IsEnabled = false };
    private readonly TextBlock _account = new() { TextWrapping = TextWrapping.Wrap, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _session = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _install = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _primary = new();
    private readonly Button _manage = new() { Content = "Manage accounts", MinHeight = 42 };
    private readonly Button _startAll = new() { Content = "Start all accounts", MinHeight = 42 };
    private readonly Button _repair = new() { Content = "Repair game files", MinHeight = 42 };
    private readonly Button _setup = new();
    private readonly TextBlock _worldSummary = new() { Text = "Checking server status…", TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
    private readonly Border _worldBadge = new()
    {
        Padding = new Thickness(10, 6, 10, 6),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        HorizontalAlignment = HorizontalAlignment.Left,
        Background = (Brush)Application.Current.Resources["ProvenanceAccentSoftBrush"],
        BorderBrush = (Brush)Application.Current.Resources["ProvenanceAccentBrush"],
    };
    private readonly TextBlock _worldDetails = new() { Text = "Current availability and player counts will appear here.", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _worldChecked = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListView _news = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, MaxHeight = 390 };
    private readonly PersonPicture _accountPicture = new() { Width = 48, Height = 48 };
    private readonly Image _crystal = new() { Width = 96, Height = 96, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ZoneSlideshow _featureSlideshow = new();
    private readonly Func<Task> _repairAction;
    private FeedItem[] _featuredItems = [];
    private int _featureIndex;
    private readonly InfoBar _newsEmpty = new()
    {
        Title = "Loading service announcements",
        Message = "PlayOnline service announcements will appear here shortly.",
        Severity = InfoBarSeverity.Informational,
        IsOpen = true,
        IsClosable = false,
    };
    private bool _installed;
    private bool _featureLoaded;
    private bool _announcementsLoaded;
    private bool _worldsLoaded;

    internal HomePage(SettingsService settings, AccountsPage accounts, Action<string> navigate, bool installed, Func<Task> repair)
    {
        _settings = settings;
        _accounts = accounts;
        _navigate = navigate;
        _installed = installed;
        _repairAction = repair;
        FluentSurface.Accent(_primary);
        FluentSurface.Accent(_readFeature);
        _news.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid ColumnSpacing="10" Padding="8,9">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="Auto" />
                        <ColumnDefinition Width="*" />
                        <ColumnDefinition Width="Auto" />
                    </Grid.ColumnDefinitions>
                    <Border Background="{StaticResource ProvenanceWarmAccentSoftBrush}"
                            BorderBrush="{StaticResource ProvenanceWarmAccentBrush}"
                            BorderThickness="1" CornerRadius="4" Padding="7,3" VerticalAlignment="Top">
                        <TextBlock Text="{Binding CategoryLabel}" FontSize="11" Foreground="{StaticResource ProvenanceWarmAccentBrush}" />
                    </Border>
                    <StackPanel Grid.Column="1" Spacing="3">
                        <TextBlock Text="{Binding Title}" TextWrapping="Wrap" MaxLines="2" />
                        <TextBlock Text="{Binding Summary}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextWrapping="Wrap" MaxLines="2" />
                    </StackPanel>
                    <TextBlock Grid.Column="2" Text="{Binding DateLabel}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" VerticalAlignment="Center" />
                </Grid>
            </DataTemplate>
            """);

        var feature = MakeHero();
        var newsCard = MakeNewsCard();
        var worldCard = MakeWorldCard();
        var accountCard = MakeAccountCard();
        var primaryRow = new Grid { ColumnSpacing = 16, RowSpacing = 16 };
        primaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        primaryRow.Children.Add(feature);
        Grid.SetColumn(accountCard, 1);
        primaryRow.Children.Add(accountCard);
        bool? wide = null;
        void SetLayout(double width)
        {
            var useColumns = width >= 960;
            if (wide == useColumns) return;
            wide = useColumns;
            primaryRow.ColumnDefinitions.Clear();
            primaryRow.RowDefinitions.Clear();
            if (useColumns)
            {
                primaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                primaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                Grid.SetColumn(feature, 0);
                Grid.SetRow(feature, 0);
                Grid.SetColumn(accountCard, 1);
                Grid.SetRow(accountCard, 0);
                _news.Height = 390;
            }
            else
            {
                primaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                primaryRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                primaryRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(feature, 0);
                Grid.SetRow(feature, 0);
                Grid.SetColumn(accountCard, 0);
                Grid.SetRow(accountCard, 1);
                _news.Height = 260;
            }
        }
        primaryRow.SizeChanged += (_, args) => SetLayout(args.NewSize.Width);
        SetLayout(ActualWidth);

        var secondaryRow = new Grid { ColumnSpacing = 16, RowSpacing = 16 };
        secondaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        secondaryRow.Children.Add(newsCard);
        Grid.SetColumn(worldCard, 1);
        secondaryRow.Children.Add(worldCard);
        bool? lowerWide = null;
        void SetSecondaryLayout(double width)
        {
            var useColumns = width >= 960;
            if (lowerWide == useColumns) return;
            lowerWide = useColumns;
            secondaryRow.ColumnDefinitions.Clear();
            secondaryRow.RowDefinitions.Clear();
            if (useColumns)
            {
                secondaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                secondaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                Grid.SetColumn(newsCard, 0);
                Grid.SetColumn(worldCard, 1);
                Grid.SetRow(newsCard, 0);
                Grid.SetRow(worldCard, 0);
            }
            else
            {
                secondaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                secondaryRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                secondaryRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(newsCard, 0);
                Grid.SetColumn(worldCard, 0);
                Grid.SetRow(newsCard, 0);
                Grid.SetRow(worldCard, 1);
            }
        }
        secondaryRow.SizeChanged += (_, args) => SetSecondaryLayout(args.NewSize.Width);
        SetSecondaryLayout(ActualWidth);

        var content = new StackPanel { Spacing = 16, Padding = new Thickness(20), MaxWidth = 1200, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(primaryRow);
        content.Children.Add(secondaryRow);
        Content = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        _primary.Click += async (_, _) =>
        {
            if (!_installed) _navigate("Setup");
            else if (_settings.Current.Profiles.Count == 0) _navigate("Accounts");
            else await _accounts.RunPrimaryActionAsync();
        };
        _setup.Click += (_, _) => _navigate("Setup");
        _startAll.Click += async (_, _) => await _accounts.RunMultiAccountAsync();
        _repair.Click += async (_, _) => await _repairAction();
        _previousFeature.Click += (_, _) => ShowFeature(_featureIndex - 1);
        _nextFeature.Click += (_, _) => ShowFeature(_featureIndex + 1);
        _readFeature.Click += (_, _) => OpenFeature();
        _featureImage.ImageFailed += (_, _) =>
        {
            _featureImage.Visibility = Visibility.Collapsed;
            _featureImage.Source = null;
            _featureSlideshow.StartCycling();
        };
        _featureSlideshow.Loaded += (_, _) => { if (_featureImage.Source is null) _featureSlideshow.StartCycling(); };
        _featureSlideshow.Unloaded += (_, _) => _featureSlideshow.StopCycling();
        _news.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is FeedItem item)
            {
                _navigate("News");
                // NewsPage keeps its own selection and offers the complete story view.
                NewsArticleRequested?.Invoke(item.Url);
            }
        };
        _accounts.StateChanged += RefreshAccount;
        _accounts.AccountsChanged += RefreshAccount;
        var logo = Path.Combine(AppContext.BaseDirectory, "Assets", "bg-logo.png");
        if (File.Exists(logo)) _crystal.Source = new BitmapImage(new Uri(logo));
        _accountPicture.DisplayName = _accounts.SelectedProfileName;
        RefreshAccount();
        RefreshInstallation();
    }

    internal event Action<string>? NewsArticleRequested;

    internal void SetInstalled(bool installed)
    {
        _installed = installed;
        RefreshInstallation();
    }

    internal void SetNews(IReadOnlyList<FeedItem> items)
    {
        _featureLoaded = true;
        _featuredItems = items.Take(6).ToArray();
        ShowFeature(0);
        if (_featuredItems.Length == 0)
        {
            _featureTitle.Text = "PlayOnline news is unavailable";
            _featureSummary.Text = "Check your connection, then open PlayOnline news to try again.";
            _featureDate.Text = "";
            _readFeature.IsEnabled = false;
            _previousFeature.IsEnabled = _nextFeature.IsEnabled = false;
        }
    }

    internal void SetAnnouncements(IReadOnlyList<FeedItem> items)
    {
        _announcementsLoaded = true;
        var updates = items.Take(6).ToArray();
        _news.ItemsSource = updates;
        _newsEmpty.IsOpen = updates.Length == 0;
        if (updates.Length == 0)
        {
            _newsEmpty.Title = "No current announcements";
            _newsEmpty.Message = "PlayOnline service announcements will appear here when posted.";
        }
    }

    internal void SetWorlds(IReadOnlyList<WorldStatus> items, bool stale, DateTime? checkedAt)
    {
        _worldsLoaded = true;
        if (items.Count == 0)
        {
            _worldSummary.Text = "World status unavailable";
            SetWorldBadge("warning");
            _worldDetails.Text = "Connect to the internet and refresh to check server availability.";
            _worldChecked.Text = "";
            return;
        }

        var (state, summary) = WorldsOverview.Of(items);
        _worldSummary.Text = summary;
        var stateBrush = state == "up" ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush";
        if (state == "down") stateBrush = "SystemFillColorCriticalBrush";
        _worldSummary.Foreground = Application.Current.Resources.TryGetValue(stateBrush, out var brush) ? brush as Brush : null;
        SetWorldBadge(stale ? "warning" : state);
        var known = stale ? Array.Empty<WorldStatus>() : items.Where(world => world.Online is not null).ToArray();
        _worldDetails.Text = known.Length == 0 ? "Player counts aren't available right now."
            : $"{known.Sum(world => world.Online!.Value).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} players online across {known.Length} worlds.";
        _worldChecked.Text = stale ? "Showing the last available status." : checkedAt is { } at
            ? $"Checked {at.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture)}"
            : "Status refreshed just now.";
    }

    internal void MarkInitialFeedsUnavailable()
    {
        if (!_featureLoaded)
        {
            _featureTitle.Text = "PlayOnline news is unavailable";
            _featureSummary.Text = "Check your connection and open PlayOnline news to try again.";
            _featureDate.Text = "";
            _featureImage.Visibility = Visibility.Collapsed;
        }
        if (!_announcementsLoaded)
        {
            _newsEmpty.Title = "Announcements are unavailable";
            _newsEmpty.Message = "Check your connection and refresh PlayOnline service announcements.";
            _newsEmpty.IsOpen = true;
        }
        if (!_worldsLoaded)
        {
            _worldSummary.Text = "World status unavailable";
            SetWorldBadge("warning");
            _worldDetails.Text = "Connect to the internet and refresh to check server availability.";
            _worldChecked.Text = "";
        }
    }

    private Border MakeHero()
    {
        var imageStage = new Grid
        {
            Height = 190,
            RequestedTheme = ElementTheme.Dark,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(255, 16, 85, 105), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(255, 30, 42, 59), Offset = 0.56 },
                    new GradientStop { Color = Color.FromArgb(255, 54, 35, 67), Offset = 1 },
                },
            },
        };
        _featureImage.Visibility = Visibility.Collapsed;
        imageStage.Children.Add(_featureSlideshow);
        imageStage.Children.Add(_featureImage);
        imageStage.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops = { new GradientStop { Color = Color.FromArgb(0, 5, 10, 15), Offset = 0 }, new GradientStop { Color = Color.FromArgb(90, 5, 10, 15), Offset = 1 } },
            },
        });
        var featuredLabel = new Border
        {
            Background = (Brush)Application.Current.Resources["ProvenanceAccentSoftBrush"],
            BorderBrush = (Brush)Application.Current.Resources["ProvenanceAccentBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(9, 4, 9, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(14),
            Child = new TextBlock { Text = "FEATURED PLAYONLINE UPDATE", FontSize = 11, CharacterSpacing = 80 },
        };
        imageStage.Children.Add(featuredLabel);

        var story = new StackPanel { Spacing = 8, Padding = new Thickness(20) };
        var storyMeta = new Grid { ColumnSpacing = 8 };
        storyMeta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        storyMeta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        storyMeta.Children.Add(Subtitle("Latest from PlayOnline"));
        var allNews = new Button { Content = "All news" };
        allNews.Click += (_, _) => _navigate("News");
        Grid.SetColumn(allNews, 1);
        storyMeta.Children.Add(allNews);
        story.Children.Add(storyMeta);
        story.Children.Add(_featureTitle);
        story.Children.Add(_featureDate);
        story.Children.Add(_featureSummary);
        var storyActions = new Grid { ColumnSpacing = 8 };
        storyActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        storyActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        storyActions.Children.Add(_readFeature);
        var carousel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_previousFeature, "Previous PlayOnline article");
        AutomationProperties.SetName(_nextFeature, "Next PlayOnline article");
        carousel.Children.Add(_previousFeature);
        carousel.Children.Add(_nextFeature);
        Grid.SetColumn(carousel, 1);
        storyActions.Children.Add(carousel);
        story.Children.Add(storyActions);

        var heroContent = new StackPanel { Spacing = 0 };
        heroContent.Children.Add(imageStage);
        heroContent.Children.Add(story);
        return FluentSurface.Card(heroContent, new Thickness(0));
    }

    private void ShowFeature(int index)
    {
        if (_featuredItems.Length == 0) return;
        _featureIndex = (index % _featuredItems.Length + _featuredItems.Length) % _featuredItems.Length;
        var item = _featuredItems[_featureIndex];
        _featureTitle.Text = item.Title;
        _featureDate.Text = item.Date is { } date ? "Posted " + date.ToLocalTime().ToString("d MMM yyyy, H:mm", System.Globalization.CultureInfo.CurrentCulture) : "";
        _featureSummary.Text = item.Summary;
        _featureImage.Visibility = Visibility.Collapsed;
        _featureImage.Source = null;
        if (Uri.TryCreate(item.ImageUrl, UriKind.Absolute, out var imageUri)
            && imageUri.Scheme is "https" or "http")
        {
            _featureImage.Source = new BitmapImage(imageUri);
            _featureImage.Visibility = Visibility.Visible;
            _featureSlideshow.StopCycling();
        }
        else _featureSlideshow.StartCycling();
        _readFeature.IsEnabled = Uri.TryCreate(item.Url, UriKind.Absolute, out var articleUri) && articleUri.Scheme is "https" or "http";
        _previousFeature.IsEnabled = _nextFeature.IsEnabled = _featuredItems.Length > 1;
    }

    private void OpenFeature()
    {
        if (_featuredItems.Length == 0) return;
        var item = _featuredItems[_featureIndex];
        _navigate("News");
        NewsArticleRequested?.Invoke(item.Url);
    }

    private Border MakeNewsCard()
    {
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Subtitle("Service announcements"));
        var all = new Button { Content = "All updates" };
        AutomationProperties.SetName(all, "View all PlayOnline service announcements");
        all.Click += (_, _) => _navigate("Status");
        Grid.SetColumn(all, 1);
        header.Children.Add(all);
        var list = new Grid();
        list.Children.Add(_news);
        list.Children.Add(_newsEmpty);
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(header);
        panel.Children.Add(list);
        return FluentSurface.Card(panel);
    }

    private Border MakeWorldCard()
    {
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Subtitle("World status"));
        var view = new Button { Content = "All worlds" };
        AutomationProperties.SetName(view, "View all world statuses");
        view.Click += (_, _) => _navigate("Worlds");
        Grid.SetColumn(view, 1);
        header.Children.Add(view);
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(header);
        _worldBadge.Child = _worldSummary;
        content.Children.Add(_worldBadge);
        content.Children.Add(_worldDetails);
        content.Children.Add(_worldChecked);
        return FluentSurface.Card(content);
    }

    private Border MakeAccountCard()
    {
        _primary.MinHeight = 44;
        _primary.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(_primary, "Log in to PlayOnline or launch FINAL FANTASY XI");
        AutomationProperties.SetName(_manage, "Manage PlayOnline accounts");
        var accountHeading = new Grid { ColumnSpacing = 10 };
        accountHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        accountHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        accountHeading.Children.Add(_accountPicture);
        var identity = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        identity.Children.Add(new TextBlock { Text = "PLAYONLINE ACCOUNT", FontSize = 11, CharacterSpacing = 70, Foreground = (Brush)Application.Current.Resources["ProvenanceAccentBrush"] });
        identity.Children.Add(_account);
        Grid.SetColumn(identity, 1);
        accountHeading.Children.Add(identity);

        _setup.Content = "Installation and setup";
        _setup.HorizontalAlignment = HorizontalAlignment.Stretch;
        _manage.HorizontalAlignment = HorizontalAlignment.Stretch;
        _startAll.HorizontalAlignment = HorizontalAlignment.Stretch;
        _repair.HorizontalAlignment = HorizontalAlignment.Stretch;
        _setup.Click += (_, _) => _navigate("Setup");
        _manage.Click += (_, _) => _navigate("Accounts");
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(_crystal);
        content.Children.Add(Subtitle("PlayOnline"));
        content.Children.Add(accountHeading);
        content.Children.Add(_session);
        content.Children.Add(_install);
        content.Children.Add(_primary);
        content.Children.Add(_startAll);
        content.Children.Add(_repair);
        content.Children.Add(_manage);
        content.Children.Add(_setup);
        return FluentSurface.Card(content);
    }

    private void RefreshAccount()
    {
        var hasAccount = _settings.Current.Profiles.Count > 0;
        _account.Text = hasAccount ? _accounts.SelectedProfileName : "No account saved yet";
        _accountPicture.DisplayName = _accounts.SelectedProfileName;
        _accountPicture.Visibility = hasAccount ? Visibility.Visible : Visibility.Collapsed;
        _session.Text = _accounts.GameRunning ? "FINAL FANTASY XI is running"
            : _accounts.IsLoggingIn ? "Connecting to PlayOnline…"
            : _accounts.IsLoggedIn ? "Logged in to PlayOnline"
            : hasAccount ? "Ready to connect" : "Add a PlayOnline account to get started.";
        _primary.Content = !_installed ? "Install FINAL FANTASY XI"
            : hasAccount ? _accounts.PrimaryActionText : "Add PlayOnline account";
        _primary.IsEnabled = !_installed || !hasAccount || _accounts.CanRunPrimaryAction;
        _manage.Visibility = hasAccount || !_installed ? Visibility.Visible : Visibility.Collapsed;
        _startAll.Visibility = _settings.Current.Profiles.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _startAll.IsEnabled = _accounts.CanStartAllAccounts;
        _repair.Visibility = _installed ? Visibility.Visible : Visibility.Collapsed;
        _repair.IsEnabled = _accounts.CanRepair;
        _setup.Content = _installed ? (_settings.Current.SetupPending ? "Finish first-run setup" : "Launcher setup") : "Install FINAL FANTASY XI";
        _setup.Visibility = !_installed || _settings.Current.SetupPending ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetWorldBadge(string state)
    {
        var (background, border, foreground) = state switch
        {
            "up" => ("ProvenanceAccentSoftBrush", "ProvenanceAccentBrush", "SystemFillColorSuccessBrush"),
            "down" => ("SystemFillColorCriticalBackgroundBrush", "SystemFillColorCriticalBrush", "SystemFillColorCriticalBrush"),
            _ => ("SystemFillColorCautionBackgroundBrush", "SystemFillColorCautionBrush", "SystemFillColorCautionBrush"),
        };
        _worldBadge.Background = Application.Current.Resources[background] as Brush;
        _worldBadge.BorderBrush = Application.Current.Resources[border] as Brush;
        _worldSummary.Foreground = Application.Current.Resources[foreground] as Brush;
    }

    private void RefreshInstallation()
    {
        _install.Text = _installed ? "FINAL FANTASY XI is installed on this PC."
            : "Set up a new installation or locate your existing game folders.";
        RefreshAccount();
    }

    private static TextBlock Subtitle(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
        VerticalAlignment = VerticalAlignment.Center,
    };
}

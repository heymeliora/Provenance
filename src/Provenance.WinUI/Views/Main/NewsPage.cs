using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Provenance.Common.Feeds;
using Provenance.WinUI.Controls;
using Provenance.WinUI.Services;

namespace Provenance.WinUI.Views.Main;

internal sealed class NewsPage : UserControl
{
    private readonly ListView _articles = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly Image _image = new() { Height = 300, Stretch = Stretch.UniformToFill };
    private readonly Border _imageFrame;
    private readonly TextBlock _title = new() { Style = (Style)Application.Current.Resources["TitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _date = new() { Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 16, LineHeight = 24 };
    private readonly Button _read = new() { Content = "Read on PlayOnline" };
    private readonly InfoBar _empty = new()
    {
        Title = "Loading PlayOnline news",
        Message = "The latest announcements will appear here shortly.",
        Severity = InfoBarSeverity.Informational,
        IsOpen = true,
        IsClosable = false,
    };
    private readonly AppBarButton _previous = new() { Label = "Previous", Icon = new SymbolIcon(Symbol.Previous) };
    private readonly AppBarButton _next = new() { Label = "Next", Icon = new SymbolIcon(Symbol.Next) };
    private readonly Button _refresh = new() { Content = "Refresh" };
    private readonly DispatcherTimer _slideTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private FeedItem[] _items = [];
    private bool _active;
    private bool _held;
    private bool? _wide;

    internal event Action? RefreshRequested;

    internal NewsPage()
    {
        FluentSurface.Accent(_read);
        _articles.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <StackPanel Spacing="4" Padding="8,6">
                    <TextBlock Text="{Binding Title}" TextWrapping="Wrap" MaxLines="2" />
                    <TextBlock Text="{Binding DateLabel}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" />
                </StackPanel>
            </DataTemplate>
            """);

        var listHeader = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        listHeader.Children.Add(new TextBlock
        {
            Text = "Latest news",
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(_refresh, 1);
        listHeader.Children.Add(_refresh);
        var listPanel = new StackPanel { Spacing = 10 };
        listPanel.Children.Add(listHeader);
        listPanel.Children.Add(_articles);
        listPanel.Children.Add(_empty);
        var listCard = FluentSurface.Card(listPanel);

        _imageFrame = new Border
        {
            Height = 300,
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            CornerRadius = new CornerRadius(6),
            Child = _image,
        };
        var detailPanel = new StackPanel { Spacing = 14, Padding = new Thickness(20) };
        detailPanel.Children.Add(_imageFrame);
        detailPanel.Children.Add(_title);
        detailPanel.Children.Add(_date);
        detailPanel.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
        });
        detailPanel.Children.Add(_summary);
        detailPanel.Children.Add(_read);
        var commandBar = new CommandBar { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, IsOpen = true };
        commandBar.PrimaryCommands.Add(_previous);
        commandBar.PrimaryCommands.Add(_next);
        var detailContent = new Grid();
        detailContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        detailContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailContent.Children.Add(new ScrollViewer
        {
            Content = detailPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        Grid.SetRow(commandBar, 1);
        detailContent.Children.Add(commandBar);
        var detailCard = FluentSurface.Card(detailContent, new Thickness(0));

        var layout = new Grid { ColumnSpacing = 16, RowSpacing = 16, Padding = new Thickness(8) };
        layout.Children.Add(listCard);
        Grid.SetColumn(detailCard, 1);
        layout.Children.Add(detailCard);
        void SetLayout(double width)
        {
            var wide = width >= 900;
            if (_wide == wide) return;
            _wide = wide;
            layout.ColumnDefinitions.Clear();
            layout.RowDefinitions.Clear();
            if (wide)
            {
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(310) });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                _articles.Height = double.NaN;
                _articles.MaxHeight = 620;
                Grid.SetColumn(listCard, 0);
                Grid.SetRow(listCard, 0);
                Grid.SetColumn(detailCard, 1);
                Grid.SetRow(detailCard, 0);
            }
            else
            {
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                _articles.Height = 210;
                _articles.MaxHeight = 260;
                Grid.SetColumn(listCard, 0);
                Grid.SetRow(listCard, 0);
                Grid.SetColumn(detailCard, 0);
                Grid.SetRow(detailCard, 1);
            }
        }
        layout.SizeChanged += (_, args) => SetLayout(args.NewSize.Width);
        SetLayout(ActualWidth);
        Content = layout;

        _articles.SelectionChanged += (_, _) => ShowSelected();
        _image.ImageFailed += (_, _) =>
        {
            if (_articles.SelectedIndex >= 0 && _articles.SelectedIndex < _items.Length)
            {
                var index = _articles.SelectedIndex;
                _items[index] = _items[index] with { ImageUrl = null };
                _articles.ItemsSource = _items;
                _articles.SelectedIndex = index;
            }
            _image.Source = null;
            _image.Visibility = Visibility.Collapsed;
            _imageFrame.Visibility = Visibility.Collapsed;
        };
        _read.Click += (_, _) => OpenSelectedArticle();
        _previous.Click += (_, _) => Select(_articles.SelectedIndex - 1);
        _next.Click += (_, _) => Select(_articles.SelectedIndex + 1);
        _refresh.Click += (_, _) => RefreshRequested?.Invoke();
        _slideTimer.Tick += (_, _) => Select(_articles.SelectedIndex + 1 >= _items.Length ? 0 : _articles.SelectedIndex + 1);
        PointerEntered += (_, _) => { _held = true; RefreshSlideTimer(); };
        PointerExited += (_, _) => { _held = false; RefreshSlideTimer(); };
        GotFocus += (_, _) => RefreshSlideTimer();
        LostFocus += (_, _) => DispatcherQueue.TryEnqueue(RefreshSlideTimer);
        ShowSelected();
    }

    internal void SetActive(bool active)
    {
        _active = active;
        RefreshSlideTimer();
    }

    internal void SetItems(IReadOnlyList<FeedItem> items)
    {
        var selectedUrl = (_articles.SelectedItem as FeedItem)?.Url;
        _items = items.ToArray();
        _articles.ItemsSource = _items;
        var selectedIndex = selectedUrl is null ? -1 : Array.FindIndex(_items, item => item.Url == selectedUrl);
        _articles.SelectedIndex = _items.Length == 0 ? -1 : selectedIndex >= 0 ? selectedIndex : 0;
        if (_items.Length == 0)
        {
            _empty.Title = "News is unavailable";
            _empty.Message = "PlayOnline news could not be loaded. Check your connection and refresh the feed.";
        }
        _empty.IsOpen = _items.Length == 0;
        ShowSelected();
    }

    internal void SelectArticle(string url)
    {
        var index = Array.FindIndex(_items, item => string.Equals(item.Url, url, StringComparison.Ordinal));
        if (index >= 0) Select(index);
    }

    internal void SetUnavailableIfEmpty()
    {
        if (_items.Length > 0) return;
        _empty.Title = "News is unavailable";
        _empty.Message = "PlayOnline news could not be loaded. Check your connection and refresh.";
        _empty.IsOpen = true;
    }

    private void Select(int index)
    {
        if (_items.Length == 0) return;
        _articles.SelectedIndex = ((index % _items.Length) + _items.Length) % _items.Length;
        _articles.ScrollIntoView(_articles.SelectedItem);
    }

    private void OpenSelectedArticle()
    {
        if (_articles.SelectedItem is FeedItem article) OpenArticle(article);
    }

    private static void OpenArticle(FeedItem article)
    {
        if (Uri.TryCreate(article.Url, UriKind.Absolute, out var link)
            && (link.Scheme == Uri.UriSchemeHttps || link.Scheme == Uri.UriSchemeHttp)) Explorer.OpenLink(link);
    }

    private void ShowSelected()
    {
        var item = _articles.SelectedItem as FeedItem;
        if (item?.ImageUrl is { Length: > 0 } source && Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            _image.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(uri);
        }
        else _image.Source = null;
        _image.Visibility = _image.Source is null ? Visibility.Collapsed : Visibility.Visible;
        _imageFrame.Visibility = _image.Visibility;
        _title.Text = item?.Title ?? "Select an article";
        _date.Text = item is null ? "" : string.Join("  ·  ", new[] { item.CategoryLabel, item.DateLabel }.Where(text => !string.IsNullOrWhiteSpace(text)));
        _summary.Text = item?.Summary ?? "Choose a story from the list to read its summary and open it on PlayOnline.";
        _empty.IsOpen = _items.Length == 0;
        _articles.IsEnabled = _items.Length > 0;
        _refresh.IsEnabled = true;
        _read.IsEnabled = item is not null;
        _previous.IsEnabled = _items.Length > 1;
        _next.IsEnabled = _items.Length > 1;
        RefreshSlideTimer();
    }

    private void RefreshSlideTimer()
    {
        _slideTimer.Stop();
        if (_active && !_held && _items.Length > 1 && !ContainsFocus(this)) _slideTimer.Start();
    }

    private bool ContainsFocus(DependencyObject root)
    {
        var current = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (current is not null)
        {
            if (ReferenceEquals(current, root)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }
}

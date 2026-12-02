using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Provenance.Wpf.Controls;

public class TitleBar : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(TitleBar), new PropertyMetadata(null, (d, e) => ((TitleBar)d).ShowTitle((string?)e.NewValue)));

    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    private object? _titleContent;

    public TitleBar() => Loaded += OnLoaded;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not { } window) return;
        if (ReadLocalValue(TitleProperty) == DependencyProperty.UnsetValue)
            SetBinding(TitleProperty, new Binding(nameof(Window.Title)) { Source = window });
        else ShowTitle(Title);
    }

    private void ShowTitle(string? title)
    {
        if (Content is null || ReferenceEquals(Content, _titleContent))
        {
            Content = title;
            _titleContent = Content;
        }
        if (Window.GetWindow(this) is { } window && !string.IsNullOrEmpty(title)) window.Title = title;
    }
}

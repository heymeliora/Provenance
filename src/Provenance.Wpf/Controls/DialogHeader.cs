using System.Windows;
using System.Windows.Controls;

namespace Provenance.Wpf.Controls;

public class DialogHeader : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(DialogHeader), new PropertyMetadata(null, (d, e) => ((DialogHeader)d).Content = e.NewValue));

    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Provenance.Wpf.ViewModels.Main;

namespace Provenance.Wpf.Views.Main;

public partial class NewsCard : UserControl
{
    public NewsCard()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnNewsHover(object sender, MouseEventArgs e) => Vm?.News.HoldSlides(true);

    private void OnNewsLeave(object sender, MouseEventArgs e)
    {
        if (sender is UIElement { IsKeyboardFocusWithin: true }) return;
        Vm?.News.HoldSlides(false);
    }

    private void OnNewsFocus(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is UIElement card) Vm?.News.HoldSlides(card.IsKeyboardFocusWithin || card.IsMouseOver);
    }

    private void OnBannerFailed(object? sender, ExceptionRoutedEventArgs e) => Vm?.News.BannerFailed();

}

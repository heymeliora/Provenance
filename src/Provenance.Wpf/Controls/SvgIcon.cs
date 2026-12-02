using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using Provenance.Wpf.Services;

namespace Provenance.Wpf.Controls;

public sealed class SvgIcon : Grid
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(SvgIcon), new PropertyMetadata("", (d, _) => ((SvgIcon)d).Refresh()));

    public static readonly DependencyProperty IconFileProperty = DependencyProperty.Register(
        nameof(IconFile), typeof(string), typeof(SvgIcon), new PropertyMetadata("", (d, _) => ((SvgIcon)d).Refresh()));

    public static readonly DependencyProperty FlatProperty = DependencyProperty.Register(
        nameof(Flat), typeof(bool), typeof(SvgIcon), new PropertyMetadata(false, (d, _) => ((SvgIcon)d).Refresh()));

    public static readonly DependencyProperty FilledProperty = DependencyProperty.Register(
        nameof(Filled), typeof(bool), typeof(SvgIcon), new PropertyMetadata(false, (d, _) => ((SvgIcon)d).Refresh()));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(SvgIcon),
        new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits, (d, _) => ((SvgIcon)d).Refresh()));

    private readonly Image _assetIcon = new() { Stretch = Stretch.Uniform };

    public ImageSource? Source => _assetIcon.Source;

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public string IconFile
    {
        get => (string)GetValue(IconFileProperty);
        set => SetValue(IconFileProperty, value);
    }

    public bool Flat
    {
        get => (bool)GetValue(FlatProperty);
        set => SetValue(FlatProperty, value);
    }

    public bool Filled
    {
        get => (bool)GetValue(FilledProperty);
        set => SetValue(FilledProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    static SvgIcon()
    {
        WidthProperty.OverrideMetadata(typeof(SvgIcon), new FrameworkPropertyMetadata(20.0));
        HeightProperty.OverrideMetadata(typeof(SvgIcon), new FrameworkPropertyMetadata(20.0));
        VerticalAlignmentProperty.OverrideMetadata(typeof(SvgIcon), new FrameworkPropertyMetadata(VerticalAlignment.Center));
    }

    public SvgIcon()
    {
        Children.Add(_assetIcon);
        _assetIcon.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,
                              new Binding { Path = new PropertyPath("(AutomationProperties.Name)"), Source = this });
    }

    private void Refresh()
    {
        if (IconFile.Length > 0)
        {
            var colour = Foreground as SolidColorBrush;
            _assetIcon.Source = SvgIcons.TintedFile(IconFile, colour?.Color ?? Colors.Black);
            _assetIcon.Opacity = colour?.Opacity ?? 1;
            return;
        }

        if (Flat)
        {
            var tint = Foreground as SolidColorBrush;
            _assetIcon.Source = Glyph.Length == 0 ? null : SvgIcons.Tinted(Glyph, tint?.Color ?? Colors.Black, Filled);
            _assetIcon.Opacity = tint?.Opacity ?? 1;
        }
        else
        {
            _assetIcon.Source = Glyph.Length == 0 ? null : SvgIcons.Glyph(Glyph, IconState.Idle);
            _assetIcon.Opacity = 1;
        }
    }
}

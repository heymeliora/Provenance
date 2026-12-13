using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Provenance.WinUI.Controls;

internal static class FluentSurface
{
    internal static Button Accent(Button button)
    {
        var resources = Application.Current.Resources;
        if (resources.TryGetValue("AccentButtonStyle", out var value) && value is Style style)
            button.Style = style;
        return button;
    }

    internal static Border Card(UIElement content, Thickness? padding = null)
    {
        var resources = Application.Current.Resources;
        var background = GetBrush(resources, "ProvenanceCardBrush")
                         ?? GetBrush(resources, "CardBackgroundFillColorDefaultBrush");
        var stroke = GetBrush(resources, "ProvenanceBorderBrush")
                     ?? GetBrush(resources, "CardStrokeColorDefaultBrush");
        return new Border
        {
            Background = background,
            BorderBrush = stroke,
            BorderThickness = stroke is null ? new Thickness(0) : new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = padding ?? new Thickness(16),
            Child = content,
        };
    }

    private static Brush? GetBrush(ResourceDictionary resources, string key) =>
        resources.TryGetValue(key, out var value) ? value as Brush : null;
}

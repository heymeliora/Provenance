using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Provenance.Common.Game.ThirdParty;
using Provenance.WinUI.Services;
using Serilog;

namespace Provenance.WinUI.Views.Dialogs;

internal static class ReadmeDialog
{
    internal static async Task ShowAsync(XamlRoot root, string title, string text, bool markdown)
    {
        var content = new StackPanel { Spacing = 8 };
        var viewer = new ScrollViewer
        {
            Content = content,
            MaxHeight = 620,
            MaxWidth = 760,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        if (!markdown)
            content.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        else
        {
            try
            {
                var doc = await Task.Run(() => Markdown.Parse(text));
                foreach (var block in doc.Blocks) AddBlock(content, block);
                if (doc.Truncated)
                    content.Children.Add(new TextBlock { Text = "The rest of this file was left out.", FontStyle = Windows.UI.Text.FontStyle.Italic });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Couldn't render add-on documentation as Markdown");
                content.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            }
        }

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = viewer,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        await dialog.ShowAsync();
    }

    private static void AddBlock(Panel panel, MdBlock block)
    {
        switch (block)
        {
            case MdHeading heading:
                panel.Children.Add(InlineText(heading.Text, FontSize(heading.Level), true));
                break;
            case MdParagraph paragraph:
                panel.Children.Add(InlineText(paragraph.Text, 14));
                break;
            case MdCode code:
                panel.Children.Add(new TextBox
                {
                    Text = code.Text,
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.NoWrap,
                    MaxHeight = 260,
                    FontFamily = new FontFamily("Consolas"),
                });
                break;
            case MdList list:
                var items = new StackPanel { Spacing = 4, Margin = new Thickness(18, 0, 0, 0) };
                int number = list.Start ?? 1;
                foreach (var item in list.Items)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    row.Children.Add(new TextBlock { Text = list.Start is null ? "•" : $"{number++}.", MinWidth = 24 });
                    var body = new StackPanel { Spacing = 4 };
                    foreach (var child in item) AddBlock(body, child);
                    row.Children.Add(body);
                    items.Children.Add(row);
                }
                panel.Children.Add(items);
                break;
            case MdQuote quote:
                var quotationContent = new StackPanel { Spacing = 4 };
                foreach (var child in quote.Blocks) AddBlock(quotationContent, child);
                panel.Children.Add(new Border { Padding = new Thickness(12, 4, 4, 4), BorderThickness = new Thickness(2, 0, 0, 0), Child = quotationContent });
                break;
            case MdTable table:
                panel.Children.Add(BuildTable(table));
                break;
            case MdRule:
                break;
        }
    }

    private static Grid BuildTable(MdTable table)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 4 };
        int columns = table.Header.Count;
        for (int c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rows = new[] { table.Header }.Concat(table.Rows).ToArray();
        for (int r = 0; r < rows.Length; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < columns; c++)
            {
                var cell = InlineText(rows[r][c], 13, r == 0);
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }

    private static RichTextBlock InlineText(IReadOnlyList<MdInline> inlines, double size, bool bold = false)
    {
        var block = new RichTextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap };
        var paragraph = new Paragraph { FontWeight = new Windows.UI.Text.FontWeight { Weight = (ushort)(bold ? 600 : 400) } };
        foreach (var inline in inlines) paragraph.Inlines.Add(BuildInline(inline));
        block.Blocks.Add(paragraph);
        return block;
    }

    private static Inline BuildInline(MdInline inline) => inline switch
    {
        MdText text => new Run { Text = text.Text },
        MdCodeSpan code => new Run { Text = code.Text, FontFamily = new FontFamily("Consolas") },
        MdStyle style when style.Bold => Wrap(style.Inner, bold: true),
        MdStyle style => Wrap(style.Inner, bold: false),
        MdLink link => Link(link),
        MdBreak => new LineBreak(),
        _ => new Run(),
    };

    private static Hyperlink Link(MdLink link)
    {
        var result = new Hyperlink();
        foreach (var child in link.Inner) result.Inlines.Add(BuildInline(child));
        result.Click += (_, _) =>
        {
            if (!link.Web.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && !link.Web.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) return;
            try { Explorer.OpenLink(link.Web); }
            catch (Exception ex) { Log.Warning(ex, "Couldn't open a link from add-on documentation"); }
        };
        return result;
    }

    private static Span Wrap(IReadOnlyList<MdInline> children, bool bold)
    {
        Span span = bold ? new Bold() : new Italic();
        foreach (var child in children) span.Inlines.Add(BuildInline(child));
        return span;
    }

    private static double FontSize(int level) => level switch { 1 => 26, 2 => 22, 3 => 19, 4 => 17, _ => 15 };
}

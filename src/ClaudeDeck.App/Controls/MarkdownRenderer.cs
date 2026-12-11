using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace ClaudeDeck.App.Controls;

/// <summary>
/// Draws the blocks <see cref="Markdown"/> parses. Every string goes into a Run or a TextBlock's
/// Text, so what a transcript contains is shown and never run. The text-bearing TextBlocks are
/// added to <c>units</c> in the order <see cref="Markdown.Units"/> lists them, which is how a
/// find match is mapped onto them.
/// </summary>
internal static class MarkdownRenderer
{
    public static StackPanel Render(IReadOnlyList<MdBlock> blocks, List<TextBlock> units, double spacing = 8)
    {
        var stack = new StackPanel { Spacing = spacing };
        foreach (var block in blocks)
        {
            UIElement element = block switch
            {
                MdHeading heading => Heading(heading, units),
                MdParagraph paragraph => Text(paragraph.Spans, "DeckBodyStyle", units),
                MdCode code => Code(code, units),
                MdQuote quote => Quote(quote, units),
                MdList list => Bullets(list, units),
                MdTable table => Table(table, units),
                _ => Rule(),
            };
            stack.Children.Add(element);
        }
        return stack;
    }

    /// <summary>A TextBlock of the spans, selectable and wrapping, added to <paramref name="units"/>.</summary>
    public static TextBlock Text(IReadOnlyList<MdSpan> spans, string style, List<TextBlock> units, double? size = null)
    {
        var text = new TextBlock { Style = Ui.Style(style), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        if (size is { } s) text.FontSize = s;
        foreach (var span in spans) text.Inlines.Add(Inline(span));
        units.Add(text);
        return text;
    }

    private static Inline Inline(MdSpan span)
    {
        var run = new Run { Text = span.Text };
        if (span.Code)
        {
            run.FontFamily = (FontFamily)Application.Current.Resources["DeckCodeFontFamily"];
            run.FontSize = 13;
        }
        if (span.Bold) run.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        if (span.Italic) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
        if (span.Strike) run.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        // A link from a transcript is someone else's text: only web addresses are offered.
        if (span.Href is { } href && Uri.TryCreate(href, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            var link = new Hyperlink { NavigateUri = uri };
            link.Inlines.Add(run);
            return link;
        }
        return run;
    }

    private static TextBlock Heading(MdHeading heading, List<TextBlock> units)
    {
        var text = Text(heading.Spans, heading.Level == 1 ? "DeckPageTitleStyle" : heading.Level == 2 ? "DeckSectionTitleStyle" : "DeckBodyStrongStyle", units);
        text.Margin = new Thickness(0, 4, 0, 0);
        AutomationProperties.SetHeadingLevel(text, heading.Level == 1 ?Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3 : Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level4);
        return text;
    }

    private static Border Rule() => new() { Height = 1, Margin = new Thickness(0, 4, 0, 4), Background = Themes.Brush("DeckBorderSubtleBrush") };

    private static CornerRadius CardRadius => (CornerRadius)Application.Current.Resources["DeckCardRadius"];

    /// <summary>A framed code block: its language, a Copy button, and the code in the code font, scrolling sideways when a line is long.</summary>
    private static Border Code(MdCode code, List<TextBlock> units)
    {
        var text = new TextBlock { Style = Ui.Style("DeckCodeStyle"), Text = code.Text, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.NoWrap };
        units.Add(text);
        var language = Ui.Text(code.Language ?? "", "DeckCaptionStyle", wrap: false);
        language.VerticalAlignment = VerticalAlignment.Center;
        language.Margin = new Thickness(12, 0, 0, 0);
        var copy = new Button
        {
            Content = "Copy", Padding = new Thickness(8, 1, 8, 1), MinHeight = 24, FontSize = 12, Margin = new Thickness(0, 4, 6, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Foreground = Themes.Brush("DeckTextSecondaryBrush"),
        };
        AutomationProperties.SetName(copy, "Copy code");
        ToolTipService.SetToolTip(copy, "Copy this code");
        copy.Click += async (_, _) =>
        {
            Deck.Copy(code.Text);
            copy.Content = "Copied";
            await Task.Delay(1500);
            copy.Content = "Copy";
        };
        var top = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        top.Children.Add(language);
        Grid.SetColumn(copy, 1);
        top.Children.Add(copy);
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled,
            Padding = new Thickness(12, 2, 12, 12), Content = text, IsTabStop = false,
        };
        var stack = new StackPanel { Children = { top, scroll } };
        return new Border
        {
            Child = stack, Background = Themes.Brush("DeckSurfaceSunkBrush"), BorderBrush = Themes.Brush("DeckBorderSubtleBrush"),
            BorderThickness = new Thickness(1), CornerRadius = CardRadius,
        };
    }

    private static Border Quote(MdQuote quote, List<TextBlock> units) => new()
    {
        Child = Render(quote.Blocks, units, 6), BorderBrush = Themes.Brush("DeckBorderStrongBrush"),
        BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0),
    };

    private static StackPanel Bullets(MdList list, List<TextBlock> units)
    {
        var stack = new StackPanel { Spacing = 4 };
        for (var i = 0; i < list.Items.Count; i++)
        {
            var item = list.Items[i];
            FrameworkElement marker;
            if (item.Checked is { } done)
            {
                // A task item: a checkbox glyph (checked or empty).
                marker = new FontIcon { Glyph = done ? "\uE73A" : "\uE739", FontSize = 14, Foreground = Themes.Brush("DeckTextSecondaryBrush"), MinWidth = 22, Margin = new Thickness(0, 3, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            }
            else
            {
                marker = new TextBlock
                {
                    Text = list.Ordered ? $"{list.Start + i}." : "\u2022", Style = Ui.Style("DeckBodyStyle"), Foreground = Themes.Brush("DeckTextSecondaryBrush"), MinWidth = 22,
                    HorizontalTextAlignment = list.Ordered ? TextAlignment.Right : TextAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
                };
            }
            if (item.Checked is { } ticked) AutomationProperties.SetName(marker, ticked ? "Done" : "Not done");
            else AutomationProperties.SetAccessibilityView(marker, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
            row.Children.Add(marker);
            var content = Render(item.Blocks, units, 4);
            Grid.SetColumn(content, 1);
            row.Children.Add(content);
            stack.Children.Add(row);
        }
        return stack;
    }

    /// <summary>A table in a frame, its columns as wide as their text up to a limit (longer text wraps), scrolling sideways when wider than the pane.</summary>
    private static ScrollViewer Table(MdTable table, List<TextBlock> units)
    {
        var grid = new Grid();
        for (var c = 0; c < table.Header.Count; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var r = 0; r <= table.Rows.Count; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var line = Themes.Brush("DeckBorderSubtleBrush");
        void Cell(IReadOnlyList<MdSpan> spans, int row, int column, bool header)
        {
            var text = Text(spans, header ? "DeckBodyStrongStyle" : "DeckBodyStyle", units, size: 13);
            text.HorizontalTextAlignment = table.Align[column] switch { MdAlign.Right => TextAlignment.Right, MdAlign.Center => TextAlignment.Center, _ => TextAlignment.Left };
            var cell = new Border
            {
                Child = text, MaxWidth = 380, Padding = new Thickness(10, 6, 10, 6), BorderBrush = line,
                BorderThickness = new Thickness(0, 0, column < table.Header.Count - 1 ? 1 : 0, row < table.Rows.Count ? 1 : 0),
                Background = header ? Themes.Brush("DeckSurfaceElevatedBrush") : null,
            };
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }
        for (var c = 0; c < table.Header.Count; c++) Cell(table.Header[c], 0, c, header: true);
        for (var r = 0; r < table.Rows.Count; r++)
            for (var c = 0; c < table.Header.Count; c++) Cell(table.Rows[r][c], r + 1, c, header: false);
        var frame = new Border { Child = grid, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = CardRadius, HorizontalAlignment = HorizontalAlignment.Left };
        return new ScrollViewer
        {
            Content = frame, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled, IsTabStop = false,
        };
    }
}

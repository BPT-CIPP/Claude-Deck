using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ClaudeDeck.App;

/// <summary>The pieces pages are built from in code: titled cards of labelled rows, and small helpers.</summary>
internal static class Ui
{
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    /// <summary>A size from DesignTokens.xaml.</summary>
    public static double Size(string key) => (double)Application.Current.Resources[key];

    /// <summary>
    /// <paramref name="content"/> as wide as its space up to the form width, left-aligned beyond it.
    /// A stretched element with a MaxWidth centers itself; a star column with a MaxWidth does not.
    /// </summary>
    public static Grid FormWidth(FrameworkElement content)
    {
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = Size("DeckFormMaxWidth") } } };
        grid.Children.Add(content);
        return grid;
    }

    public static TextBlock Text(string text, string style = "DeckBodyStyle", bool wrap = true) =>
        new() { Text = text, Style = Style(style), TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };

    /// <summary>
    /// A list's row menu, asked for by right-click, the Menu key or Shift+F10: <paramref name="menuFor"/>
    /// gets the row's item (and selects it, so the page and the menu are about the same one), and
    /// the menu opens where the pointer is, or at the row when asked by keyboard.
    /// </summary>
    public static void RowMenu(ListViewBase list, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args, Func<object, MenuFlyout?> menuFor)
    {
        var at = args.OriginalSource as DependencyObject;
        while (at is not null and not ListViewItem) at = VisualTreeHelper.GetParent(at);
        if (at is not ListViewItem container || list.ItemFromContainer(container) is not { } item) return;
        args.Handled = true;
        if (menuFor(item) is not { } menu) return;
        if (args.TryGetPosition(container, out var point)) menu.ShowAt(container, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else menu.ShowAt(container);
    }

    /// <summary>A menu item that runs <paramref name="action"/>, with an optional icon glyph, shortcut text and reason it's off.</summary>
    public static MenuFlyoutItem MenuItem(string text, Action action, bool enabled = true, string? keys = null, string? whyDisabled = null, string? glyph = null)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled, KeyboardAcceleratorTextOverride = keys ?? "" };
        if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph };
        if (!enabled && whyDisabled is not null) ToolTipService.SetToolTip(item, whyDisabled);
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>The token breakdown table (Input, Output, Cache read, Cache write, Subagents, Total), shared by the Sessions and History facts.</summary>
    public static Grid TokenBreakdownGrid(Tokens all, Tokens? subagents)
    {
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 4, MinWidth = 220 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rows = TokenBreakdown.Rows(all, subagents);
        for (var i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = rows[i];
            var label = new TextBlock { Text = row.Label, Style = Style(row.IsTotal ? "DeckBodyStrongStyle" : "DeckBodyStyle") };
            // Right-aligned with tabular numerals, so the digits line up.
            var count = new TextBlock
            {
                Text = row.Count.ToString("N0"), Style = Style(row.IsTotal ? "DeckBodyStrongStyle" : "DeckBodyStyle"),
                HorizontalAlignment = HorizontalAlignment.Right, HorizontalTextAlignment = TextAlignment.Right,
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
            Grid.SetRow(label, i);
            Grid.SetRow(count, i);
            Grid.SetColumn(count, 1);
            if (row.IsTotal)
            {
                var rule = new Border { Height = 1, Background = Themes.Brush("DeckBorderSubtleBrush"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, 0, 0) };
                Grid.SetRow(rule, i);
                Grid.SetColumnSpan(rule, 2);
                grid.Children.Add(rule);
                label.Margin = count.Margin = new Thickness(0, 4, 0, 0);
            }
            grid.Children.Add(label);
            grid.Children.Add(count);
        }
        return grid;
    }

    /// <summary>A section: its title, then a bordered card of rows separated by hairlines.</summary>
    public static StackPanel Section(string title, params FrameworkElement[] rows)
    {
        var card = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            card.Children.Add(new Border
            {
                Padding = new Thickness(16, 12, 16, 12), Child = rows[i],
                BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0),
                BorderBrush = Themes.Brush("DeckBorderSubtleBrush"),
                Tag = TextOf(rows[i]), // what Filter searches
            });
        }
        var frame = new Border
        {
            Child = card, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            BorderBrush = Themes.Brush("DeckBorderSubtleBrush"),
            Background = Themes.Brush("DeckSurfaceLayerBrush"),
        };
        var heading = Text(title, "DeckSectionTitleStyle");
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return new StackPanel { Spacing = 8, Children = { heading, frame }, Tag = title }; // the title marks it as a section for Filter
    }

    /// <summary>
    /// Shows only the rows of the sections in <paramref name="page"/> that match <paramref name="query"/>
    /// (a case-insensitive part of a row's text); a section whose title matches keeps all its rows, and
    /// one with nothing left is hidden. An empty query shows everything. Returns how many rows are shown.
    /// </summary>
    public static int Filter(Panel page, string? query)
    {
        var q = (query ?? "").Trim();
        var shown = 0;
        foreach (var child in page.Children)
        {
            if (child is not StackPanel { Tag: string title } section || section.Children.Count < 2) continue;
            if (section.Children[1] is not Border { Child: StackPanel card }) continue;
            var all = q.Length == 0 || title.Contains(q, StringComparison.OrdinalIgnoreCase);
            var first = true;
            foreach (var row in card.Children.OfType<Border>())
            {
                var show = all || (row.Tag as string ?? "").Contains(q, StringComparison.OrdinalIgnoreCase);
                row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (!show) continue;
                row.BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0);
                first = false;
                shown++;
            }
            section.Visibility = first ? Visibility.Collapsed : Visibility.Visible;
        }
        return shown;
    }

    /// <summary>The text a person can see in <paramref name="element"/> (labels, descriptions, button labels, combobox items, expander headers), for searching.</summary>
    private static string TextOf(object? element)
    {
        var text = new System.Text.StringBuilder();
        Collect(element, text);
        return text.ToString();
    }

    private static void Collect(object? node, System.Text.StringBuilder text)
    {
        switch (node)
        {
            case null:
                return;
            case string s:
                text.Append(s).Append(' ');
                return;
            case TextBlock t:
                text.Append(t.Text).Append(' ');
                return;
            case TextBox box:
                text.Append(box.Text).Append(' ').Append(box.PlaceholderText).Append(' ');
                return;
            case ComboBox combo:
                foreach (var item in combo.Items) Collect(item, text);
                return;
            case Expander expander:
                Collect(expander.Header, text);
                Collect(expander.Content, text);
                return;
            case Panel panel:
                foreach (var child in panel.Children) Collect(child, text);
                return;
            case Border border:
                Collect(border.Child, text);
                return;
            case ContentControl control:
                Collect(control.Content, text);
                return;
        }
    }

    /// <summary>A label (and what it means) on the left, its control on the right.</summary>
    public static Grid Row(string label, string? description, FrameworkElement control)
    {
        AutomationProperties.SetName(control, label);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { Text(label) } };
        if (!string.IsNullOrEmpty(description))
        {
            var caption = Text(description, "DeckCaptionStyle");
            caption.MaxWidth = Size("DeckReadingMaxWidth");
            caption.HorizontalAlignment = HorizontalAlignment.Left;
            text.Children.Add(caption);
        }
        var grid = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    public static StackPanel Across(params FrameworkElement[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    public static Button Button(string label, Action click, bool accent = false)
    {
        var button = new Button { Content = label };
        if (accent) button.Style = Style("AccentButtonStyle");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A dialog is open. Windows shows one at a time, so the window's own keys wait.</summary>
    public static bool DialogOpen { get; private set; }

    /// <summary>Shows a dialog over the window. With one open already, this one is skipped.</summary>
    public static async Task<ContentDialogResult> Show(ContentDialog dialog, FrameworkElement from)
    {
        if (DialogOpen) return ContentDialogResult.None;
        DialogOpen = true;
        try
        {
            dialog.XamlRoot = from.XamlRoot;
            dialog.RequestedTheme = from.ActualTheme;
            return await dialog.ShowAsync();
        }
        finally
        {
            DialogOpen = false;
        }
    }

    /// <summary>Asks before something that can't be taken back by itself. Cancel is what Enter does.</summary>
    public static async Task<bool> Confirm(FrameworkElement from, string title, string body, string action)
    {
        var dialog = new ContentDialog { Title = title, Content = Text(body), PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        return await Show(dialog, from) == ContentDialogResult.Primary;
    }
}

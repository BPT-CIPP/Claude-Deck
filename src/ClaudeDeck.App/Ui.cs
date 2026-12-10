using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ClaudeDeck.App;

/// <summary>The pieces pages are built from in code: titled cards of labelled rows, and small helpers.</summary>
internal static class Ui
{
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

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
        return new StackPanel { Spacing = 8, Children = { heading, frame } };
    }

    /// <summary>A label (and what it means) on the left, its control on the right.</summary>
    public static Grid Row(string label, string? description, FrameworkElement control)
    {
        AutomationProperties.SetName(control, label);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { Text(label) } };
        if (!string.IsNullOrEmpty(description)) text.Children.Add(Text(description, "DeckCaptionStyle"));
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

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace ClaudeDeck.App;

/// <summary>The dialog that creates a tag, or edits one: its name, and its color from a picker.</summary>
internal static class TagDialog
{
    private const string NewTagColor = "#3A7BD5";

    internal static string Hex(Windows.UI.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Windows.UI.Color FromHex(string hex) =>
        Windows.UI.Color.FromArgb(255, Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));

    /// <summary>
    /// The fields of a tag: the name, what is wrong with it right below, then the color picker. Shared by
    /// this dialog and the New session dialog's "New tag..." flyout. <paramref name="initial"/> is the hex
    /// color the picker starts on (a built-in tag with no color of its own starts from the color it shows now).
    /// </summary>
    internal static StackPanel Build(TagDef? edit, ElementTheme theme, out TextBox name, out ColorPicker picker, out TextBlock problem, out string initial)
    {
        name = new TextBox { Text = edit?.Name ?? "", PlaceholderText = "Client work", MaxLength = Tags.MaxName, IsSpellCheckEnabled = false, Header = "Name" };
        AutomationProperties.SetName(name, "Tag name");
        initial = edit is null ? NewTagColor : Hex(Deck.TagColor(edit.Id, theme));
        picker = new ColorPicker
        {
            Color = FromHex(initial), IsAlphaEnabled = false, IsMoreButtonVisible = false,
            IsColorChannelTextInputVisible = false, IsHexInputVisible = true, IsColorPreviewVisible = false,
        };
        AutomationProperties.SetName(picker, "Tag color");
        problem = Ui.Text("", "DeckCaptionStyle");
        problem.Foreground = Themes.Brush("DeckDangerBrush");
        problem.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);

        // A live preview: the 5 px strip a list shows, and the chip, in the color being picked.
        var strip = new Border { Width = 5, Height = 20, CornerRadius = new CornerRadius(2) };
        var swatch = new Border
        {
            Width = 12, Height = 12, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1),
            BorderBrush = Themes.Brush("DeckBorderStrongBrush"), VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var chip = new Border
        {
            CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(8, 3, 8, 3),
            BorderBrush = Themes.Brush("DeckBorderSubtleBrush"), Background = Themes.Brush("DeckSurfaceLayerBrush"),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { swatch, label } },
        };
        var heading = Ui.Text("Preview", "DeckCaptionStyle");
        heading.VerticalAlignment = VerticalAlignment.Center;
        var preview = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { heading, strip, chip } };
        AutomationProperties.SetName(preview, "Tag preview");
        var nameBox = name;
        var colorPicker = picker;
        var message = problem;
        void Refresh()
        {
            var color = new Microsoft.UI.Xaml.Media.SolidColorBrush(colorPicker.Color);
            strip.Background = color;
            swatch.Background = color;
            label.Text = nameBox.Text.Trim().Length > 0 ? nameBox.Text.Trim() : "Tag name";
        }
        nameBox.TextChanged += (_, _) =>
        {
            message.Visibility = Visibility.Collapsed;
            Refresh();
        };
        colorPicker.ColorChanged += (_, _) => Refresh();
        Refresh();
        return new StackPanel { Spacing = 12, Children = { name, problem, preview, picker } };
    }

    /// <summary>Shows what was wrong in the fields' message line and puts the cursor back in the name.</summary>
    internal static void Reject(TextBox name, TextBlock problem, string message)
    {
        problem.Text = message;
        problem.Visibility = Visibility.Visible;
        name.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// Asks for a name and color, over <paramref name="owner"/>. With <paramref name="edit"/> the
    /// tag is changed, otherwise a new one is made. Returns the saved tag, or null when cancelled.
    /// </summary>
    public static async Task<TagDef?> Show(FrameworkElement owner, TagDef? edit = null)
    {
        var body = Build(edit, owner.ActualTheme, out var name, out var picker, out var problem, out var initial);

        TagDef? saved = null;
        var dialog = new ContentDialog
        {
            Title = edit is null ? "New tag" : "Edit tag", Content = new ScrollViewer { Content = body },
            PrimaryButtonText = edit is null ? "Create" : "Save", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                var chosen = Hex(picker.Color);
                saved = edit is null
                    ? Tags.Add(name.Text, chosen)
                    // Left as it is, a built-in tag keeps its tuned light and dark pair.
                    : Tags.Update(edit.Id, name.Text, edit.Color is null && chosen == initial ? null : chosen);
            }
            catch (UserError error)
            {
                Reject(name, problem, error.Message);
                args.Cancel = true;
            }
        };
        dialog.Opened += (_, _) => name.Focus(FocusState.Programmatic);
        return await Ui.Show(dialog, owner) == ContentDialogResult.Primary ? saved : null;
    }
}

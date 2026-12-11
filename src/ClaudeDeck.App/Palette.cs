using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ClaudeDeck.App;

/// <summary>Something the palette can run: a session to go to, a command, a conversation in History.</summary>
internal sealed record PaletteEntry(string Group, string Title, string? Detail, Action Run, string? Keys = null, string? Lamp = null, bool WhenSearching = false);

/// <summary>
/// Ctrl+K: type to find a session, a command or a past conversation, then Enter. It is also the
/// way to any command by keyboard from inside the terminal, where most keys are Claude Code's.
/// </summary>
internal sealed class Palette : ContentDialog
{
    private const int Most = 60;
    private readonly TextBox box = new() { PlaceholderText = "Search sessions, commands and history" };
    private readonly ListView list = new() { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true, MaxHeight = 420 };
    private readonly TextBlock none = new() { Text = "Nothing matches.", Visibility = Visibility.Collapsed, Margin = new Thickness(4, 8, 4, 8) };
    private readonly Func<string, IEnumerable<PaletteEntry>> entries;
    private List<PaletteEntry> shown = [];
    private Action? chosen;

    public Palette(Func<string, IEnumerable<PaletteEntry>> entries)
    {
        this.entries = entries;
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
        Resources["ContentDialogMaxWidth"] = 608.0;
        none.Style = (Style)Application.Current.Resources["DeckCaptionStyle"];
        var hint = new TextBlock { Text = "Enter to open · Esc to close", Style = (Style)Application.Current.Resources["DeckCaptionStyle"] };
        Content = new StackPanel { Width = 560, Spacing = 8, Children = { box, list, none, hint } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Search sessions, commands and history");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, "Results");

        box.TextChanged += (_, _) => Fill();
        box.PreviewKeyDown += OnKey;
        list.ItemClick += (_, e) => Choose(list.Items.IndexOf(e.ClickedItem));
        Opened += (_, _) => box.Focus(FocusState.Programmatic);
        // The command runs once the dialog has gone, so one that opens another dialog can.
        Closed += (_, _) => chosen?.Invoke();
        Fill();
    }

    private void Fill()
    {
        var query = box.Text.Trim();
        shown = entries(query)
            .Where(e => query == "" ? !e.WhenSearching : $"{e.Title} {e.Detail}".Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(Most).ToList();
        list.Items.Clear();
        string? group = null;
        foreach (var entry in shown)
        {
            var row = new Grid { ColumnSpacing = 10, MinHeight = 36, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(72) }, new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
            // The group's name once, beside its first row.
            Add(row, new TextBlock { Text = entry.Group == group ? "" : entry.Group, Style = (Style)Application.Current.Resources["DeckLaneHeaderStyle"], VerticalAlignment = VerticalAlignment.Center }, 0);
            group = entry.Group;
            if (entry.Lamp is not null) Add(row, new Controls.StatusLamp { Lane = entry.Lamp, VerticalAlignment = VerticalAlignment.Center }, 1);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = entry.Title, Style = (Style)Application.Current.Resources["DeckBodyStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrEmpty(entry.Detail)) text.Children.Add(new TextBlock { Text = entry.Detail, Style = (Style)Application.Current.Resources["DeckCaptionStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
            Add(row, text, 2);
            if (entry.Keys is not null) Add(row, new TextBlock { Text = entry.Keys, Style = (Style)Application.Current.Resources["DeckCaptionStyle"], VerticalAlignment = VerticalAlignment.Center }, 3);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{entry.Group}: {entry.Title}{(entry.Detail is null ? "" : ", " + entry.Detail)}");
            list.Items.Add(row);
        }
        none.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (shown.Count > 0) list.SelectedIndex = 0;
    }

    private static void Add(Grid grid, FrameworkElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Down or VirtualKey.Up && shown.Count > 0)
        {
            var step = e.Key == VirtualKey.Down ? 1 : -1;
            list.SelectedIndex = ((list.SelectedIndex + step) % shown.Count + shown.Count) % shown.Count;
            list.ScrollIntoView(list.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            Choose(list.SelectedIndex);
        }
    }

    private void Choose(int index)
    {
        if (index < 0 || index >= shown.Count) return;
        chosen = shown[index].Run;
        Hide();
    }
}

/// <summary>Every key the window answers to, in one table.</summary>
internal sealed class ShortcutsDialog : ContentDialog
{
    private static readonly (string Group, (string Keys, string Does)[] Rows)[] Table =
    [
        ("Anywhere, the terminal included",
        [
            ("Ctrl+Tab, Ctrl+Shift+Tab", "Next or previous session"),
            ("Ctrl+K", "Search sessions, commands and history"),
            ("Ctrl+Shift+N", "Quick start a session in the default folder"),
            ("Alt+1 to Alt+4", "Sessions, History, Claude Code settings, Preferences"),
            ("Alt+1 on Sessions, or F6", "Leave the terminal for the session list, and go back"),
            ("F2", "Rename the selected session"),
        ]),
        ("Outside the terminal",
        [
            ("Ctrl+N", "New session"),
            ("Ctrl+B", "Show the session list as lamps only, or in full"),
            ("Ctrl+W", "End the selected session, or remove it once ended"),
            ("Delete", "Remove an ended session, or end and remove an idle one, in the session list"),
            ("/", "Filter sessions, or search History, settings and preferences"),
            ("Ctrl+F", "Go to the search box of the current view"),
            ("Up, Down", "Move through a list"),
            ("Enter", "Go into the selected session, or resume an ended one"),
            ("Ctrl+S", "Save Claude Code settings"),
            ("?", "This list"),
        ]),
        ("Inside the terminal",
        [
            ("Shift+Enter", "Add a line break to the prompt without sending it"),
            ("Ctrl+V, Ctrl+Shift+V", "Paste text (an image on the clipboard is attached by Claude Code)"),
            ("Ctrl+Shift+C", "Copy the selection"),
            ("Every other key", "Goes to Claude Code, as in any terminal: Esc, Tab, Ctrl+C, arrows"),
        ]),
    ];

    public ShortcutsDialog()
    {
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
        Resources["ContentDialogMaxWidth"] = 668.0;
        Title = "Keyboard shortcuts";
        CloseButtonText = "Close";
        var panel = new StackPanel { Width = 620, Spacing = 4 };
        foreach (var (group, rows) in Table)
        {
            panel.Children.Add(new TextBlock { Text = group, Style = (Style)Application.Current.Resources["DeckLaneHeaderStyle"], Margin = new Thickness(0, 10, 0, 2) });
            foreach (var (keys, does) in rows)
            {
                var row = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(220) }, new ColumnDefinition() } };
                row.Children.Add(new TextBlock { Text = keys, Style = (Style)Application.Current.Resources["DeckCodeStyle"], TextWrapping = TextWrapping.Wrap });
                var what = new TextBlock { Text = does, Style = (Style)Application.Current.Resources["DeckBodyStyle"], TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(what, 1);
                row.Children.Add(what);
                panel.Children.Add(row);
            }
        }
        Content = new ScrollViewer { Content = panel };
    }
}

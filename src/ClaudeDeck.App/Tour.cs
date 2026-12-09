using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClaudeDeck.App;

/// <summary>
/// The guided tour: six short notes, each pointing at the part of the window it is about. Shown
/// once on first launch, and again from Preferences or the palette.
/// </summary>
internal sealed class Tour
{
    private sealed record Step(string Title, string Text, Func<FrameworkElement?> Target);

    private readonly TeachingTip tip = new() { IsLightDismissEnabled = false, PreferredPlacement = TeachingTipPlacementMode.Auto };
    private readonly List<Step> steps;
    private readonly TextBlock body = Ui.Text("");
    private readonly TextBlock count = Ui.Text("", "DeckCaptionStyle", wrap: false);
    private readonly Button back;
    private readonly Button next;
    private int at;

    /// <summary>The tour ended, by its last step or by Skip.</summary>
    public event Action? Finished;

    public Tour(Panel root, Func<string, FrameworkElement?> find)
    {
        steps =
        [
            new("Welcome to Claude Deck", "One window for all your Claude Code sessions: start them, see which one needs you, and get back to your other work.", () => null),
            new("Start a session", "New session asks for a folder and the options you want. Ctrl+Shift+N starts one in your default folder with nothing asked.", () => find("new")),
            new("See what needs you", "Sessions are listed by what they are doing: the ones that need you first, then working, idle and ended. An amber lamp that flashes is a session waiting on you.", () => find("list")),
            new("Work in Claude Code itself", "The session is Claude Code's own terminal, so everything works as it does there. Ctrl+Tab moves between sessions, and Alt+1 leaves the terminal for the list and goes back.", () => find("surface")),
            new("Plan usage and History", "The meter shows how much of your plan's limits is used. History keeps every past conversation, to read, resume or fork.", () => find("usage")),
            new("Settings and Preferences", "Claude Code settings edits Claude Code's own files, with a backup before every save. Preferences is for Claude Deck itself: notifications, theme, fonts. Press ? any time for the keyboard shortcuts.", () => find("preferences")),
        ];
        back = Ui.Button("Back", () => Show(at - 1));
        next = Ui.Button("Next", () => Show(at + 1), accent: true);
        var skip = new HyperlinkButton { Content = "Skip tour", Padding = new Thickness(0) };
        skip.Click += (_, _) => End();
        var buttons = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 12, 0, 0), ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
        count.VerticalAlignment = VerticalAlignment.Center;
        buttons.Children.Add(skip);
        Grid.SetColumn(count, 1);
        count.HorizontalAlignment = HorizontalAlignment.Center;
        buttons.Children.Add(count);
        Grid.SetColumn(back, 2);
        buttons.Children.Add(back);
        Grid.SetColumn(next, 3);
        buttons.Children.Add(next);
        tip.Content = new StackPanel { Children = { body, buttons } };
        tip.CloseButtonClick += (_, _) => End();
        root.Children.Add(tip);
    }

    public void Start() => Show(0);

    private void Show(int index)
    {
        if (index >= steps.Count)
        {
            End();
            return;
        }
        at = Math.Max(0, index);
        var step = steps[at];
        tip.IsOpen = false;
        tip.Title = step.Title;
        body.Text = step.Text;
        count.Text = $"Step {at + 1} of {steps.Count}";
        back.Visibility = at > 0 ? Visibility.Visible : Visibility.Collapsed;
        next.Content = at == steps.Count - 1 ? "Done" : "Next";
        // A step whose part of the window isn't on screen is shown in the middle instead.
        tip.Target = step.Target() is { ActualWidth: > 0 } target ? target : null;
        tip.IsOpen = true;
    }

    private void End()
    {
        tip.IsOpen = false;
        Finished?.Invoke();
    }
}

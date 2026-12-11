using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ClaudeDeck.App.Controls;

/// <summary>
/// A conversation as it reads: a header per message (You or Claude, with the time), Claude's
/// Markdown drawn as text, code with a Copy button, tool calls as one-line expanders, and a find
/// strip (Ctrl+F). Long conversations are virtualized, so only the messages in view are built.
/// Give it what <c>History.ReadTranscript</c> returns with <see cref="SetItems"/>.
/// </summary>
public sealed partial class TranscriptView : UserControl
{
    /// <summary>The parts built for one message: its entry and the text blocks find highlights in.</summary>
    private sealed class Turn(TranscriptEntry entry)
    {
        public TranscriptEntry Entry { get; } = entry;
        public List<TextBlock> Units { get; } = [];
    }

    private TranscriptDoc doc = new([]);
    private readonly HashSet<Border> realized = [];
    private List<TranscriptMatch> matches = [];
    private Dictionary<int, List<int>> matchesByEntry = [];
    private int current = -1;
    private int findVersion;
    private bool loading;
    private Control? returnFocus;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? findTimer;

    public TranscriptView()
    {
        InitializeComponent();
        // Ctrl+F inside the conversation opens its own find strip (and not the page's search box).
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        var accelerator = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
        accelerator.Invoked += (_, e) =>
        {
            e.Handled = true;
            Find();
        };
        KeyboardAccelerators.Add(accelerator);
        // A theme switch redraws what is built (its brushes are taken from the theme shown), live.
        void Rebuild() => DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded) RebuildRealized();
        });
        Loaded += (_, _) =>
        {
            Themes.Changed -= Rebuild;
            Themes.Changed += Rebuild;
        };
        Unloaded += (_, _) => Themes.Changed -= Rebuild;
        ActualThemeChanged += (_, _) => Rebuild();
        SizeChanged += (_, e) => PreviousLabel.Visibility = NextLabel.Visibility = e.NewSize.Width >= 560 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- what the page gives it ----------------------------------------------------------------
    /// <summary>Where the conversation is scrolled to when new items are set.</summary>
    public enum Start
    {
        /// <summary>The first message.</summary>
        Top,
        /// <summary>The newest message.</summary>
        End,
        /// <summary>Where it was (a conversation read again as it grows); at the end it stays at the end.</summary>
        Keep,
    }

    /// <summary>Shows the conversation; with <paramref name="keepPosition"/> a reader keeps their place as it is read again.</summary>
    public void SetItems(IReadOnlyList<TranscriptItem> items, bool keepPosition) => SetItems(items, keepPosition ? Start.Keep : Start.Top);

    /// <summary>Shows the conversation, from its start unless <paramref name="start"/> says otherwise. With no items it says so.</summary>
    public void SetItems(IReadOnlyList<TranscriptItem> items, Start start = Start.Top)
    {
        var offset = Scroller.VerticalOffset;
        var atEnd = Scroller.ScrollableHeight - offset < 8;
        doc = new TranscriptDoc(items);
        loading = false;
        Turns.ItemsSource = doc.Entries;
        Show();
        if (start == Start.Top) Scroller.ChangeView(null, 0, null, disableAnimation: true);
        else if (start == Start.End || atEnd) ScrollToEnd();
        else Scroller.ChangeView(null, offset, null, disableAnimation: true);
        // The find strip stays open across conversations, and looks again in the new one.
        if (FindStrip.Visibility == Visibility.Visible) Search(immediate: true);
        else Clear();
    }

    /// <summary>Scrolls to the newest message.</summary>
    public void ScrollToEnd()
    {
        Scroller.UpdateLayout();
        Scroller.ChangeView(null, Scroller.ScrollableHeight, null, disableAnimation: true);
        // The height of a long conversation settles as its messages are measured: once more after that.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Scroller.ChangeView(null, Scroller.ScrollableHeight, null, disableAnimation: true));
    }

    /// <summary>A reading in progress: the conversation is hidden behind a progress ring.</summary>
    public void SetLoading(bool value)
    {
        loading = value;
        Show();
    }

    /// <summary>A note above the conversation (for example that part of it couldn't be read); null or empty removes it.</summary>
    public void SetWarning(string? message)
    {
        WarningBar.Message = message ?? "";
        WarningBar.IsOpen = !string.IsNullOrEmpty(message);
    }

    /// <summary>Empties the view, with no message about it.</summary>
    public void Reset()
    {
        doc = new TranscriptDoc([]);
        loading = false;
        Turns.ItemsSource = doc.Entries;
        SetWarning(null);
        Clear();
        Show();
        EmptyText.Visibility = Visibility.Collapsed;
    }

    /// <summary>What it says when there is nothing to show.</summary>
    public string EmptyMessage
    {
        get => EmptyText.Text;
        set => EmptyText.Text = value;
    }

    public bool IsFindOpen => FindStrip.Visibility == Visibility.Visible;

    /// <summary>Opens the find strip with the cursor in it; with <paramref name="query"/>, searching for it.</summary>
    public void Find(string? query = null)
    {
        if (FindStrip.Visibility != Visibility.Visible && FocusManager.GetFocusedElement(XamlRoot) is Control focused) returnFocus = focused;
        FindStrip.Visibility = Visibility.Visible;
        if (query is not null) FindBox.Text = query;
        FindBox.Focus(FocusState.Keyboard);
        FindBox.SelectAll();
        if (FindBox.Text != "" && matches.Count == 0) Search(immediate: true);
    }

    public void CloseFind()
    {
        // Focus goes back to where it was before find opened (or to the conversation), so keyboard and Narrator users keep their place.
        var back = returnFocus is { IsLoaded: true } ? returnFocus : null;
        returnFocus = null;
        FindStrip.Visibility = Visibility.Collapsed;
        Clear();
        if (back is null || !back.Focus(FocusState.Programmatic)) Scroller.Focus(FocusState.Programmatic);
    }

    private void Show()
    {
        var any = doc.Entries.Count > 0;
        LoadingPanel.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        Scroller.Visibility = any && !loading ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = !any && !loading ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- the messages --------------------------------------------------------------------------
    private void OnTurnContext(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (sender is Border host && args.NewValue is TranscriptEntry entry) Build(host, entry);
    }

    private void OnTurnClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is not Border host) return;
        realized.Remove(host);
        host.Child = null;
        host.Tag = null;
    }

    private void Build(Border host, TranscriptEntry entry)
    {
        var turn = new Turn(entry);
        host.Tag = turn;
        host.Child = entry.Kind == "tool" ? ToolRow(entry, turn.Units) : Message(entry, turn.Units);
        realized.Add(host);
        Highlight(host);
    }

    private void RebuildRealized()
    {
        foreach (var host in realized.ToList())
        {
            if (host.Tag is Turn turn) Build(host, turn.Entry);
        }
    }

    private UIElement Message(TranscriptEntry entry, List<TextBlock> units)
    {
        var user = entry.Kind == "user";
        var name = Ui.Text(user ? "You" : "Claude", "DeckLaneHeaderStyle", wrap: false);
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        header.Children.Add(name);
        AutomationProperties.SetHeadingLevel(name, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        if (entry.Item.Ts is { } ms)
        {
            var at = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
            var time = Ui.Text(at.ToString("g"), "DeckCaptionStyle", wrap: false);
            time.HorizontalAlignment = HorizontalAlignment.Right;
            ToolTipService.SetToolTip(time, at.ToString("F"));
            Grid.SetColumn(time, 1);
            header.Children.Add(time);
        }
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(header);
        if (user)
        {
            var text = Ui.Text(entry.Item.Text ?? "", "DeckBodyStyle");
            text.IsTextSelectionEnabled = true;
            units.Add(text);
            stack.Children.Add(text);
            if (entry.Item.Images > 0) stack.Children.Add(Ui.Text($"{entry.Item.Images} image{(entry.Item.Images == 1 ? "" : "s")} attached", "DeckCaptionStyle"));
            return new Border
            {
                Child = stack, Padding = new Thickness(12, 8, 12, 10), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)Application.Current.Resources["DeckCardRadius"],
                Background = Themes.Brush("DeckSurfaceBaseBrush"), BorderBrush = Themes.Brush("DeckBorderSubtleBrush"),
            };
        }
        stack.Children.Add(MarkdownRenderer.Render(entry.Blocks, units));
        stack.Margin = new Thickness(4, 4, 0, 0);
        return stack;
    }

    /// <summary>A tool call as one line, opening to what it was given with its line breaks (cut at a few thousand characters).</summary>
    private static UIElement ToolRow(TranscriptEntry entry, List<TextBlock> units)
    {
        var detail = entry.Item.Detail ?? "";
        var line = new TextBlock { Style = Ui.Style("DeckCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        line.Inlines.Add(new Run { Text = entry.Item.Name ?? "Tool", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Themes.Brush("DeckTextPrimaryBrush") });
        if (detail != "") line.Inlines.Add(new Run { Text = " " + detail });
        units.Add(line);
        if (detail == "")
        {
            line.Margin = new Thickness(8, 6, 0, 6);
            return line;
        }
        var full = new TextBlock { Style = Ui.Style("DeckCodeStyle"), Text = entry.Item.Body ?? detail, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        // A disclosure row of our own: the stock Expander's chevron drew inverted when its row was
        // built while scrolling a virtualized list. The glyph here is set from the row's own state.
        var chevron = new FontIcon { Glyph = "", FontSize = 11, Foreground = Themes.Brush("DeckTextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var content = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        content.Children.Add(line);
        Grid.SetColumn(chevron, 1);
        content.Children.Add(chevron);
        var header = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(4, 5, 4, 5), MinHeight = 30, BorderThickness = new Thickness(0),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        var body = new Border
        {
            Child = full, Visibility = Visibility.Collapsed, Background = Themes.Brush("DeckSurfaceSunkBrush"), BorderBrush = Themes.Brush("DeckBorderSubtleBrush"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(4, 2, 0, 4),
        };
        void Describe()
        {
            var open = body.Visibility == Visibility.Visible;
            chevron.Glyph = open ? "" : "";
            AutomationProperties.SetItemStatus(header, open ? "Expanded" : "Collapsed");
        }
        header.Click += (_, _) =>
        {
            body.Visibility = body.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            Describe();
        };
        AutomationProperties.SetName(header, $"{entry.Item.Name} {detail}");
        Describe();
        var row = new StackPanel();
        row.Children.Add(header);
        row.Children.Add(body);
        return row;
    }

    // ---- find ----------------------------------------------------------------------------------
    private void OnFindChanged(object sender, TextChangedEventArgs e) => Search(immediate: false);

    private void OnFindKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            Step(Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ? -1 : 1);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CloseFind();
        }
    }

    private void OnPrevious(object sender, RoutedEventArgs e) => Step(-1);
    private void OnNext(object sender, RoutedEventArgs e) => Step(1);
    private void OnCloseFind(object sender, RoutedEventArgs e) => CloseFind();

    /// <summary>Looks for the box's text: now, or a moment after the last key so typing stays smooth.</summary>
    private void Search(bool immediate)
    {
        if (findTimer is null)
        {
            findTimer = DispatcherQueue.CreateTimer();
            findTimer.Interval = TimeSpan.FromMilliseconds(150);
            findTimer.IsRepeating = false;
            findTimer.Tick += (_, _) => _ = RunSearch();
        }
        findTimer.Stop();
        if (immediate) _ = RunSearch();
        else findTimer.Start();
    }

    private async Task RunSearch()
    {
        var version = ++findVersion;
        var query = FindBox.Text;
        var searched = doc;
        var found = query == "" ? [] : await Task.Run(() => searched.Find(query));
        if (version != findVersion || searched != doc) return;
        Apply(found, query);
    }

    private void Apply(List<TranscriptMatch> found, string query)
    {
        matches = found;
        matchesByEntry = [];
        for (var i = 0; i < found.Count; i++)
        {
            if (!matchesByEntry.TryGetValue(found[i].Entry, out var list)) matchesByEntry[found[i].Entry] = list = [];
            list.Add(i);
        }
        current = found.Count > 0 ? 0 : -1;
        ShowStatus(query);
        HighlightAll();
        if (current >= 0) GoToCurrent();
    }

    /// <summary>No matches and no highlights.</summary>
    private void Clear()
    {
        findVersion++;
        findTimer?.Stop();
        matches = [];
        matchesByEntry = [];
        current = -1;
        ShowStatus("");
        HighlightAll();
    }

    private void ShowStatus(string query)
    {
        FindStatus.Text = query == "" ? "" : matches.Count == 0 ? "No matches" : $"Match {current + 1:N0} of {matches.Count:N0}{(matches.Count >= TranscriptDoc.MaxMatches ? "+" : "")}";
        PreviousButton.IsEnabled = NextButton.IsEnabled = matches.Count > 1;
    }

    private void Step(int by)
    {
        if (matches.Count == 0) return;
        current = (current + by + matches.Count) % matches.Count;
        ShowStatus(FindBox.Text);
        HighlightAll();
        GoToCurrent();
    }

    private void GoToCurrent()
    {
        var match = matches[current];
        var element = Turns.TryGetElement(match.Entry) ?? Turns.GetOrCreateElement(match.Entry);
        element.UpdateLayout();
        BringIntoView(match);
        // The estimated height of the messages above is settled by now; look once more.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (current >= 0 && current < matches.Count && matches[current] == match) BringIntoView(match);
        });
    }

    private void BringIntoView(TranscriptMatch match)
    {
        if (Turns.TryGetElement(match.Entry) is not UIElement element) return;
        var target = element is Border { Tag: Turn turn } && match.Unit < turn.Units.Count ? turn.Units[match.Unit] : element;
        target.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.35 });
    }

    private void HighlightAll()
    {
        foreach (var host in realized) Highlight(host);
    }

    /// <summary>Marks the matches in the message's text: the one being looked at in the accent color, the others in a wash.</summary>
    private void Highlight(Border host)
    {
        if (host.Tag is not Turn turn) return;
        var here = matchesByEntry.GetValueOrDefault(turn.Entry.Index);
        var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        for (var u = 0; u < turn.Units.Count; u++)
        {
            var text = turn.Units[u];
            if (text.TextHighlighters.Count > 0) text.TextHighlighters.Clear();
            if (here is null) continue;
            var others = new TextHighlighter { Background = Themes.Brush(contrast ? "DeckAccentBrush" : "DeckFindBrush") };
            if (contrast) others.Foreground = Themes.Brush("DeckAccentTextBrush");
            var now = new TextHighlighter { Background = Themes.Brush("DeckAccentBrush"), Foreground = Themes.Brush("DeckAccentTextBrush") };
            foreach (var k in here)
            {
                var m = matches[k];
                if (m.Unit != u) continue;
                (k == current ? now : others).Ranges.Add(new TextRange { StartIndex = m.Start, Length = m.Length });
            }
            if (others.Ranges.Count > 0) text.TextHighlighters.Add(others);
            if (now.Ranges.Count > 0) text.TextHighlighters.Add(now);
        }
    }
}

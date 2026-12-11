using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace ClaudeDeck.App.Sessions;

/// <summary>
/// The Sessions view: the list of sessions by lane, and the selected one in full. A session of
/// Claude Deck's own shows Claude Code's interface in the terminal pane; one started elsewhere,
/// or ended with no screen left, shows its conversation read from the transcript.
/// </summary>
public sealed partial class SessionsView : UserControl
{
    private static readonly string[] LaneOrder = ["needs-you", "working", "idle", "ended"];
    private const double DefaultListWidth = 280, MinListWidth = 220, MaxListWidth = 420, RailWidth = 56;

    /// <summary>The least room the session pane keeps, in effective pixels: the header's lamp, primary button and More, with a little of the title.</summary>
    private const double MinSessionWidth = 380;

    /// <summary>Raised when the least width this view needs changes.</summary>
    public event Action? LayoutChanged;

    /// <summary>The narrowest this view can be laid out without clipping the session pane, in effective pixels.</summary>
    public double MinViewWidth => (state.RailCollapsed ? RailWidth : MinListWidth) + Splitter.Width + MinSessionWidth;

    private readonly ObservableCollection<LaneGroup> lanes = [];
    private readonly Dictionary<string, SessionRow> rows = [];
    private readonly TerminalPane terminal;
    private readonly UiState state = UiState.Load();
    private IReadOnlyList<SessionView> sessions = [];
    private string? selectedId;
    private string? transcriptShown;
    private bool syncing;
    private bool terminalFocused;
    private double dragFrom;

    /// <summary>How many sessions need the person and how many are working, for the badge and the taskbar icon.</summary>
    public event Action<int, int>? CountsChanged;

    /// <summary>Show the files this session's conversation changed: its session id and title.</summary>
    public event Action<string, string>? ChangesWanted;

    /// <summary>Something to tell the person in passing, with (optionally) one thing they can do about it.</summary>
    public event Action<string, string?, Action?>? Notice;

    /// <summary>Something that went wrong, told as an error notice.</summary>
    public event Action<string>? ErrorNotice;

    /// <summary>A key the window keeps for itself was pressed in the terminal.</summary>
    public event Action<string>? Shortcut;

    public TerminalPane Terminal => terminal;

    /// <summary>Claude Code has the keyboard.</summary>
    public bool TerminalHasFocus => terminalFocused;

    public SessionsView()
    {
        InitializeComponent();
        terminal = new TerminalPane(Deck.Terminals);
        TerminalHost.Child = terminal;
        terminal.Shortcut += key => Shortcut?.Invoke(key);
        terminal.Notice += (message, action, run) => Notice?.Invoke(message, action, run);
        terminal.DropError += message => ErrorNotice?.Invoke(message);
        // The person typing in the terminal takes over from whatever dialog a menu command opened.
        terminal.UserInput += id =>
        {
            pickerOpen.Remove(id);
            autoEnd.NoteInput(id, Clock.Now()); // an idle session that is typed into is not idle any more
        };
        terminal.TerminalFocusChanged += focused =>
        {
            terminalFocused = focused;
            // Whose keys these are: Claude Code's while the bar is lit, the window's otherwise.
            ShowFocusBar();
        };

        InitInsights();
        Header.SizeChanged += (_, _) => UpdateHeaderFit();
        // The list gives up width before the session pane drops below its floor.
        SizeChanged += (_, _) => ApplyListWidth();

        LaneSource.Source = lanes;
        List.ItemsSource = LaneSource.View;
        ApplyListWidth();

        Splitter.DragStarted += () => dragFrom = state.ListWidth;
        Splitter.Dragged += delta =>
        {
            if (state.RailCollapsed) return;
            state.ListWidth = Math.Clamp(dragFrom + delta, MinListWidth, MaxListWidth);
            ApplyListWidth();
            state.Save();
        };
        Splitter.Reset += () =>
        {
            state.ListWidth = DefaultListWidth;
            ApplyListWidth();
            state.Save();
        };

        var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Deck.Live.Changed += changed => ui.TryEnqueue(() => Sync(changed));
        // A tag renamed or recolored: the rows and the header show it at once. The event is
        // static, so the view listens only while it is in the window.
        void OnTagsChanged() => ui.TryEnqueue(() => Sync(sessions));
        Loaded += (_, _) =>
        {
            Tags.Changed -= OnTagsChanged;
            Tags.Changed += OnTagsChanged;
            ApplyLook();
            Sync(Deck.Live.Sessions);
        };
        Unloaded += (_, _) => Tags.Changed -= OnTagsChanged;
        ActualThemeChanged += (_, _) =>
        {
            ApplyLook();
            Sync(sessions);
        };
        // "2m" turns into "3m" with nothing else changing.
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        clock.Tick += (_, _) => Sync(sessions);
        clock.Start();
    }

    // ---- the list ------------------------------------------------------------------------------
    private void Sync(IReadOnlyList<SessionView> latest)
    {
        sessions = latest;
        // A dialog opened by a command is over once the session leaves idle or ends.
        pickerOpen.RemoveWhere(id => sessions.FirstOrDefault(x => x.Id == id) is not { State: "running", Status: "idle" });
        var theme = ActualTheme;
        var wide = !state.RailCollapsed;
        var filter = FilterBox.Text.Trim();
        var shown = sessions.Where(s => Matches(s, filter)).ToList();

        foreach (var session in shown)
        {
            if (!rows.TryGetValue(session.Id, out var row)) rows[session.Id] = row = new SessionRow(session);
            row.Update(session, theme, wide);
        }
        var wanted = LaneOrder.ToDictionary(lane => lane, lane => Ordered(shown.Where(s => s.Lane == lane)).Select(s => rows[s.Id]).ToList());

        syncing = true;
        try
        {
            // Out of where they no longer belong first, so no row is ever in two lanes at once.
            foreach (var group in lanes.ToList())
            {
                foreach (var row in group.Where(r => !wanted[group.Lane].Contains(r)).ToList()) group.Remove(row);
                if (wanted[group.Lane].Count == 0) lanes.Remove(group);
            }
            foreach (var lane in LaneOrder.Where(l => wanted[l].Count > 0))
            {
                var group = lanes.FirstOrDefault(g => g.Lane == lane);
                if (group is null)
                {
                    group = new LaneGroup(lane);
                    lanes.Insert(lanes.Count(g => Array.IndexOf(LaneOrder, g.Lane) < Array.IndexOf(LaneOrder, lane)), group);
                }
                for (var i = 0; i < wanted[lane].Count; i++)
                {
                    var row = wanted[lane][i];
                    if (i < group.Count && group[i] == row) continue;
                    group.Remove(row);
                    group.Insert(i, row);
                }
            }
            foreach (var id in rows.Keys.Where(id => shown.All(s => s.Id != id)).ToList()) rows.Remove(id);

            if (selectedId is null || !rows.ContainsKey(selectedId)) selectedId = lanes.FirstOrDefault()?.FirstOrDefault()?.Id;
            var selected = selectedId is null ? null : rows[selectedId];
            if (!ReferenceEquals(List.SelectedItem, selected)) List.SelectedItem = selected;
        }
        finally
        {
            syncing = false;
        }

        var needsYou = sessions.Count(s => s.Lane == "needs-you");
        var working = sessions.Count(s => s.Lane == "working");
        Summary.Text = sessions.Count == 0 ? "" : string.Join(" · ", new[]
        {
            needsYou > 0 ? $"{needsYou} need{(needsYou == 1 ? "s" : "")} you" : null,
            working > 0 ? $"{working} working" : null,
            needsYou + working == 0 ? $"{sessions.Count} session{(sessions.Count == 1 ? "" : "s")}" : null,
        }.Where(part => part is not null));
        CountsChanged?.Invoke(needsYou, working);
        if (awaited is { } wanting && rows.ContainsKey(wanting.Id)) Select(wanting.Id, wanting.Focus);
        else ShowSelected();
        RunAutoEnd();
    }

    private static bool Matches(SessionView s, string filter) =>
        filter == "" || new[] { s.Name, s.Title, s.Cwd, s.GitBranch, s.LastPrompt, s.SessionId }.Any(text => text?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>Within a lane: Claude Deck's own first; waiting ones longest first, the rest as the sort box says.</summary>
    private IEnumerable<SessionView> Ordered(IEnumerable<SessionView> lane)
    {
        var own = lane.OrderBy(s => s.IsExternal);
        return sort switch
        {
            1 => own.ThenBy(s => s.Name != "" ? s.Name : s.Title ?? s.Cwd, StringComparer.OrdinalIgnoreCase),
            2 => own.ThenBy(s => s.Cwd, StringComparer.OrdinalIgnoreCase),
            _ => own.ThenBy(s => s.Lane == "needs-you" ? s.StatusSince ?? 0 : -(s.StatusSince ?? 0)),
        };
    }

    private SessionView? Selected => selectedId is null ? null : sessions.FirstOrDefault(s => s.Id == selectedId);

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing || List.SelectedItem is not SessionRow row) return;
        // Arrow keys change what is shown and stay in the list; a click or Enter goes into it.
        selectedId = row.Id;
        ShowSelected();
    }

    private void OnRowClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SessionRow row) return;
        Select(row.Id, focus: true);
    }

    private void OnListKey(object sender, KeyRoutedEventArgs e)
    {
        // Delete is the trash can's key: the selected row's, when it has one.
        if (e.Key == VirtualKey.Delete && Selected is { } doomed && RowTrash.For(doomed) != TrashKind.None)
        {
            e.Handled = true;
            _ = TrashAndRefocus(doomed.Id, refocus: true);
            return;
        }
        // On the trash can itself, Enter presses it.
        if (e.Key != VirtualKey.Enter || e.OriginalSource is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase || Selected is not { } s) return;
        e.Handled = true;
        if (s.State != "running" && !s.IsExternal) OnPrimary(sender, e);
        else FocusSurface();
    }

    // ---- the row's trash can -------------------------------------------------------------------
    /// <summary>The row an element of the list belongs to (the row container and everything in it carry the row as their data).</summary>
    private static SessionRow? RowOf(object? source) => (source as FrameworkElement)?.DataContext as SessionRow;

    // The trash can follows a mouse or pen over the row. A touch has no hover, and a tap on a row selects it first.
    private void OnListPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch && RowOf(e.OriginalSource) is { } row) row.Hover = true;
    }

    private void OnListPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (RowOf(e.OriginalSource) is { } row) row.Hover = false;
    }

    private void OnListGotFocus(object sender, RoutedEventArgs e)
    {
        if (RowOf(e.OriginalSource) is { } row) row.Focused = true;
    }

    private void OnListLostFocus(object sender, RoutedEventArgs e)
    {
        // Focus moving from the row to its trash can (or back) is still focus inside the row: ask once it has settled.
        if (RowOf(e.OriginalSource) is not { } row) return;
        DispatcherQueue.TryEnqueue(() =>
            row.Focused = FocusManager.GetFocusedElement(XamlRoot) is DependencyObject now && ReferenceEquals(RowOf(now), row));
    }

    /// <summary>A click on the trash can is the whole action: it neither selects the row nor starts anything else.</summary>
    private void OnTrashTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private async void OnTrashClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        await TrashAndRefocus(row.Id, refocus: (sender as Control)?.FocusState == FocusState.Keyboard);
    }

    /// <summary>The row's trash can, and the keyboard back in the list when it was used from the keyboard (the row it was on is gone).</summary>
    private async Task TrashAndRefocus(string id, bool refocus)
    {
        await TrashRow(id);
        if (refocus) FocusList();
    }

    /// <summary>Sessions whose trash can was used and have not left the list yet, so a second press does nothing.</summary>
    private readonly HashSet<string> trashing = [];

    /// <summary>
    /// What the row's trash can does, for the session as it is now (not as the row was drawn): an ended
    /// session is removed from the list; an idle one of Claude Deck's own is ended and removed.
    /// </summary>
    private async Task TrashRow(string id)
    {
        if (sessions.FirstOrDefault(x => x.Id == id) is not { } s || !trashing.Add(id)) return;
        try
        {
            switch (RowTrash.For(s))
            {
                case TrashKind.Remove:
                    RemoveSession(s);
                    break;
                case TrashKind.EndAndRemove:
                    await EndAndRemove(s);
                    break;
            }
        }
        finally
        {
            trashing.Remove(id);
        }
    }

    /// <summary>
    /// An idle session of Claude Deck's own, ended and taken off the list. Ending a session keeps it listed
    /// under Ended; ending it with <c>remove</c> lets the terminal go once Claude Code has exited, so the
    /// session's id is gone afterwards. That is why the toast's Resume starts the conversation again from
    /// its id, in History, instead of resuming the listed session as End's toast does.
    /// </summary>
    private async Task EndAndRemove(SessionView s)
    {
        var title = rows.GetValueOrDefault(s.Id)?.Title ?? "this session";
        try
        {
            await Deck.Terminals.End(s.Id, remove: true);
        }
        catch (UserError) { return; /* it left the list meanwhile */ }
        if (!RowTrash.HasConversation(s) || s.SessionId is not { } conversation)
        {
            Notice?.Invoke($"Ended and removed \"{title}\".", null, null);
            return;
        }
        Notice?.Invoke($"Ended and removed \"{title}\". Its conversation is in History.", "Resume", () => Try(() =>
            Select(Deck.Terminals.Create(new LaunchOptions { Cwd = s.Cwd ?? "", Mode = "resume", ResumeId = conversation, Name = s.Name, Color = s.Color }).Id, focus: true)));
    }

    private void OnRowContainer(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        // A recycled container is about to show another row: whatever the pointer was doing on this one is over.
        if (args.InRecycleQueue)
        {
            if (args.Item is SessionRow old) old.Hover = false;
            return;
        }
        if (args.Item is not SessionRow row) return;
        AutomationProperties.SetName(args.ItemContainer, row.Narration);
        // In the lamps-only rail this is all the text a row has.
        ToolTipService.SetToolTip(args.ItemContainer, row.Narration);
    }

    private void OnFilterChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Sync(sessions);

    private int sort;

    private void OnSortChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioMenuFlyoutItem { Tag: string tag } item) return;
        sort = int.Parse(tag);
        ToolTipService.SetToolTip(SortButton, $"Sort: {item.Text.ToLowerInvariant()}");
        Sync(sessions);
    }

    private void OnClearAll(object sender, RoutedEventArgs e) => _ = ClearEnded();

    private void OnClearFilter(object sender, RoutedEventArgs e)
    {
        FilterBox.Text = "";
        Sync(sessions);
    }

    private void OnChanges(object sender, RoutedEventArgs e)
    {
        if (Selected is { SessionId: { } id } s) ChangesWanted?.Invoke(id, rows.GetValueOrDefault(s.Id)?.Title ?? "Session");
    }

    private bool billingBlocked;

    /// <summary>The billing guard is refusing sessions: New session says so, and waits.</summary>
    public void SetBillingBlocked(bool blocked)
    {
        billingBlocked = blocked;
        NewButton.IsEnabled = EmptyStart.IsEnabled = EmptyQuick.IsEnabled = !blocked;
        ToolTipService.SetToolTip(NewButton, blocked ? "Blocked by the billing guard. See the banner above." : "New session (Ctrl+N)");
    }

    private (string Id, bool Focus)? awaited;

    public void Select(string id, bool focus)
    {
        if (!rows.ContainsKey(id) && FilterBox.Text != "")
        {
            FilterBox.Text = ""; // it may be filtered out
            Sync(sessions);
        }
        if (!rows.ContainsKey(id))
        {
            // Just started: it is picked as soon as the list has it.
            awaited = (id, focus);
            Deck.Live.Poke(0);
            return;
        }
        awaited = null;
        selectedId = id;
        syncing = true;
        List.SelectedItem = rows[id];
        syncing = false;
        ShowSelected();
        if (focus) FocusSurface();
    }

    /// <summary>The next or previous session down the list, and into it.</summary>
    public void SelectNext(int step)
    {
        var order = lanes.SelectMany(group => group).Select(row => row.Id).ToList();
        if (order.Count == 0) return;
        var at = selectedId is null ? -1 : order.IndexOf(selectedId);
        Select(order[((at + step) % order.Count + order.Count) % order.Count], focus: true);
    }

    // ---- the selected session ------------------------------------------------------------------
    private void ShowSelected()
    {
        // The selected row shows its trash can.
        foreach (var r in rows.Values) r.Selected = r.Id == selectedId;
        var s = Selected;
        var none = s is null;
        Header.Visibility = FactsRow.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        if (none)
        {
            var filtered = sessions.Count > 0;
            EmptyTitle.Text = filtered ? "No sessions match the filter" : "No active sessions";
            EmptyText.Visibility = EmptyStart.Visibility = EmptyQuick.Visibility = filtered ? Visibility.Collapsed : Visibility.Visible;
            EmptyClear.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
            TerminalHost.Visibility = Transcript.Visibility = Visibility.Collapsed;
            Strip.IsOpen = false;
            insightsSession = null;
            ApplyInspector();
            terminal.Show(null);
            return;
        }

        var row = rows.GetValueOrDefault(s!.Id) ?? new SessionRow(s);
        var running = s.State == "running";
        HeaderLamp.Lane = row.Lamp;
        NameText.Text = row.Title;
        // The tag, by name as well as color. A session started elsewhere has none to show.
        TagChip.Visibility = s.IsExternal ? Visibility.Collapsed : Visibility.Visible;
        TagSwatch.Background =Deck.TagBrush(s.Color, ActualTheme);
        TagName.Text = Tags.NameOf(s.Color);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TagChip, $"Tag: {Tags.NameOf(s.Color)}. Choose to change it.");
        StatusLine.Text = string.Join(" · ", new[] { row.StatusText, s.Status == "waiting" ? s.WaitingFor : null, s.IsExternal ? "Outside, read-only" : null, row.Since }.Where(t => !string.IsNullOrEmpty(t)));

        var canResume = !s.IsExternal && !running && s.SessionId is not null;
        var canContinue = s.IsExternal && s.SessionId is not null;
        PrimaryButton.Visibility = canResume || canContinue ? Visibility.Visible : Visibility.Collapsed;
        PrimaryButton.Content = s.IsExternal ? "Continue here" : s.State == "failed" ? "Retry" : "Resume session";
        ChangesButton.IsEnabled = s.SessionId is not null;
        ToolTipService.SetToolTip(ChangesButton, s.SessionId is null ? "Starts once Claude has a conversation." : "The files this session changed, turn by turn");
        ToolTipService.SetToolTip(PrimaryButton, s.IsExternal ? "End it where it runs and carry the conversation on in this window" : null);
        wantEnd = running;
        wantRemove = !running && !s.IsExternal;
        ShowHeaderButtons();
        FolderButton.IsEnabled = !string.IsNullOrEmpty(s.Cwd);
        FactsRow.Visibility = state.DetailsHidden ? Visibility.Collapsed : Visibility.Visible;
        ShowFacts(s);

        // The screen when there is one to show; otherwise the conversation, read from its transcript.
        var screen = !s.IsExternal && (running || s.Screen);
        TerminalHost.Visibility = screen ? Visibility.Visible : Visibility.Collapsed;
        Transcript.Visibility = screen ? Visibility.Collapsed : Visibility.Visible;
        terminal.Show(screen ? s.Id : null);
        if (!screen) ShowTranscript(s);
        else if (transcriptShown is not null)
        {
            transcriptShown = transcriptSession = null;
            Transcript.Reset();
        }

        var (message, severity) = s switch
        {
            { State: "failed" } => (s.LaunchError ?? "The terminal didn't start.", InfoBarSeverity.Error),
            { IsExternal: true } => ("Started outside Claude Deck. This is its conversation so far, read-only.", InfoBarSeverity.Informational),
            { State: "exited", Note: { Length: > 0 } note } => (note, InfoBarSeverity.Informational),
            { State: "exited" } => (s.ExitCode is > 0 ? $"Claude Code ended with exit code {s.ExitCode}." : "Claude Code ended." + (s.UserTurns == 0 ? " No prompt was sent, so there is no conversation to resume or keep in History." : ""), InfoBarSeverity.Informational),
            _ => ("", InfoBarSeverity.Informational),
        };
        Strip.Message = message;
        Strip.Severity = severity;
        Strip.IsOpen = message != "";
        // The names and status above changed the room the bar has; check once the layout has settled.
        DispatcherQueue.TryEnqueue(UpdateHeaderFit);
    }

    // ---- the header's buttons: shown, or in the More menu when they don't fit ------------------------
    private bool wantEnd, wantRemove;

    /// <summary>The header buttons the More menu offers when they are hidden for lack of room.</summary>
    [Flags]
    private enum HeaderParts { None = 0, Folder = 1, Changes = 2, EndOrRemove = 4, All = Folder | Changes | EndOrRemove }

    /// <summary>The buttons hidden so far, in the order they go: Open folder, then Changes, then End session or Remove.</summary>
    private HeaderParts hidden = HeaderParts.None;

    private static readonly HeaderParts[] HideSteps = [HeaderParts.None, HeaderParts.Folder, HeaderParts.Folder | HeaderParts.Changes, HeaderParts.All];

    /// <summary>The buttons the session calls for, minus the ones hidden for lack of room (More offers those).</summary>
    private void ShowHeaderButtons()
    {
        FolderButton.Visibility = hidden.HasFlag(HeaderParts.Folder) ? Visibility.Collapsed : Visibility.Visible;
        ChangesButton.Visibility = hidden.HasFlag(HeaderParts.Changes) ? Visibility.Collapsed : Visibility.Visible;
        var end = !hidden.HasFlag(HeaderParts.EndOrRemove);
        EndButton.Visibility = wantEnd && end ? Visibility.Visible : Visibility.Collapsed;
        RemoveButton.Visibility = wantRemove && end ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The title is kept at least this wide (or as wide as it is) before buttons go to More.</summary>
    private const double MinTitleWidth = 220;

    /// <summary>The status text is dropped below this width, where it would be a stub.</summary>
    private const double MinStatusWidth = 48;

    /// <summary>How much of a long header the status text keeps before the title takes the rest.</summary>
    private const double StatusShare = 130;

    /// <summary>
    /// Lays the header out in the width it has: the lamp, the primary button and the command bar keep
    /// their own widths, buttons go to the More menu one at a time while the title would be squeezed
    /// below <see cref="MinTitleWidth"/>, then the status text and the title trim with an ellipsis
    /// into what is left. Everything is worked out from the header's own width, so a pass gives the
    /// same answer every time and nothing flips back and forth.
    /// </summary>
    private void UpdateHeaderFit()
    {
        if (Header.Visibility != Visibility.Visible) return;
        var total = Header.ActualWidth - Header.Padding.Left - Header.Padding.Right;
        if (total <= 0) return; // not laid out yet; the header's SizeChanged comes after it is
        var gap = Header.ColumnSpacing;
        var unlimited = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        double Natural(FrameworkElement e)
        {
            e.Measure(unlimited);
            return e.Visibility == Visibility.Visible ? e.DesiredSize.Width : 0;
        }

        HeaderBar.DefaultLabelPosition = CommandBarDefaultLabelPosition.Right;
        var fixedWidth = Natural(HeaderLamp) + Natural(PrimaryButton) + 4 * gap;
        NameBox.MinWidth = MinTitleWidth;
        var renaming = NameBox.Visibility == Visibility.Visible;
        var title = renaming ? Math.Max(NameBox.MinWidth, Natural(NameBox)) : Natural(NameText);
        TagChip.Visibility = Selected is { IsExternal: false } ? Visibility.Visible : Visibility.Collapsed;
        var tag = Natural(TagChip);
        var status = Natural(StatusLine);
        var infoGap = 10.0; // the spacing between the tag and the status text, in the info cell's own grid
        var floor = Math.Min(title, MinTitleWidth) + tag + infoGap;

        // Each step hides one more button; the first step whose bar leaves the title its floor wins.
        var chosen = HideSteps[^1];
        var bar = 0.0;
        foreach (var step in HideSteps)
        {
            hidden = step;
            ShowHeaderButtons();
            bar = Natural(HeaderBar);
            if (fixedWidth + bar + floor <= total) { chosen = step; break; }
        }
        hidden = chosen;
        ShowHeaderButtons();
        bar = Natural(HeaderBar);
        // Every button in More and still too wide: More shows its icon alone.
        if (fixedWidth + bar + floor > total)
        {
            HeaderBar.DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed;
            bar = Natural(HeaderBar);
        }
        // With every button already in More and still no room for the title, the tag chip goes too
        // (the More menu has the Tag item).
        if (fixedWidth + bar + floor > total && tag > 0)
        {
            TagChip.Visibility = Visibility.Collapsed;
            tag = 0;
        }

        // The room for the title, tag and status: the title keeps most of it, the status text gets
        // what remains (at least a stub's worth, or it goes), and the title trims into its share.
        var room = Math.Max(0, total - fixedWidth - bar);
        var titleWidth = Math.Clamp(room - tag - infoGap - Math.Min(status, StatusShare), Math.Min(title, MinTitleWidth), title);
        titleWidth = Math.Min(titleWidth, Math.Max(0, room - tag - infoGap));
        // The rename box shrinks with its column instead of being clipped by it.
        if (renaming) NameBox.MinWidth = Math.Min(MinTitleWidth, Math.Max(40, titleWidth));
        var statusWidth = Math.Clamp(room - titleWidth - tag - infoGap, 0, status);
        if (statusWidth < status && statusWidth < MinStatusWidth) statusWidth = 0;
        NameColumn.Width = new GridLength(Math.Ceiling(titleWidth) + (titleWidth >= title ? 1 : 0));
        InfoColumn.Width = new GridLength(tag + infoGap + statusWidth + (statusWidth >= status ? 1 : 0));
    }

    private void ShowFacts(SessionView s)
    {
        if (!FactsChanged(s)) return;
        Facts.Children.Clear();
        AddSubagentsFact(s);
        void Fact(string label, string? value, bool code = false, string? copy = null)
        {
            if (string.IsNullOrEmpty(value)) return;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            panel.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["DeckLaneHeaderStyle"], VerticalAlignment = VerticalAlignment.Center });
            var text = new TextBlock { Text = value, Style = (Style)Application.Current.Resources[code ? "DeckCodeStyle" : "DeckCaptionStyle"], VerticalAlignment = VerticalAlignment.Center };
            if (copy is null) panel.Children.Add(text);
            else
            {
                var button = new HyperlinkButton { Content = text, Padding = new Thickness(2, 0, 2, 0) };
                ToolTipService.SetToolTip(button, $"Copy {label.ToLowerInvariant()}");
                AutomationProperties.SetName(button, $"Copy {label.ToLowerInvariant()} {value}");
                button.Click += (_, _) => Deck.Copy(copy);
                panel.Children.Add(button);
            }
            Facts.Children.Add(panel);
        }
        Fact("Folder", s.Cwd, code: true, copy: s.Cwd);
        Fact("Branch", s.GitBranch, code: true);
        Fact("ID", s.SessionId?[..8], code: true, copy: s.SessionId);
        Fact("Model", s.Model, code: true);
        AddContextFact(s);
        Fact("Cost", s.CostUSD is { } cost ? $"${cost:0.00}" : null);
        AddTokensFact(s);
        Fact("Prompts", s.UserTurns > 0 ? s.UserTurns.ToString() : null);
    }

    /// <summary>Into the selected session: Claude Code's keyboard when it has a screen, its main button otherwise.</summary>
    public void FocusSurface()
    {
        if (TerminalHost.Visibility == Visibility.Visible && Selected is { State: "running" }) terminal.FocusTerminal();
        else if (PrimaryButton.Visibility == Visibility.Visible) PrimaryButton.Focus(FocusState.Keyboard);
        else FocusList();
    }

    public void FocusList()
    {
        if (List.SelectedItem is not null && List.ContainerFromItem(List.SelectedItem) is Control container) container.Focus(FocusState.Keyboard);
        else List.Focus(FocusState.Keyboard);
    }

    /// <summary>Alt+1 on Sessions: out of the terminal to the list, and back.</summary>
    public void ToggleTerminalFocus()
    {
        if (terminalFocused) FocusList();
        else FocusSurface();
    }

    public void FocusFilter()
    {
        if (state.RailCollapsed) OnToggleRail(this, new RoutedEventArgs());
        FilterBox.Focus(FocusState.Keyboard);
    }

    // ---- actions -------------------------------------------------------------------------------
    private void Try(Action action)
    {
        try
        {
            ErrorBar.IsOpen = false;
            action();
        }
        catch (UserError error)
        {
            ErrorBar.Message = error.Message;
            ErrorBar.IsOpen = true;
        }
    }

    private async void OnNewSession(object sender, RoutedEventArgs e) => await NewSession();

    private async void OnNewSplit(SplitButton sender, SplitButtonClickEventArgs e) => await NewSession();

    public async Task NewSession()
    {
        if (billingBlocked) return;
        var dialog = new NewSessionDialog(sessions);
        var wasInTerminal = terminalFocused;
        if (await Ui.Show(dialog, this) == ContentDialogResult.Primary && dialog.Created is { } id) Select(id, focus: true);
        else if (wasInTerminal) FocusSurface();
    }

    private void OnQuickStart(object sender, RoutedEventArgs e) => QuickStart();

    /// <summary>A session in the default folder, with nothing asked.</summary>
    public void QuickStart() => Try(() =>
    {
        if (billingBlocked) return;
        Select(Deck.Terminals.Create(new LaunchOptions { Cwd = Prefs.Load().Text("defaultFolder") }).Id, focus: true);
    });

    private async void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } s) return;
        if (s.IsExternal)
        {
            await ContinueHere(s);
            return;
        }
        Try(() =>
        {
            Deck.Terminals.Resume(s.Id);
            Deck.Live.Poke(0);
            FocusSurface();
        });
    }

    /// <summary>A session started elsewhere: ended there, and its conversation carried on in this window.</summary>
    private async Task ContinueHere(SessionView s)
    {
        if (s.SessionId is null || s.ClaudePid is not { } pid) return;
        var title = rows.GetValueOrDefault(s.Id)?.Title ?? "this session";
        if (!await Ui.Confirm(this, $"Continue \"{title}\" here?",
                "This ends Claude Code where it is running now, then resumes the same conversation in this window. If Claude is in the middle of a task there, that task stops.", "Continue here")) return;
        Try(() =>
        {
            // Everything that could refuse the new session is checked before the old one is ended.
            Launch.Preflight(new LaunchOptions { Cwd = s.Cwd ?? "", Mode = "resume", ResumeId = s.SessionId });
            Live.EndOutside(pid, s.ProcStart);
            var color = HistoryFolders.ColorOf(s.SessionId);
            Select(Deck.Terminals.Create(new LaunchOptions { Cwd = s.Cwd ?? "", Mode = "resume", ResumeId = s.SessionId, Name = s.Name, Color = color }).Id, focus: true);
        });
    }

    private async void OnEnd(object sender, RoutedEventArgs e) => await EndSelected();

    private async Task EndSelected()
    {
        if (Selected is not { State: "running" } s) return;
        var title = rows.GetValueOrDefault(s.Id)?.Title ?? "this session";
        if (s.IsExternal)
        {
            if (s.ClaudePid is not { } pid) return;
            if (!await Ui.Confirm(this, $"End \"{title}\"?", "It was started outside Claude Deck, so it is ended at once, as closing its terminal would. Its conversation stays in History.", "End session")) return;
            Try(() => Live.EndOutside(pid, s.ProcStart));
            Deck.Live.Poke(0);
            return;
        }
        if (s.Status == "busy" && !await Ui.Confirm(this, $"End \"{title}\" while Claude is working?",
                "Claude is in the middle of a task. Ending sends Ctrl+C so the transcript is saved, and keeps the session under Ended so you can resume it.", "End session")) return;
        try
        {
            await Deck.Terminals.End(s.Id);
            // Ended without asking, so it can be taken back.
            if (s.Status != "busy" && s.SessionId is not null)
                Notice?.Invoke($"Ended \"{title}\".", "Resume", () => Try(() => Deck.Terminals.Resume(s.Id)));
        }
        catch (UserError) { /* it left the list meanwhile */ }
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Selected is { } s) RemoveSession(s);
    }

    /// <summary>An ended session of Claude Deck's own, off the list; its conversation stays in History. The header, the row menu and the row's trash can all do this.</summary>
    private void RemoveSession(SessionView s)
    {
        if (s is { IsExternal: false } && s.State != "running") Try(() => _ = Deck.Terminals.End(s.Id, remove: true));
    }

    /// <summary>Ctrl+W: end the selected session if it runs, take it off the list if it has ended.</summary>
    public async Task EndOrRemoveSelected()
    {
        if (Selected is not { IsExternal: false } s) return;
        if (s.State == "running") await EndSelected();
        else OnRemove(this, new RoutedEventArgs());
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) => Deck.OpenFolder(Selected?.Cwd);

    private void ToggleDetails()
    {
        state.DetailsHidden = !state.DetailsHidden;
        state.Save();
        ShowSelected();
    }

    /// <summary>
    /// The More menu: the header's buttons when they don't fit, the session's items, then the details
    /// strip under the header, shown or hidden. (The main button stays in the header, so it isn't repeated.)
    /// </summary>
    private void OnMoreOpening(object? sender, object e)
    {
        MoreMenu.Items.Clear();
        if (Selected is not { } s) return;
        FillMenu(MoreMenu.Items, s, hide: hidden, primary: false);
        MoreMenu.Items.Add(new MenuFlyoutSeparator());
        // The inspector stays reachable when "Hide details" has taken the facts row (and its pill) away.
        var count = insightsSession == s.Id ? subagents.Count : 0;
        MoreMenu.Items.Add(Ui.MenuItem(inspectorOpen ? "Hide subagents" : count > 0 ? $"Subagents ({count})" : "Subagents", ToggleInspector, glyph: ""));
        MoreMenu.Items.Add(Ui.MenuItem(state.DetailsHidden ? "Show details" : "Hide details", ToggleDetails, glyph: ""));
    }

    /// <summary>
    /// Right-click (or the Menu key, or Shift+F10) on a row: that session is selected, and a menu
    /// offers what the header offers for it, its buttons first and then the More menu's items.
    /// </summary>
    private void OnRowContext(UIElement sender, ContextRequestedEventArgs args) => Ui.RowMenu(List, args, item =>
    {
        if (item is not SessionRow row) return null;
        Select(row.Id, focus: false);
        if (Selected is not { } s) return null;
        var menu = new MenuFlyout();
        FillMenu(menu.Items, s, hide: HeaderParts.All);
        return menu;
    });

    /// <summary>A session's menu: the header's buttons when asked for (the row menu), then the More menu's items.</summary>
    private void FillMenu(IList<MenuFlyoutItemBase> items, SessionView s, HeaderParts hide, bool primary = true)
    {
        var own = !s.IsExternal;
        var running = s.State == "running";
        void Item(string text, Action action, bool enabled = true, string? keys = null, string? whyDisabled = null, string? glyph = null) =>
            items.Add(Ui.MenuItem(text, action, enabled, keys, whyDisabled, glyph));
        if (hide != HeaderParts.None)
        {
            if (primary && own && !running && s.SessionId is not null) Item(s.State == "failed" ? "Retry" : "Resume session", () => OnPrimary(this, new RoutedEventArgs()), glyph: "\uE768");
            if (primary && !own && s.SessionId is not null) Item("Continue here", () => OnPrimary(this, new RoutedEventArgs()), glyph: "\uE768");
            if (hide.HasFlag(HeaderParts.EndOrRemove))
            {
                if (running) Item("End session", () => _ = EndSelected(), keys: "Ctrl+W", glyph: "\uE711");
                if (own && !running) Item("Remove from the list", () => OnRemove(this, new RoutedEventArgs()), keys: "Ctrl+W", glyph: "\uE74D");
            }
            if (hide.HasFlag(HeaderParts.Changes)) Item("Changes", () => OnChanges(this, new RoutedEventArgs()), s.SessionId is not null, whyDisabled: "Starts once Claude has a conversation.", glyph: "\uE8AB");
            if (hide.HasFlag(HeaderParts.Folder)) Item("Open folder", () => OnOpenFolder(this, new RoutedEventArgs()), !string.IsNullOrEmpty(s.Cwd), glyph: "\uE8DA");
            items.Add(new MenuFlyoutSeparator());
        }
        const string outside = "Outside sessions can't be renamed or tagged.";
        Item("Rename", BeginRename, own, "F2", outside);
        var tag = new MenuFlyoutSubItem { Text = "Tag", IsEnabled = own };
        if (!own) ToolTipService.SetToolTip(tag, outside);
        foreach (var item in Deck.TagItems(s.Color, ActualTheme, color => SetTag(s, color), this)) tag.Items.Add(item);
        items.Add(tag);
        items.Add(new MenuFlyoutSeparator());
        Item("Copy resume command", () => Deck.Copy(Deck.ResumeCommand(s.SessionId!)), s.SessionId is not null);
        Item("Copy session ID", () => Deck.Copy(s.SessionId!), s.SessionId is not null);
        items.Add(new MenuFlyoutSeparator());
        AddClaudeCodeItems(items, s);
        AddConversationItems(items, s);
        var ended = sessions.Count(x => !x.IsExternal && x.State != "running");
        if (ended > 0)
        {
            items.Add(new MenuFlyoutSeparator());
            Item($"Clear all ended ({ended})", () => _ = ClearEnded());
        }
    }

    // ---- Claude Code's own controls, typed into the session --------------------------------------
    /// <summary>Why Claude Code's slash commands can't be typed into this session right now, or null when they can.</summary>
    private string? ClaudeCodeBlock(SessionView s) =>
        s.IsExternal ? "Only for sessions running in Claude Deck."
        : s.State != "running" ? "Resume the session first."
        : s.Status != "idle" ? "Claude Code takes these while it's idle."
        : sending.Contains(s.Id) ? "A command is being sent to this session."
        : pickerOpen.Contains(s.Id) ? "Finish in Claude Code's open dialog first, then try again."
        : null;

    /// <summary>Sessions with a command being typed in right now, so two can never interleave.</summary>
    private readonly HashSet<string> sending = [];

    /// <summary>Sessions where a command opened a dialog in Claude Code; the items wait until the person types in the terminal or the session's status changes.</summary>
    private readonly HashSet<string> pickerOpen = [];

    /// <summary>The commands that open a dialog (or a picker, without an argument) in Claude Code.</summary>
    private static readonly string[] PickerCommands = ["/plugin", "/mcp", "/config", "/model", "/effort", "/rewind"];

    /// <summary>A model id that is safe to type after "/model ": letters, digits and . _ : / - [ ] only.</summary>
    private static readonly System.Text.RegularExpressions.Regex SafeModelId = new(@"^[A-Za-z0-9][A-Za-z0-9._:/\-\[\]]*$");

    /// <summary>The Model, Effort, Plugins, MCP servers, Config and Rewind items. Each types a slash command into the session's Claude Code.</summary>
    private void AddClaudeCodeItems(IList<MenuFlyoutItemBase> items, SessionView s)
    {
        var why = ClaudeCodeBlock(s);
        var ok = why is null;
        // WinUI 3 shows no tooltip on a disabled menu item, so the reason is a line of its own above the group.
        if (!ok) items.Add(Ui.MenuItem($"Claude Code: {why}", () => { }, enabled: false));

        MenuFlyoutSubItem Sub(string text, string choose, IEnumerable<(string Label, string Command)> choices, IEnumerable<(string Label, string Command)>? more = null)
        {
            var sub = new MenuFlyoutSubItem { Text = text, IsEnabled = ok };
            if (!ok) ToolTipService.SetToolTip(sub, why);
            foreach (var (label, command) in choices) sub.Items.Add(Ui.MenuItem(label, () => SendToClaude(s, command)));
            if (more is not null && more.Any())
            {
                sub.Items.Add(new MenuFlyoutSeparator());
                foreach (var (label, command) in more) sub.Items.Add(Ui.MenuItem(label, () => SendToClaude(s, command)));
            }
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(Ui.MenuItem("Choose in Claude Code...", () => SendToClaude(s, choose)));
            return sub;
        }

        // The same choices as the New session dialog: the aliases, then the exact versions Claude Code lists.
        var aliases = Launch.ModelAliases.ToList();
        var resolved = Models.Load().Models.Select(m => m.ResolvedModel).Where(id => id != "" && SafeModelId.IsMatch(id)).Except(aliases).Distinct().ToList();
        items.Add(Sub(string.IsNullOrEmpty(s.Model) ? "Model" : $"Model ({s.Model})", "/model", aliases.Select(m => (m, $"/model {m}")), resolved.Select(m => (m, $"/model {m}"))));
        items.Add(Sub("Effort", "/effort", Launch.Efforts.Select(e => (e, $"/effort {e}")).Append(("auto", "/effort auto"))));
        items.Add(Ui.MenuItem("Plugins...", () => SendToClaude(s, "/plugin"), ok, whyDisabled: why));
        items.Add(Ui.MenuItem("MCP servers...", () => SendToClaude(s, "/mcp"), ok, whyDisabled: why));
        items.Add(Ui.MenuItem("Config...", () => SendToClaude(s, "/config"), ok, whyDisabled: why));
        items.Add(Ui.MenuItem("Compact", () => _ = CompactAsync(s), ok, whyDisabled: why));
        items.Add(Ui.MenuItem("Rewind...", () => SendToClaude(s, "/rewind"), ok, whyDisabled: why));
    }

    /// <summary>
    /// Types a slash command into the session's Claude Code, which is the one place the rules for that live.
    /// Only while the session runs here and sits idle (a command sent mid-turn waits for the turn to end).
    /// One Ctrl+C first: with nothing running it clears the prompt box, and the cleared draft comes back
    /// with Up; a second press would exit. Never Esc (Esc Esc on an empty prompt opens the rewind menu)
    /// and never Ctrl+S (it restores an old stash).
    /// </summary>
    private async void SendToClaude(SessionView s, string command) => await SendToClaudeAsync(s, command);

    /// <summary>
    /// <see cref="SendToClaude"/>, telling whether the command was typed in. An automatic one (the
    /// auto end's /compact) is not the person's doing: a refusal goes to the log instead of the error
    /// bar, and the keyboard focus stays where it is.
    /// </summary>
    private async Task<bool> SendToClaudeAsync(SessionView s, string command, bool automatic = false)
    {
        void Refuse(string message)
        {
            if (automatic)
            {
                Log.Write($"Auto end: {command} was not typed into {s.Id}: {message}");
                return;
            }
            ErrorBar.Message = message;
            ErrorBar.IsOpen = true;
        }
        if (command.Any(char.IsControl)) { Refuse("That command has characters that can't be typed into Claude Code."); return false; }
        var now = sessions.FirstOrDefault(x => x.Id == s.Id) ?? s; // it may have changed since the menu opened
        if (ClaudeCodeBlock(now) is { } why) { Refuse(why); return false; }
        sending.Add(s.Id);
        try
        {
            if (!automatic) ErrorBar.IsOpen = false;
            var begun = Clock.Now();
            Deck.Terminals.Write(s.Id, "\u0003");
            await Task.Delay(150);
            // The session may have gone busy, asked for a permission or ended while the delay ran.
            now = sessions.FirstOrDefault(x => x.Id == s.Id) ?? now;
            sending.Remove(s.Id);
            if (ClaudeCodeBlock(now) is { } later) { Refuse(later); return false; }
            // Keys the person typed during the pause are in the prompt now: the command would land behind them.
            if (automatic && autoEnd.TypedSince(s.Id, begun)) { Refuse("something was typed into the session"); return false; }
            sending.Add(s.Id);
            Deck.Terminals.Write(s.Id, command + "\r");
            // A command the person sent is activity too: an idle session they just changed is not idle.
            if (!automatic) autoEnd.NoteInput(s.Id, Clock.Now());
            if (PickerCommands.Contains(command)) pickerOpen.Add(s.Id);
        }
        catch (UserError error)
        {
            Refuse(error.Message);
            return false;
        }
        finally
        {
            sending.Remove(s.Id);
        }
        // After the menu has closed, which would otherwise hand the keyboard back to its button.
        if (!automatic && Selected?.Id == s.Id) FocusSurface();
        return true;
    }

    private void OnTagMenuOpening(object? sender, object e)
    {
        TagMenu.Items.Clear();
        if (Selected is not { IsExternal: false } s) return;
        foreach (var item in Deck.TagItems(s.Color, ActualTheme, color => SetTag(s, color), this)) TagMenu.Items.Add(item);
    }

    /// <summary>A session's tag color, and its conversation's in History.</summary>
    private void SetTag(SessionView s, string color) => Try(() =>
    {
        Deck.Terminals.Update(s.Id, color: color);
        if (s.SessionId is not null) HistoryFolders.SetColor(s.SessionId, color);
    });

    private async Task ClearEnded()
    {
        var ended = sessions.Where(s => !s.IsExternal && s.State != "running").ToList();
        if (ended.Count == 0) return;
        var noun = ended.Count == 1 ? "session" : "sessions";
        if (!await Ui.Confirm(this, $"Clear {ended.Count} ended {noun}?", "This takes them off the Sessions list. Their conversations stay in History.", $"Clear {ended.Count} {noun}")) return;
        foreach (var s in ended)
        {
            try { _ = Deck.Terminals.End(s.Id, remove: true); } catch (UserError) { /* already gone */ }
        }
    }

    // ---- rename --------------------------------------------------------------------------------
    private bool renameFromTerminal;

    /// <summary>F2: the session's name becomes a box to type in. Enter saves, Esc leaves it as it was.</summary>
    public void BeginRename()
    {
        if (Selected is not { IsExternal: false } s) return;
        renameFromTerminal = terminalFocused;
        NameBox.Text = s.Name != "" ? s.Name : NameText.Text;
        NameText.Visibility = Visibility.Collapsed;
        NameBox.Visibility = Visibility.Visible;
        UpdateHeaderFit();
        NameBox.Focus(FocusState.Keyboard);
        NameBox.SelectAll();
    }

    private void EndRename(bool save)
    {
        if (NameBox.Visibility != Visibility.Visible) return;
        NameBox.Visibility = Visibility.Collapsed;
        NameText.Visibility = Visibility.Visible;
        UpdateHeaderFit();
        if (save && Selected is { IsExternal: false } s)
        {
            Try(() => Deck.Terminals.Update(s.Id, name: NameBox.Text));
            // History lists the conversation under the name it was given here.
            if (s.SessionId is not null) Try(() => HistoryFolders.SetTitle(s.SessionId, NameBox.Text.Trim()));
        }
        if (renameFromTerminal) FocusSurface();
        else FocusList();
    }

    private void OnNameKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
        e.Handled = true;
        EndRename(save: e.Key == VirtualKey.Enter);
    }

    private void OnNameLostFocus(object sender, RoutedEventArgs e) => EndRename(save: false);

    // ---- the list's width, and the lamps-only rail ----------------------------------------------
    private void OnToggleRail(object sender, RoutedEventArgs e) => ToggleRail();

    /// <summary>Ctrl+B: the list as lamps only, or back to full rows.</summary>
    public void ToggleRail()
    {
        state.RailCollapsed = !state.RailCollapsed;
        state.Save();
        ApplyListWidth();
        Sync(sessions);
        LayoutChanged?.Invoke();
    }

    private void ApplyListWidth()
    {
        var rail = state.RailCollapsed;
        var room = ActualWidth > 0 ? ActualWidth - Splitter.Width - MinSessionWidth - (Inspector.Visibility == Visibility.Visible ? InspectorWidth : 0) : double.MaxValue;
        ListColumn.Width = new GridLength(rail ? RailWidth : Math.Max(MinListWidth, Math.Min(Math.Clamp(state.ListWidth, MinListWidth, MaxListWidth), room)));
        FilterRow.Visibility = Summary.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        NewLabel.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        NewButton.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(RailButton, rail ? 0 : 1);
        ToolTipService.SetToolTip(RailButton, rail ? "Show full rows (Ctrl+B)" : "Show lamps only (Ctrl+B)");
        AutomationProperties.SetName(RailButton, rail ? "Show full rows" : "Show lamps only");
    }

    private void ShowFocusBar() => FocusBar.Background = Themes.Brush(terminalFocused ? "DeckAccentBrush" : "DeckBorderSubtleBrush");

    // ---- the terminal's look -------------------------------------------------------------------
    private void ApplyLook()
    {
        ShowFocusBar();
        Splitter.Line = Themes.Brush("DeckBorderSubtleBrush");
        var font = ((FontFamily)Application.Current.Resources["DeckCodeFontFamily"]).Source;
        var colors = Themes.Terminal(ActualTheme);
        terminal.SetLook(colors[0], colors[1], colors[2], colors[3], string.Join(", ", font.Split(',').Select(f => $"\"{f.Trim()}\"")) + ", monospace", Controls.StatusLamp.Motion);
    }

    /// <summary>The theme or a font was changed in Preferences.</summary>
    public void Relook()
    {
        ApplyLook();
        Sync(sessions);
    }

    /// <summary>The session shown, for commands run from elsewhere (the palette).</summary>
    /// <summary>The parts of this view the guided tour points at.</summary>
    internal FrameworkElement? TourTarget(string part) => part switch { "new" => NewButton, "list" => List, "surface" => Surface, _ => null };

    internal SessionView? Current => Selected;

    internal IReadOnlyList<SessionView> All => sessions;
}

/// <summary>How the window was left: the list's width, the lamps-only rail, the details strip.</summary>
internal sealed class UiState
{
    public double ListWidth { get; set; } = 280;
    /// <summary>History's list width.</summary>
    public double HistoryListWidth { get; set; } = 400;
    /// <summary>The guided tour was shown, so it isn't again by itself.</summary>
    public bool TourSeen { get; set; }
    public bool RailCollapsed { get; set; }
    public bool DetailsHidden { get; set; }

    private static string FilePath => Path.Combine(DeckPaths.DataDir(), "window.json");

    private static UiState? shared;

    /// <summary>The window's one state, read once, so what Sessions and History each save is kept by the other.</summary>
    public static UiState Load() => shared ??= JsonFiles.Read<UiState>(FilePath) ?? new UiState();

    public void Save()
    {
        try { JsonFiles.WriteAtomic(FilePath, this); } catch (IOException) { /* a convenience; kept in memory meanwhile */ }
    }
}

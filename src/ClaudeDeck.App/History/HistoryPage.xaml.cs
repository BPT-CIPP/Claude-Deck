using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;

namespace ClaudeDeck.App.HistoryViews;

/// <summary>A past conversation as a row of the list.</summary>
public sealed class ConversationRow : INotifyPropertyChanged
{
    private readonly Action<ConversationRow> checkedChanged;
    private bool isChecked;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal ConversationRow(HistoryEntry entry, IReadOnlyDictionary<string, string> folderNames, bool showFolder, bool isChecked, Action<ConversationRow> checkedChanged, ElementTheme theme)
    {
        this.isChecked = isChecked;
        this.checkedChanged = checkedChanged;
        Entry = entry;
        TagBrush = entry.Color is { } color ? Deck.TagBrush(color, theme) : null;
        var meta = entry.Meta;
        Title = entry.Title ?? meta.Title ?? "Untitled conversation";
        FolderName = entry.Folder is null ? "" : HistoryFolders.NameOf(entry.Folder, folderNames) ?? Path.GetFileName(entry.Folder.TrimEnd('\\', '/'));
        var at = meta.UpdatedAt is { } t ? DateTimeOffset.FromUnixTimeMilliseconds(t).LocalDateTime : (DateTime?)null;
        When = at is null ? "" : at.Value.Date == DateTime.Today ? at.Value.ToString("t") : at.Value.Year == DateTime.Today.Year ? at.Value.ToString("MMM d") : at.Value.ToString("MMM d, yyyy");
        var parts = new List<string>();
        if (showFolder && FolderName != "") parts.Add(FolderName);
        parts.Add($"{meta.UserTurns} prompt{(meta.UserTurns == 1 ? "" : "s")}");
        if (meta.CostUSD is { } cost) parts.Add($"${cost:0.00}");
        if (entry.MovedFrom is not null) parts.Add($"moved from {Path.GetFileName(entry.MovedFrom.TrimEnd('\\', '/'))}");
        Detail = string.Join(" · ", parts);
        var tag = entry.Color is { } c ? $"{Tags.NameOf(c)} tag, " : "";
        Narration = $"{Title}, {tag}{Detail}, {When}";
        CheckName = $"Check {Title}";
    }

    internal HistoryEntry Entry { get; }
    public string Title { get; }
    public string FolderName { get; }
    public string When { get; }
    public string Detail { get; }
    public string Narration { get; }
    public string CheckName { get; }
    public Brush? TagBrush { get; }
    public Visibility TagVisibility => TagBrush is null ? Visibility.Collapsed : Visibility.Visible;

    public bool? IsChecked
    {
        get => isChecked;
        set
        {
            if (isChecked == (value == true)) return;
            isChecked = value == true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            checkedChanged(this);
        }
    }
}

/// <summary>A folder of the folder filter's tree, with how many conversations are filed right in it.</summary>
public sealed class FolderNode
{
    internal FolderNode(FolderBranch branch, bool expanded)
    {
        Branch = branch;
        Expanded = expanded;
        Children = branch.Children.Select(c => new FolderNode(c, false)).ToList();
        var n = branch.Entries.Count;
        var noun = n == 1 ? "conversation" : "conversations";
        Narration = n == 0 ? branch.Name : $"{branch.Name}, {n} {noun}";
        PillName = $"{n} {noun} in {branch.Name}. Show their titles.";
    }

    internal FolderBranch Branch { get; }
    public string Name => Branch.Name;
    public string Path => Branch.Path;
    public List<FolderNode> Children { get; }
    public bool Expanded { get; }
    public string Count => Branch.Entries.Count.ToString();
    public Visibility PillVisibility => Branch.Entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string Narration { get; }
    public string PillName { get; }
}

/// <summary>A folder, a day or a tag with its conversations. Clicking its heading folds it away.</summary>
public sealed class ConversationGroup(string key, string name, bool isFolder, Brush? swatch = null) : ObservableCollection<ConversationRow>
{
    public Brush? Swatch { get; } = swatch;
    public Visibility SwatchVisibility => Swatch is null ? Visibility.Collapsed : Visibility.Visible;
    internal IReadOnlyList<ConversationRow> All => all;

    private readonly List<ConversationRow> all = [];

    public string Key { get; } = key;
    public bool Collapsed { get; private set; }
    public string Header => $"{name} ({all.Count})";
    public string Chevron => Collapsed ? "" : "";
    public string Tip => isFolder ? Key : name;
    /// <summary>The folder's name as the heading shows it.</summary>
    internal string Name => name;
    /// <summary>A real folder: conversations can be dropped on its heading.</summary>
    internal bool AcceptsDrops => isFolder && Key != "";
    public Visibility RenameVisibility => isFolder ? Visibility.Visible : Visibility.Collapsed;

    internal void Fill(IEnumerable<ConversationRow> rows, bool collapsed)
    {
        all.AddRange(rows);
        Collapsed = collapsed;
        if (!collapsed) foreach (var row in all) Add(row);
    }

    internal void Toggle()
    {
        Collapsed = !Collapsed;
        if (Collapsed) Clear();
        else foreach (var row in all) Add(row);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Chevron)));
    }
}

/// <summary>
/// History: every past conversation, by folder, by day or by tag, with a preview. From here
/// a conversation is resumed, forked, tagged, moved to another folder, or deleted (with Undo);
/// checked conversations are moved, tagged or deleted together.
/// </summary>
public sealed partial class HistoryPage : UserControl
{
    /// <summary>The most titles a folder's count lists on hover; the rest are a click away.</summary>
    private const int MaxTitles = 12;
    private readonly ObservableCollection<ConversationGroup> groups = [];
    // The folder chosen in the folder filter (it and the folders in it are shown); null shows all.
    private string? folderFilter;
    private Flyout? titles;
    private FolderNode? titlesOf;
    private readonly HashSet<string> collapsed = new(StringComparer.OrdinalIgnoreCase);
    // Checked conversations, by session id: kept across a reload, a search or a change of view.
    private readonly HashSet<string> checkedIds = [];
    private HistoryView view = new([], [], []);
    private string mode = "folders";
    private string? selectedId;
    private string? previewShown;
    // How many messages the preview read, for the conversation it shows (a conversation with none has nothing to export).
    private (string Id, int Count)? previewRead;
    private bool filling;
    private double dragFrom;
    private readonly Sessions.UiState uiState = Sessions.UiState.Load();
    // The conversations being dragged onto a folder heading.
    private List<HistoryEntry> dragging = [];
    private const double MinListWidth = 260, MaxListWidth = 540, DefaultListWidth = 400;
    /// <summary>The most messages the preview reads.</summary>
    private const int MaxShown = 2000;

    /// <summary>A conversation was started from here: the session to show.</summary>
    public event Action<string>? SessionStarted;
    /// <summary>Go to the session this conversation is already open in.</summary>
    public event Action<string>? SessionWanted;
    /// <summary>Show the files this conversation changed: its session id and title.</summary>
    public event Action<string, string>? ChangesWanted;
    public event Action<string, string?, Action?>? Notice;
    /// <summary>With no conversations yet: start a session.</summary>
    public event Action? StartWanted;

    public HistoryPage()
    {
        InitializeComponent();
        GroupSource.Source = groups;
        List.ItemsSource = GroupSource.View;
        Splitter.Line = Themes.Brush("DeckBorderSubtleBrush");
        // The list's width is kept in window.json beside Sessions' own.
        ListColumn.Width = new GridLength(Math.Clamp(uiState.HistoryListWidth, MinListWidth, MaxListWidth));
        Splitter.DragStarted += () => dragFrom = ListColumn.Width.Value;
        Splitter.Dragged += delta => SetListWidth(Math.Clamp(dragFrom + delta, MinListWidth, MaxListWidth));
        Splitter.Reset += () => SetListWidth(DefaultListWidth);
        // A tag renamed, recolored or deleted: the groups, bars and menus show it at once. The
        // event is static, so the page listens only while it is in the window.
        var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        void OnTagsChanged() => ui.TryEnqueue(() => { if (IsLoaded) Reload(); });
        Loaded += (_, _) =>
        {
            Tags.Changed -= OnTagsChanged;
            Tags.Changed += OnTagsChanged;
            Reload();
        };
        Unloaded += (_, _) => Tags.Changed -= OnTagsChanged;
        // A theme switch: the tag brushes of the rows, groups and chip are drawn again for it.
        void OnThemeChanged() => ui.TryEnqueue(() => { if (IsLoaded) Show(); });
        Loaded += (_, _) =>
        {
            Themes.Changed -= OnThemeChanged;
            Themes.Changed += OnThemeChanged;
        };
        Unloaded += (_, _) => Themes.Changed -= OnThemeChanged;
        // Windows itself turning light or dark under Match Windows changes the page's own theme.
        ActualThemeChanged += (_, _) => { if (IsLoaded) Show(); };
    }

    private void SetListWidth(double width)
    {
        ListColumn.Width = new GridLength(width);
        uiState.HistoryListWidth = width;
        uiState.Save();
    }

    /// <summary>Ctrl+F or /: the search box, or, with the keyboard inside the conversation, find in the conversation.</summary>
    public void FocusSearch()
    {
        for (var at = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at != Transcript) continue;
            Transcript.Find();
            return;
        }
        SearchBox.Focus(FocusState.Keyboard);
    }

    internal IReadOnlyList<HistoryEntry> Entries => view.Sessions;

    /// <summary>Shows one conversation, from elsewhere (the palette, the usage list).</summary>
    public void Select(string sessionId)
    {
        SearchBox.Text = "";
        folderFilter = null;
        selectedId = sessionId;
        ShowFolderButton();
        Show();
    }

    // ---- the list ------------------------------------------------------------------------------
    /// <summary>Reads History again (from what the index has) and shows it.</summary>
    public async void Reload(bool rebuild = false)
    {
        Busy.Visibility = Visibility.Visible;
        try
        {
            var live = Deck.Live.Sessions;
            view = await Task.Run(() =>
            {
                if (rebuild) Deck.History.Rebuild();
                else Deck.History.RefreshIfOlderThan(1000);
                return HistoryFolders.View(Deck.History, live);
            });
        }
        catch (Exception ex) when (ex is IOException or UserError)
        {
            ShowError(ex.Message);
        }
        Busy.Visibility = Visibility.Collapsed;
        // A checked conversation that was deleted or is gone is no longer checked.
        checkedIds.IntersectWith(view.Sessions.Select(s => s.SessionId));
        ShowFolderButton();
        if (selectedId is null && Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE") is { Length: > 0 })
        {
            // A picture of History (tools/smoke-app.ps1) shows the newest conversation's preview.
            selectedId = view.Sessions.OrderByDescending(e => e.Meta.UpdatedAt ?? 0).FirstOrDefault()?.SessionId;
        }
        Show();
    }

    /// <summary>In the chosen folder, or a folder inside it.</summary>
    private static bool InFolder(string? folder, string chosen)
    {
        if (folder is null) return false;
        var path = folder.Replace('/', '\\').TrimEnd('\\');
        return path.Equals(chosen, StringComparison.OrdinalIgnoreCase) || path.StartsWith(chosen + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private bool Matches(HistoryEntry e, string query)
    {
        if (folderFilter is not null && !InFolder(e.Folder, folderFilter)) return false;
        if (query == "") return true;
        var m = e.Meta;
        var name = e.Folder is null ? null : HistoryFolders.NameOf(e.Folder, view.FolderNames);
        return new[] { e.Title, m.Title, m.FirstPrompt, m.LastPrompt, e.Folder, name, m.SessionId, m.GitBranch, m.Tag }.Any(text => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
    }

    private void Show()
    {
        var query = SearchBox.Text.Trim();
        var shown = view.Sessions.Where(e => Matches(e, query));
        shown = SortBox.SelectedIndex switch
        {
            1 => shown.OrderByDescending(e => e.Meta.UserTurns),
            2 => shown.OrderByDescending(e => e.Meta.CostUSD ?? 0),
            _ => shown.OrderByDescending(e => e.Meta.UpdatedAt ?? 0),
        };
        var list = shown.ToList();
        var byFolder = mode == "folders";
        // Conversations are dragged onto a folder's heading, so rows can be dragged in By folder mode only.
        List.CanDragItems = byFolder;
        var tagOrder = Tags.All().Select(t => t.Id).ToList();

        filling = true;
        groups.Clear();
        var grouped = mode switch
        {
            "list" => list.GroupBy(e => Day(e.Meta.UpdatedAt)).Select(g => (Key: g.Key, Name: g.Key, Color: (string?)null, Rows: g.ToList())),
            // The tags in the order they are listed, then conversations with none.
            "tags" => list.GroupBy(e => e.Color ?? "")
                .OrderBy(g => g.Key == "" ? int.MaxValue : tagOrder.IndexOf(g.Key))
                .Select(g => (Key: "tag:" + g.Key, Name: Tags.NameOf(g.Key), Color: g.Key == "" ? null : (string?)g.Key, Rows: g.ToList())),
            _ => list.GroupBy(e => e.Folder ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(g => (Key: g.Key, Name: g.Key == "" ? "No folder" : HistoryFolders.NameOf(g.Key, view.FolderNames) ?? g.Key, Color: (string?)null, Rows: g.ToList())),
        };
        ConversationRow? selected = null;
        foreach (var (key, name, color, rows) in grouped)
        {
            var group = new ConversationGroup(key, name, isFolder: byFolder && key != "", color is null ? null : Deck.TagBrush(color, ActualTheme));
            var made = rows.Select(e => new ConversationRow(e, view.FolderNames, showFolder: !byFolder, checkedIds.Contains(e.SessionId), OnRowChecked, ActualTheme)).ToList();
            var holds = made.FirstOrDefault(r => r.Entry.SessionId == selectedId);
            group.Fill(made, collapsed.Contains(key) && holds is null);
            selected ??= holds;
            groups.Add(group);
        }
        List.SelectedItem = selected;
        filling = false;

        var total = view.Sessions.Count;
        CountText.Text = list.Count == total ? $"{total:N0} conversation{(total == 1 ? "" : "s")}" : $"{list.Count:N0} of {total:N0} conversations";
        Empty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = total == 0 ? "No past conversations yet" : "No conversations match your filter";
        EmptyText.Text = total == 0 ? "Conversations from Claude Deck and from Claude Code in any terminal appear here by themselves." : "";
        EmptyAction.Content = total == 0 ? "Start a session" : "Clear filters";
        if (selected is null) selectedId = null;
        ShowPreview();
        ShowBulk();
    }

    private static string Day(long? time)
    {
        if (time is not { } t) return "No date";
        var day = DateTimeOffset.FromUnixTimeMilliseconds(t).LocalDateTime.Date;
        return day == DateTime.Today ? "Today" : day == DateTime.Today.AddDays(-1) ? "Yesterday" : day.Year == DateTime.Today.Year ? day.ToString("ddd, MMM d") : day.ToString("MMM d, yyyy");
    }

    private void OnModeChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is not string tag || !IsLoaded) return;
        mode = tag;
        Show();
    }

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (IsLoaded) Show();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && !filling) Show();
    }

    private void OnClearFilters(object sender, RoutedEventArgs e)
    {
        if (view.Sessions.Count == 0)
        {
            StartWanted?.Invoke();
            return;
        }
        SearchBox.Text = "";
        folderFilter = null;
        ShowFolderButton();
        Show();
    }

    // ---- the folder filter ---------------------------------------------------------------------
    private void ShowFolderButton()
    {
        var name = folderFilter is null ? "All folders"
            : HistoryFolders.NameOf(folderFilter, view.FolderNames) is { Length: > 0 } given ? given
            : Path.GetFileName(folderFilter) is { Length: > 0 } last ? last : folderFilter;
        FolderText.Text = name;
        ToolTipService.SetToolTip(FolderButton, folderFilter ?? "Show one folder's conversations, and those of the folders in it");
        AutomationProperties.SetName(FolderButton, $"Folder: {name}");
    }

    /// <summary>The tree is made each time it opens, from the conversations History has now.</summary>
    private void OnFolderFlyoutOpening(object? sender, object e)
    {
        AllFoldersButton.Content = $"All folders ({view.Sessions.Count:N0})";
        var root = Prefs.Load().Text("defaultFolder").Replace('/', '\\').TrimEnd('\\');
        FolderTree.ItemsSource = HistoryFolders.Tree(view.Sessions, root)
            .Select(branch => new FolderNode(branch, expanded: root != "" && branch.Path.Equals(root, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private void OnAllFolders(object sender, RoutedEventArgs e) => SetFolder(null);

    private void OnFolderInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is FolderNode node) SetFolder(node.Path);
    }

    private void SetFolder(string? folder)
    {
        FolderFlyout.Hide();
        titles?.Hide();
        folderFilter = folder;
        ShowFolderButton();
        Show();
    }

    // The pill: hovering it lists the titles of the folder's conversations, clicking it (or Enter) too.
    // Opened by hover, the list stays while the pointer is on the pill or on the list, and closes a
    // moment after it is on neither (the moment lets the pointer cross from one to the other).
    // WinUI's own "dismiss on pointer move away" doesn't act for a flyout opened inside another.
    private bool overPill, overTitles, titlesByHover;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? titlesTimer;

    private void OnPillEntered(object sender, PointerRoutedEventArgs e)
    {
        overPill = true;
        ShowTitles(sender, byHover: true);
    }

    private void OnPillExited(object sender, PointerRoutedEventArgs e)
    {
        overPill = false;
        CloseTitlesSoon();
    }

    private void OnPillClick(object sender, RoutedEventArgs e) => ShowTitles(sender, byHover: false);

    private void CloseTitlesSoon()
    {
        if (titlesTimer is null)
        {
            titlesTimer = DispatcherQueue.CreateTimer();
            titlesTimer.Interval = TimeSpan.FromMilliseconds(250);
            titlesTimer.IsRepeating = false;
            titlesTimer.Tick += (_, _) =>
            {
                if (titlesByHover && !overPill && !overTitles) titles?.Hide();
            };
        }
        titlesTimer.Stop();
        titlesTimer.Start();
    }

    private void ShowTitles(object sender, bool byHover)
    {
        if (sender is not FrameworkElement { DataContext: FolderNode node } pill) return;
        if (titles is { IsOpen: true } && titlesOf == node)
        {
            // Clicked while open by hover: it stays until dismissed, as a clicked one does.
            if (!byHover) titlesByHover = false;
            return;
        }
        titles?.Hide();
        var flyout = new Flyout();
        // A background, so the whole list (not only its text) counts as being on it.
        var list = new StackPanel { MinWidth = 240, MaxWidth = 420, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        list.PointerEntered += (_, _) => overTitles = true;
        list.PointerExited += (_, _) =>
        {
            overTitles = false;
            CloseTitlesSoon();
        };
        flyout.Closed += (_, _) =>
        {
            if (titles == flyout) overTitles = false;
        };
        list.Children.Add(Ui.Text(node.Path, "DeckCaptionStyle"));
        foreach (var entry in node.Branch.Entries.Take(MaxTitles))
        {
            var title = entry.Title ?? entry.Meta.Title ?? "Untitled conversation";
            var open = new Button
            {
                Content = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(8, 4, 8, 4),
            };
            ToolTipService.SetToolTip(open, title);
            var id = entry.SessionId;
            open.Click += (_, _) => OpenConversation(node.Path, id);
            list.Children.Add(open);
        }
        var more = node.Branch.Entries.Count - MaxTitles;
        if (more > 0)
        {
            var all = new HyperlinkButton { Content = $"Show all {node.Branch.Entries.Count} in this folder" };
            all.Click += (_, _) => SetFolder(node.Path);
            list.Children.Add(all);
        }
        flyout.Content = list;
        titles = flyout;
        titlesOf = node;
        titlesByHover = byHover;
        // By hover it doesn't take the keyboard, so the tree keeps it; by click it does.
        flyout.ShowAt(pill, new FlyoutShowOptions { ShowMode = byHover ? FlyoutShowMode.Transient : FlyoutShowMode.Standard, Placement = FlyoutPlacementMode.RightEdgeAlignedTop });
    }

    /// <summary>A title chosen from a folder's count: that folder is shown, with the conversation selected.</summary>
    private void OpenConversation(string folder, string sessionId)
    {
        titles?.Hide();
        FolderFlyout.Hide();
        SearchBox.Text = "";
        folderFilter = folder;
        selectedId = sessionId;
        ShowFolderButton();
        Show();
        if (List.SelectedItem is { } row) List.ScrollIntoView(row);
    }

    private void OnRescan(object sender, RoutedEventArgs e) => Reload(rebuild: true);

    private void OnGroupToggle(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ConversationGroup group) return;
        group.Toggle();
        if (group.Collapsed) collapsed.Add(group.Key);
        else collapsed.Remove(group.Key);
    }

    private async void OnGroupRename(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ConversationGroup group) return;
        var current = HistoryFolders.NameOf(group.Key, view.FolderNames) ?? "";
        var name = await Ask("Rename this folder in History", $"A name to show for {group.Key}. The folder on disk keeps its name. Leave empty to show its path again.", current, "Rename", HistoryFolders.MaxName);
        if (name is null) return;
        Try(() => HistoryFolders.Rename(group.Key, name));
        Reload();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (filling) return;
        selectedId = (List.SelectedItem as ConversationRow)?.Entry.SessionId;
        ShowPreview();
    }

    private void OnRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Selected is not null) OnResume(sender, e);
    }

    private HistoryEntry? Selected => selectedId is null ? null : view.Sessions.FirstOrDefault(s => s.SessionId == selectedId);

    // ---- the preview ---------------------------------------------------------------------------
    private void OnPreviewTagOpening(object? sender, object e)
    {
        PreviewTagMenu.Items.Clear();
        if (Selected is not { } entry) return;
        foreach (var item in Deck.TagItems(entry.Color, ActualTheme, color => SetTags([entry], color), this)) PreviewTagMenu.Items.Add(item);
    }

    private async void ShowPreview()
    {
        var entry = Selected;
        PreviewHeader.Visibility = Facts.Visibility = Transcript.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
        NoSelection.Visibility = entry is null ? Visibility.Visible : Visibility.Collapsed;
        if (entry is null)
        {
            previewShown = null;
            previewRead = null;
            Transcript.Reset();
            return;
        }
        var meta = entry.Meta;
        var open = view.Live.Contains(entry.SessionId);
        PreviewTitle.Text = entry.Title ?? meta.Title ?? "Untitled conversation";
        PreviewTagSwatch.Background = Deck.TagBrush(entry.Color, ActualTheme);
        PreviewTagName.Text = Tags.NameOf(entry.Color);
        AutomationProperties.SetName(PreviewTagChip, $"Tag: {Tags.NameOf(entry.Color)}. Choose to change it.");
        ResumeButton.Label = open ? "Go to session" : "Resume here";

        FillFacts(entry);

        var key = $"{entry.SessionId}:{meta.UpdatedAt}";
        if (previewShown == key) return;
        previewShown = key;
        previewRead = null;
        Transcript.SetWarning(null);
        Transcript.SetLoading(true);
        List<TranscriptItem> items = [];
        Tokens? all = null, subagents = null;
        var failed = false;
        try
        {
            items = await Task.Run(() =>
            {
                // The subagents' transcripts are read for this one conversation, so Tokens counts them as Sessions does.
                Deck.History.RefreshSubagents([entry.SessionId]);
                all = Deck.History.TokensFor(entry.SessionId);
                subagents = Deck.History.SubagentTokensFor(entry.SessionId);
                return History.ReadTranscript(meta.File, MaxShown);
            });
        }
        catch (IOException) { failed = true; }
        if (previewShown != key) return;
        previewTokens = all is null ? null : (entry.SessionId, all, subagents);
        FillFacts(entry);
        previewRead = (entry.SessionId, items.Count);
        Transcript.EmptyMessage = failed ? "This conversation couldn't be read." : "No messages in this conversation yet.";
        Transcript.SetItems(items);
        Transcript.SetWarning(failed ? "Parts of this transcript couldn't be read, so what is shown may be incomplete. Close whatever has the file open and select the conversation again."
            : items.Count >= MaxShown ? $"Showing the latest {MaxShown:N0} messages. Export has the whole conversation." : null);
        if (Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_FIND") is { Length: > 0 } find) Transcript.Find(find);
    }

    /// <summary>The preview's facts. Tokens joins once the conversation's tokens have been read (the subagents' files too).</summary>
    private void FillFacts(HistoryEntry entry)
    {
        var meta = entry.Meta;
        Facts.Children.Clear();
        void Fact(string label, string? value, bool code = false)
        {
            if (string.IsNullOrEmpty(value)) return;
            var row = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(96) }, new ColumnDefinition() } };
            row.Children.Add(Ui.Text(label, "DeckLaneHeaderStyle", wrap: false));
            var text = Ui.Text(value, code ? "DeckCodeStyle" : "DeckCaptionStyle");
            text.IsTextSelectionEnabled = true;
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            Facts.Children.Add(row);
        }
        static string? Time(long? t) => t is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("g") : null;
        Fact("Folder", meta.Cwd, code: true);
        if (entry.MovedFrom is not null) Fact("Filed under", entry.Folder, code: true);
        Fact("Last active", Time(meta.UpdatedAt));
        Fact("Started", Time(meta.StartedAt));
        Fact("Prompts", meta.UserTurns.ToString());
        Fact("Cost", meta.CostUSD is { } cost ? $"${cost:0.00} (estimate)" : null);
        AddTokensFact();
        Fact("Model", meta.Model, code: true);
        Fact("Branch", meta.GitBranch, code: true);
        Fact("Session ID", meta.SessionId, code: true);
        // Links from a transcript are someone else's text: only web addresses are offered.
        if (meta.PrUrl is { } pr && Uri.TryCreate(pr, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps)
            Facts.Children.Add(new HyperlinkButton { Content = "Linked pull request", NavigateUri = link, Padding = new Thickness(0) });
    }

    /// <summary>"Tokens  48.2k": choosing it opens the breakdown, the same one the Sessions page shows.</summary>
    private void AddTokensFact()
    {
        if (previewTokens is not { } read || read.Id != selectedId || read.All.Total <= 0) return;
        var button = new HyperlinkButton
        {
            Content = new TextBlock { Text = ContextMeter.Count(read.All.Total), Style = Ui.Style("DeckCaptionStyle"), VerticalAlignment = VerticalAlignment.Center },
            Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left,
        };
        ToolTipService.SetToolTip(button, "Show the breakdown");
        AutomationProperties.SetName(button, $"Tokens {ContextMeter.Count(read.All.Total)}. Show the breakdown.");
        var flyout = new Flyout { Content = Ui.TokenBreakdownGrid(read.All, read.Subagents) };
        Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.SetAttachedFlyout(button, flyout);
        button.Click += (_, _) => Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.ShowAttachedFlyout(button);
        var row = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(96) }, new ColumnDefinition() } };
        row.Children.Add(Ui.Text("Tokens", "DeckLaneHeaderStyle", wrap: false));
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        Facts.Children.Add(row);
    }

    private (string Id, Tokens All, Tokens? Subagents)? previewTokens;

    // ---- actions on the selected conversation ---------------------------------------------------
    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private bool Try(Action action)
    {
        try
        {
            ErrorBar.IsOpen = false;
            action();
            return true;
        }
        catch (UserError error)
        {
            ShowError(error.Message);
            return false;
        }
    }

    private void OnResume(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } entry) return;
        // Open already: go to it, so the same conversation never runs twice.
        if (Deck.Live.Sessions.FirstOrDefault(s => s.SessionId == entry.SessionId && s.State == "running") is { } running)
        {
            SessionWanted?.Invoke(running.Id);
            return;
        }
        Start(entry, fork: false);
    }

    private void OnFork(object sender, RoutedEventArgs e)
    {
        if (Selected is { } entry) Start(entry, fork: true);
    }

    private void Start(HistoryEntry entry, bool fork) => Try(() =>
    {
        // A conversation is resumed in the folder it was started in, under the name and tag it was given here.
        var name = HistoryFolders.GivenName(entry.SessionId);
        if (fork && name != "") name += " (fork)";
        var created = Deck.Terminals.Create(new LaunchOptions
        {
            Cwd = entry.Meta.Cwd ?? "", Mode = "resume", ResumeId = entry.SessionId, Fork = fork, Name = name, Color = entry.Color ?? "",
        });
        SessionStarted?.Invoke(created.Id);
    });

    private void OnChanges(object sender, RoutedEventArgs e)
    {
        if (Selected is { } entry) ChangesWanted?.Invoke(entry.SessionId, PreviewTitle.Text);
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) => Deck.OpenFolder(Selected?.Meta.Cwd);

    private void OnMoreOpening(object? sender, object e)
    {
        MoreMenu.Items.Clear();
        if (Selected is { } entry) FillMenu(MoreMenu.Items, entry, previewActions: false);
    }

    /// <summary>
    /// Right-click (or the Menu key, or Shift+F10) on a conversation: it is selected, and a menu
    /// offers what the preview offers for it, its buttons first and then the More menu's items.
    /// </summary>
    private void OnRowContext(UIElement sender, ContextRequestedEventArgs args) => Ui.RowMenu(List, args, item =>
    {
        if (item is not ConversationRow row) return null;
        List.SelectedItem = row;
        if (Selected is not { } entry || entry.SessionId != row.Entry.SessionId) return null;
        var menu = new MenuFlyout();
        FillMenu(menu.Items, entry, previewActions: true);
        return menu;
    });

    /// <summary>A conversation's menu: the preview's buttons when asked for (the row menu), then the More menu's items.</summary>
    private void FillMenu(IList<MenuFlyoutItemBase> items, HistoryEntry entry, bool previewActions)
    {
        void Item(string text, Action action, string? glyph = null) => items.Add(Ui.MenuItem(text, action, glyph: glyph));
        if (previewActions)
        {
            Item(view.Live.Contains(entry.SessionId) ? "Go to session" : "Resume here", () => OnResume(this, new RoutedEventArgs()), "\uE768");
            Item("Fork a copy", () => OnFork(this, new RoutedEventArgs()), "\uE8C8");
            Item("Changes", () => OnChanges(this, new RoutedEventArgs()), "\uE8AB");
            Item("Open folder", () => OnOpenFolder(this, new RoutedEventArgs()), "\uE8DA");
            items.Add(new MenuFlyoutSeparator());
        }
        Item("Copy resume command", () => Deck.Copy(Deck.ResumeCommand(entry.SessionId)));
        Item("Copy session ID", () => Deck.Copy(entry.SessionId));
        var empty = previewRead is { Count: 0 } read && read.Id == entry.SessionId;
        // WinUI 3 shows no tooltip on a disabled menu item, so the reason is a line of its own above the pair.
        if (empty) items.Add(Ui.MenuItem("Conversation: Nothing to export or find yet", () => { }, enabled: false));
        items.Add(Ui.MenuItem("Export...", () => _ = Export(entry), enabled: !empty, whyDisabled: "Nothing to export yet", glyph: "\uE74E"));
        items.Add(Ui.MenuItem("Find in conversation", () => Transcript.Find(), enabled: !empty, whyDisabled: "Nothing to find yet", glyph: "\uE721"));
        items.Add(new MenuFlyoutSeparator());
        var tag = new MenuFlyoutSubItem { Text = "Tag" };
        foreach (var item in Deck.TagItems(entry.Color, ActualTheme, color => SetTags([entry], color), this)) tag.Items.Add(item);
        items.Add(tag);
        Item("Move to folder...", () => _ = MoveTo([entry]));
        if (entry.MovedFrom is not null) Item("Put back", () => PutBack([entry]));
        items.Add(new MenuFlyoutSeparator());
        Item("Delete", () => Delete([entry]));
    }

    // ---- moving, tagging and deleting, one or many ----------------------------------------------
    /// <summary>The checked conversations that are still in History.</summary>
    private List<HistoryEntry> Checked => view.Sessions.Where(s => checkedIds.Contains(s.SessionId)).ToList();

    private void OnRowChecked(ConversationRow row)
    {
        if (row.IsChecked == true) checkedIds.Add(row.Entry.SessionId);
        else checkedIds.Remove(row.Entry.SessionId);
        ShowBulk();
    }

    private IEnumerable<ConversationRow> ShownRows => groups.SelectMany(g => g.All);

    private void SetChecked(Func<ConversationRow, bool> check)
    {
        foreach (var row in ShownRows) row.IsChecked = check(row);
    }

    private void OnCheckAll(object sender, RoutedEventArgs e) => SetChecked(_ => true);

    private void OnCheckNone(object sender, RoutedEventArgs e)
    {
        checkedIds.Clear();
        SetChecked(_ => false);
        ShowBulk();
    }

    private void ShowBulk()
    {
        var picked = Checked;
        var any = picked.Count > 0;
        BulkMove.IsEnabled = BulkDelete.IsEnabled = BulkTag.IsEnabled = CheckNone.IsEnabled = any;
        BulkPutBack.IsEnabled = picked.Any(e => e.MovedFrom is not null);
        CheckedText.Text = any ? $"{picked.Count} checked" : "Check conversations to move, tag or delete them together.";
        var why = any ? null : "Check one or more conversations first.";
        foreach (var button in new[] { BulkMove, BulkTag, BulkDelete }) ToolTipService.SetToolTip(button, why);
    }

    private void OnBulkMove(object sender, RoutedEventArgs e) => _ = MoveTo(Checked);
    private void OnBulkPutBack(object sender, RoutedEventArgs e) => PutBack(Checked.Where(x => x.MovedFrom is not null).ToList());
    private void OnBulkDelete(object sender, RoutedEventArgs e) => Delete(Checked);

    private void OnBulkTagOpening(object? sender, object e)
    {
        BulkTagMenu.Items.Clear();
        var picked = Checked;
        var shared = picked.Select(p => p.Color).Distinct().Count() == 1 ? picked.FirstOrDefault()?.Color : null;
        var mixed = picked.Select(p => p.Color ?? "").Distinct().Count() > 1;
        foreach (var item in Deck.TagItems(shared, ActualTheme, color => SetTags(picked, color), this, mixed)) BulkTagMenu.Items.Add(item);
    }

    /// <summary>
    /// Gives conversations a tag ("" takes it away). A conversation whose session is listed in
    /// Sessions has that session's tag changed too, so the two always agree.
    /// </summary>
    private void SetTags(List<HistoryEntry> entries, string color)
    {
        if (entries.Count == 0) return;
        Try(() =>
        {
            HistoryFolders.SetColors(entries.Select(e => new KeyValuePair<string, string?>(e.SessionId, color)));
            var ids = entries.Select(e => e.SessionId).ToHashSet();
            foreach (var session in Deck.Terminals.List().Where(t => t.SessionId is not null && ids.Contains(t.SessionId)))
                Deck.Terminals.Update(session.Id, color: color);
        });
        Reload();
    }

    /// <summary>Files conversations under another folder in History, chosen in a folder picker. Their transcripts stay where they are.</summary>
    private async Task MoveTo(List<HistoryEntry> entries)
    {
        if (entries.Count == 0) return;
        if (await new FolderPicker(App.WindowId).PickSingleFolderAsync() is not { } picked) return;
        MoveInto(entries, picked.Path);
    }

    /// <summary>Files conversations under a folder, and offers Undo.</summary>
    private void MoveInto(List<HistoryEntry> entries, string folder)
    {
        var before = entries.Select(e => new HistoryMove(e.SessionId, e.MovedFrom is null ? null : e.Folder)).ToList();
        if (!Try(() => HistoryFolders.Move(Deck.History, entries.Select(e => new HistoryMove(e.SessionId, folder)).ToList()))) return;
        Reload();
        var noun = entries.Count == 1 ? "conversation" : "conversations";
        var name = HistoryFolders.NameOf(folder, view.FolderNames) is { Length: > 0 } given ? given : Path.GetFileName(folder.TrimEnd('\\', '/'));
        Notice?.Invoke($"Moved {entries.Count} {noun} to {name}.", "Undo", () =>
        {
            foreach (var move in before) Try(() => HistoryFolders.Move(Deck.History, move.SessionId, move.Folder));
            Reload();
        });
    }

    // ---- dragging conversations onto a folder's heading ------------------------------------------
    private void OnDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var rows = e.Items.OfType<ConversationRow>().ToList();
        if (mode != "folders" || rows.Count == 0)
        {
            e.Cancel = true;
            return;
        }
        // Dragging a checked conversation takes every checked one along.
        dragging = rows[0].IsChecked == true ? Checked : rows.Select(r => r.Entry).ToList();
        e.Data.RequestedOperation = DataPackageOperation.Move;
        e.Data.SetText(string.Join("\n", dragging.Select(d => d.Title ?? d.Meta.Title ?? "Untitled conversation")));
    }

    private void OnDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => dragging = [];

    private static bool SameFolder(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.Replace('/', '\\').TrimEnd('\\'), b.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>The dragged conversations that aren't in the folder already.</summary>
    private List<HistoryEntry> Movable(ConversationGroup group) => dragging.Where(d => !SameFolder(d.Folder, group.Key)).ToList();

    private void OnHeaderDragOver(object sender, DragEventArgs e)
    {
        if (sender is not Border { DataContext: ConversationGroup group } header || dragging.Count == 0 || !group.AcceptsDrops)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }
        e.Handled = true;
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = false;
        var movable = Movable(group);
        if (movable.Count == 0)
        {
            // Already filed here: nothing to do.
            e.AcceptedOperation = DataPackageOperation.None;
            e.DragUIOverride.Caption = $"Already in {group.Name}";
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = movable.Count == 1 ? $"Move to {group.Name}" : $"Move {movable.Count} checked conversations to {group.Name}";
        header.BorderBrush = Themes.Brush("DeckAccentBrush");
    }

    private void OnHeaderDragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border header) header.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private void OnHeaderDrop(object sender, DragEventArgs e)
    {
        OnHeaderDragLeave(sender, e);
        if (sender is not Border { DataContext: ConversationGroup group } || !group.AcceptsDrops) return;
        var movable = Movable(group);
        dragging = [];
        if (movable.Count > 0) MoveInto(movable, group.Key);
    }

    // ---- export --------------------------------------------------------------------------------
    /// <summary>Saves the whole conversation as a Markdown or plain text file the person picks, then offers its folder.</summary>
    private async Task Export(HistoryEntry entry)
    {
        ErrorBar.IsOpen = false;
        var title = entry.Title ?? entry.Meta.Title ?? "Untitled conversation";
        await ConversationExport.Save(title, entry.Meta.File, ShowError, (message, action, run) => Notice?.Invoke(message, action, run));
    }

    private void PutBack(List<HistoryEntry> entries)
    {
        foreach (var entry in entries) Try(() => HistoryFolders.Move(Deck.History, entry.SessionId, null));
        Reload();
    }

    /// <summary>To Claude Deck's trash, where they stay for 30 days. Undo brings them back.</summary>
    private void Delete(List<HistoryEntry> entries)
    {
        var trashed = new List<string>();
        foreach (var entry in entries)
        {
            Try(() => trashed.Add(Trash.Delete(Deck.History, entry.SessionId, id => Deck.Live.Sessions.Any(s => s.SessionId == id && s.State == "running")).TrashId));
        }
        if (trashed.Count == 0) return;
        if (entries.Any(e => e.SessionId == selectedId)) selectedId = null;
        Reload();
        var noun = trashed.Count == 1 ? "conversation" : "conversations";
        Notice?.Invoke($"Deleted {trashed.Count} {noun}. They stay in Claude Deck's trash for {Trash.TrashDays} days.", "Undo", () =>
        {
            foreach (var id in trashed) Try(() => Trash.Restore(id, Deck.History));
            Reload();
        });
    }

    /// <summary>Asks for one line of text. Null when cancelled.</summary>
    private async Task<string?> Ask(string title, string body, string value, string action, int max)
    {
        var box = new TextBox { Text = value, MaxLength = max };
        var dialog = new ContentDialog
        {
            Title = title, PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Spacing = 8, Width = 420, Children = { Ui.Text(body, "DeckCaptionStyle"), box } },
        };
        return await Ui.Show(dialog, this) == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }
}

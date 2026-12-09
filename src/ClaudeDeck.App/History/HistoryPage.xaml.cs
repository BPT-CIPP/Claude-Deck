using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;

namespace ClaudeDeck.App.HistoryViews;

/// <summary>One line of a conversation's preview.</summary>
public sealed record PreviewLine(string Label, string Body, FontFamily Font, double Size);

/// <summary>A past conversation as a row of the list.</summary>
public sealed class ConversationRow
{
    internal ConversationRow(HistoryEntry entry, IReadOnlyDictionary<string, string> folderNames, bool showFolder)
    {
        Entry = entry;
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
        Narration = $"{Title}, {Detail}, {When}";
    }

    internal HistoryEntry Entry { get; }
    public string Title { get; }
    public string FolderName { get; }
    public string When { get; }
    public string Detail { get; }
    public string Narration { get; }
}

/// <summary>A folder (or a day) with its conversations. Clicking its heading folds it away.</summary>
public sealed class ConversationGroup(string key, string name, bool isFolder) : ObservableCollection<ConversationRow>
{
    private readonly List<ConversationRow> all = [];

    public string Key { get; } = key;
    public bool Collapsed { get; private set; }
    public string Header => $"{name} ({all.Count})";
    public string Chevron => Collapsed ? "" : "";
    public string Tip => isFolder ? Key : name;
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
/// History: every past conversation, by folder or by day, with a preview. From here a
/// conversation is resumed, forked, moved to another folder, or deleted (with Undo).
/// </summary>
public sealed partial class HistoryPage : UserControl
{
    private const string AllFolders = "All folders";
    private readonly ObservableCollection<ConversationGroup> groups = [];
    private readonly HashSet<string> collapsed = new(StringComparer.OrdinalIgnoreCase);
    private HistoryView view = new([], [], []);
    private string mode = "folders";
    private string? selectedId;
    private string? previewShown;
    private bool filling;
    private double dragFrom;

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
        Splitter.DragStarted += () => dragFrom = ListColumn.Width.Value;
        Splitter.Dragged += delta => ListColumn.Width = new GridLength(Math.Clamp(dragFrom + delta, 260, 540));
        Splitter.Reset += () => ListColumn.Width = new GridLength(400);
        Loaded += (_, _) => Reload();
    }

    public void FocusSearch() => SearchBox.Focus(FocusState.Keyboard);

    internal IReadOnlyList<HistoryEntry> Entries => view.Sessions;

    /// <summary>Shows one conversation, from elsewhere (the palette, the usage list).</summary>
    public void Select(string sessionId)
    {
        SearchBox.Text = "";
        FolderBox.SelectedIndex = 0;
        selectedId = sessionId;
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

        filling = true;
        var chosen = FolderBox.SelectedItem as string;
        FolderBox.Items.Clear();
        FolderBox.Items.Add(AllFolders);
        foreach (var folder in view.Sessions.Select(s => s.Folder).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)) FolderBox.Items.Add(folder);
        FolderBox.SelectedItem = chosen is not null && FolderBox.Items.Contains(chosen) ? chosen : AllFolders;
        filling = false;
        Show();
    }

    private bool Matches(HistoryEntry e, string query)
    {
        if (FolderBox.SelectedItem is string folder && folder != AllFolders && !string.Equals(e.Folder, folder, StringComparison.OrdinalIgnoreCase)) return false;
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
        var byDay = mode == "list";

        filling = true;
        groups.Clear();
        var grouped = byDay
            ? list.GroupBy(e => Day(e.Meta.UpdatedAt)).Select(g => (Key: g.Key, Name: g.Key, Rows: g.ToList()))
            : list.GroupBy(e => e.Folder ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(g => (Key: g.Key, Name: g.Key == "" ? "No folder" : HistoryFolders.NameOf(g.Key, view.FolderNames) ?? g.Key, Rows: g.ToList()));
        ConversationRow? selected = null;
        foreach (var (key, name, rows) in grouped)
        {
            var group = new ConversationGroup(key, name, isFolder: !byDay && key != "");
            var made = rows.Select(e => new ConversationRow(e, view.FolderNames, showFolder: byDay)).ToList();
            var holds = made.FirstOrDefault(r => r.Entry.SessionId == selectedId);
            group.Fill(made, collapsed.Contains(key) && holds is null);
            selected ??= holds;
            groups.Add(group);
        }
        if (mode != "reorganize") List.SelectedItem = selected;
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
        List.SelectionMode = mode == "reorganize" ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Single;
        BulkBar.Visibility = mode == "reorganize" ? Visibility.Visible : Visibility.Collapsed;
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
        FolderBox.SelectedItem = AllFolders;
        Show();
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
        if (mode == "reorganize")
        {
            ShowBulk();
            return;
        }
        selectedId = (List.SelectedItem as ConversationRow)?.Entry.SessionId;
        ShowPreview();
    }

    private void OnRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (mode != "reorganize" && Selected is not null) OnResume(sender, e);
    }

    private HistoryEntry? Selected => selectedId is null ? null : view.Sessions.FirstOrDefault(s => s.SessionId == selectedId);

    // ---- the preview ---------------------------------------------------------------------------
    private async void ShowPreview()
    {
        var entry = Selected;
        PreviewHeader.Visibility = Facts.Visibility = Transcript.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
        NoSelection.Visibility = entry is null ? Visibility.Visible : Visibility.Collapsed;
        if (entry is null)
        {
            previewShown = null;
            return;
        }
        var meta = entry.Meta;
        var open = view.Live.Contains(entry.SessionId);
        PreviewTitle.Text = entry.Title ?? meta.Title ?? "Untitled conversation";
        ResumeButton.Label = open ? "Go to session" : "Resume here";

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
        Fact("Model", meta.Model, code: true);
        Fact("Branch", meta.GitBranch, code: true);
        Fact("Session ID", meta.SessionId, code: true);
        // Links from a transcript are someone else's text: only web addresses are offered.
        if (meta.PrUrl is { } pr && Uri.TryCreate(pr, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps)
            Facts.Children.Add(new HyperlinkButton { Content = "Linked pull request", NavigateUri = link, Padding = new Thickness(0) });

        var key = $"{entry.SessionId}:{meta.UpdatedAt}";
        if (previewShown == key) return;
        previewShown = key;
        List<TranscriptItem> items = [];
        try { items = await Task.Run(() => History.ReadTranscript(meta.File, 150)); }
        catch (IOException) { ShowError("Parts of this transcript couldn't be read."); }
        if (previewShown != key) return;
        var text = (FontFamily)Application.Current.Resources["DeckTextFontFamily"];
        var mono = (FontFamily)Application.Current.Resources["DeckCodeFontFamily"];
        Transcript.ItemsSource = items.Select(item => item.Kind switch
        {
            "user" => new PreviewLine("You", item.Text + (item.Images > 0 ? $"  [{item.Images} image{(item.Images == 1 ? "" : "s")}]" : ""), text, 14),
            "assistant" => new PreviewLine("Claude", item.Text ?? "", text, 14),
            _ => new PreviewLine(item.Name ?? "Tool", item.Detail ?? "", mono, 12),
        }).ToList();
    }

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
        // A conversation is resumed in the folder it was started in, under the name it was given here.
        var name = HistoryFolders.GivenName(entry.SessionId);
        if (fork && name != "") name += " (fork)";
        var created = Deck.Terminals.Create(new LaunchOptions { Cwd = entry.Meta.Cwd ?? "", Mode = "resume", ResumeId = entry.SessionId, Fork = fork, Name = name });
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
        if (Selected is not { } entry) return;
        void Item(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => action();
            MoreMenu.Items.Add(item);
        }
        Item("Copy resume command", () => Deck.Copy(Deck.ResumeCommand(entry.SessionId)));
        Item("Copy session ID", () => Deck.Copy(entry.SessionId));
        MoreMenu.Items.Add(new MenuFlyoutSeparator());
        Item("Move to folder...", () => _ = MoveTo([entry]));
        if (entry.MovedFrom is not null) Item("Put back", () => PutBack([entry]));
        MoreMenu.Items.Add(new MenuFlyoutSeparator());
        Item("Delete", () => Delete([entry]));
    }

    // ---- moving and deleting, one or many -------------------------------------------------------
    private List<HistoryEntry> Checked => List.SelectedItems.OfType<ConversationRow>().Select(r => r.Entry).ToList();

    private void ShowBulk()
    {
        var picked = mode == "reorganize" ? Checked : [];
        BulkMove.IsEnabled = BulkDelete.IsEnabled = picked.Count > 0;
        BulkMove.Label = picked.Count > 0 ? $"Move to folder... ({picked.Count})" : "Move to folder...";
        BulkDelete.Label = picked.Count > 0 ? $"Delete ({picked.Count})" : "Delete";
        BulkPutBack.IsEnabled = picked.Any(e => e.MovedFrom is not null);
        ToolTipService.SetToolTip(BulkMove, picked.Count > 0 ? null : "Check one or more conversations to move.");
    }

    private void OnBulkMove(object sender, RoutedEventArgs e) => _ = MoveTo(Checked);
    private void OnBulkPutBack(object sender, RoutedEventArgs e) => PutBack(Checked.Where(x => x.MovedFrom is not null).ToList());
    private void OnBulkDelete(object sender, RoutedEventArgs e) => Delete(Checked);

    /// <summary>Files conversations under another folder in History. Their transcripts stay where they are.</summary>
    private async Task MoveTo(List<HistoryEntry> entries)
    {
        if (entries.Count == 0) return;
        if (await new FolderPicker(App.WindowId).PickSingleFolderAsync() is not { } picked) return;
        var before = entries.Select(e => new HistoryMove(e.SessionId, e.MovedFrom is null ? null : e.Folder)).ToList();
        if (!Try(() => HistoryFolders.Move(Deck.History, entries.Select(e => new HistoryMove(e.SessionId, picked.Path)).ToList()))) return;
        Reload();
        var noun = entries.Count == 1 ? "conversation" : "conversations";
        Notice?.Invoke($"Moved {entries.Count} {noun} to {Path.GetFileName(picked.Path.TrimEnd('\\', '/'))}.", "Undo", () =>
        {
            foreach (var move in before) Try(() => HistoryFolders.Move(Deck.History, move.SessionId, move.Folder));
            Reload();
        });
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

    private async void OnAddSubfolder(object sender, RoutedEventArgs e)
    {
        if (await new FolderPicker(App.WindowId).PickSingleFolderAsync() is not { } parent) return;
        var name = await Ask("Add a subfolder", $"A new folder inside {parent.Path}.", "", "Add folder", 200);
        if (string.IsNullOrWhiteSpace(name)) return;
        if (Try(() => Folders.MakeDir(parent.Path, name))) Notice?.Invoke($"Added {name} in {parent.Path}.", null, null);
    }

    private async void OnRecycleFolder(object sender, RoutedEventArgs e)
    {
        if (await new FolderPicker(App.WindowId).PickSingleFolderAsync() is not { } picked) return;
        var openIn = Recycle.OpenIn(Deck.Live.Sessions);
        if (Recycle.Refusal(picked.Path, openIn) is { } refusal)
        {
            ShowError(refusal);
            return;
        }
        // The button says "empty", so a folder with anything in it is left alone.
        if (Directory.EnumerateFileSystemEntries(picked.Path).Any())
        {
            ShowError($"{picked.Path} has files or folders in it. Only an empty folder is deleted from here.");
            return;
        }
        if (!await Ui.Confirm(this, "Move folder to the Recycle Bin?", $"This moves the empty folder on disk to the Windows Recycle Bin:\n\n{picked.Path}", "Move to Recycle Bin")) return;
        if (Try(() => Recycle.RecycleFolder(picked.Path, openIn))) Notice?.Invoke($"Moved {picked.Path} to the Recycle Bin.", null, null);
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

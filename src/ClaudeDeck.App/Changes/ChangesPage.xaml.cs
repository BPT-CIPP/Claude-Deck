using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ClaudeDeck.App.ChangesViews;

/// <summary>A turn that changed files, as a row of the turns list (and an entry of the narrow window's turn box).</summary>
public sealed class TurnRow
{
    internal TurnRow(TimelineTurn turn, int number)
    {
        Turn = turn;
        Number = number;
        var at = turn.Ts is { } t ? DateTimeOffset.FromUnixTimeMilliseconds(t).LocalDateTime : (DateTime?)null;
        var when = at is null ? "" : at.Value.Date == DateTime.Today ? at.Value.ToString("t") : at.Value.ToString("MMM d, t");
        Header = when == "" ? $"Turn {number}" : $"Turn {number} · {when}";
        Prompt = turn.Prompt.Replace("\r", " ").Replace("\n", " ").Trim();
        var files = turn.Files.Count;
        FilesText = $"{files} file{(files == 1 ? "" : "s")} ·";
        Added = $"+{turn.Added}";
        Removed = $"-{turn.Removed}";
        var shortPrompt = Prompt.Length > 60 ? Prompt[..60] + "..." : Prompt;
        Choice = $"Turn {number}: {shortPrompt} ({(when == "" ? "" : when + ", ")}{files} file{(files == 1 ? "" : "s")})";
        Narration = $"Turn {number}, {when}, {Prompt}, {files} file{(files == 1 ? "" : "s")} changed, {turn.Added} lines added, {turn.Removed} removed";
    }

    internal TimelineTurn Turn { get; }
    public int Number { get; }
    public string Header { get; }
    public string Prompt { get; }
    public string FilesText { get; }
    public string Added { get; }
    public string Removed { get; }
    public string Choice { get; }
    public string Narration { get; }
}

/// <summary>A file one turn changed, as a row of the files table.</summary>
public sealed class FileRow
{
    internal FileRow(TimelineFile file)
    {
        File = file;
        Rel = file.Rel;
        FullPath = file.Path;
        Status = StatusOf(file);
        var counted = file.Added is not null;
        Added = counted ? $"+{file.Added}" : "";
        Removed = counted ? $"-{file.Removed}" : "";
        LinesNote = !counted && file.Large && !file.Binary ? "Large file" : "";
        var lines = counted ? $", {file.Added} lines added, {file.Removed} removed" : "";
        Narration = $"{Rel}, {Status}{(Status == Change(file) ? "" : $", {Change(file).ToLowerInvariant()}")}{lines}";
    }

    internal TimelineFile File { get; }
    public string Rel { get; }
    public string FullPath { get; }
    public string Status { get; }
    public string Added { get; }
    public string Removed { get; }
    public string LinesNote { get; }
    public string Narration { get; }

    private static string Change(TimelineFile f) => f.Change switch { "created" => "Created", "deleted" => "Deleted", _ => "Edited" };

    /// <summary>The one label the status column shows: what stops a diff or restore first, then what happened.</summary>
    internal static string StatusOf(TimelineFile f) =>
        f.Unknown ? "Checkpoint missing" : f.Binary ? "Binary" : f.Outside ? "Changed outside Claude" : Change(f);
}

/// <summary>
/// Changes: the files a conversation's turns changed, from Claude Code's own file checkpoints, with
/// each file's diff, and restoring files to how they were before a turn (with Undo).
/// </summary>
public sealed partial class ChangesPage : UserControl
{
    private const double NarrowBelow = 1100;
    // Undo ids of the last restore made from here, per conversation. Timeline offers no way to ask
    // for a pending undo, so only restores made in this window can be undone from the page.
    private readonly Dictionary<string, string> undoIds = [];
    private Timeline? timeline;
    private TimelineView? view;
    private List<TurnRow> turns = [];
    private string? sessionId;
    private string backTo = "sessions";
    private int loads;
    private int diffs;
    private bool syncing;
    private bool narrow;
    private double dragFrom;

    /// <summary>Go back: the name of the view this page was opened from ("sessions" or "history").</summary>
    public event Action<string>? BackWanted;
    /// <summary>A passing notice for the window to show: its text, and an action's label and what it does.</summary>
    public event Action<string, string?, Action?>? Notice;

    public ChangesPage()
    {
        InitializeComponent();
        Splitter.Line = Themes.Brush("DeckBorderSubtleBrush");
        Splitter.DragStarted += () => dragFrom = TurnsColumn.Width.Value;
        Splitter.Dragged += delta => TurnsColumn.Width = new GridLength(Math.Clamp(dragFrom + delta, 200, 420));
        Splitter.Reset += () => TurnsColumn.Width = new GridLength(240);
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
        ShowUndo();
    }

    // One for the page, so the transcripts it has read and the line counts it worked out are kept.
    private Timeline Timeline => timeline ??= new Timeline(Deck.History);

    /// <summary>Shows a conversation's changes: its session id, its title, and the view to go back to.</summary>
    public void Open(string sessionId, string title, string backTo)
    {
        this.sessionId = sessionId;
        this.backTo = backTo;
        var name = string.IsNullOrWhiteSpace(title) ? "Untitled conversation" : title.Length > 60 ? title[..60] + "..." : title;
        Crumbs.ItemsSource = new List<string> { backTo == "history" ? "History" : "Sessions", name, "Changes" };
        view = null;
        turns = [];
        TurnsList.ItemsSource = TurnBox.ItemsSource = null;
        FilesList.ItemsSource = null;
        ShowFile(null);
        ShowUndo();
        Reload();
    }

    private bool Running(string id) => Deck.Live.Sessions.Any(s => s.SessionId == id && s.State == "running");

    // ---- reading -------------------------------------------------------------------------------
    private async void Reload()
    {
        if (sessionId is not { } id) return;
        var load = ++loads;
        var keepTurn = Selected?.Turn.MessageId;
        var keepFile = (FilesList.SelectedItem as FileRow)?.File.Key;
        ErrorBar.IsOpen = false;
        Body.Visibility = Empty.Visibility = Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Visible;
        LoadingRing.IsActive = true;
        RestoreButton.IsEnabled = false;
        var running = Running(id);
        TimelineView? read = null;
        try { read = await Task.Run(() => Timeline.List(id, running)); }
        catch (UserError error) { if (load == loads) ShowError(error.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (load == loads) ShowError($"Couldn't read this conversation's changes ({ex.Message}). Try Refresh.");
        }
        if (load != loads) return; // opened again meanwhile: that load shows instead
        LoadingPanel.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = false;
        view = read;
        if (read is null) return;

        // Turns are numbered among all of the conversation's prompts, newest first; only those
        // that changed files are listed.
        var count = read.Turns.Count;
        turns = read.Turns.Select((t, i) => new TurnRow(t, count - i)).Where(r => r.Turn.Files.Count > 0).ToList();
        TurnsHeader.Text = $"Turns ({turns.Count})";
        if (turns.Count == 0)
        {
            Empty.Visibility = Visibility.Visible;
            ShowRestore();
            EmptyRefresh.Focus(FocusState.Programmatic); // so Esc reaches the page
            return;
        }
        Body.Visibility = Visibility.Visible;
        syncing = true;
        TurnsList.ItemsSource = turns;
        TurnBox.ItemsSource = turns;
        syncing = false;
        var pick = turns.FirstOrDefault(t => t.Turn.MessageId == keepTurn) ?? turns[0];
        SelectTurn(pick, keepFile);
        if (narrow) TurnBox.Focus(FocusState.Programmatic);
        else (TurnsList.ContainerFromItem(pick) as Control ?? TurnsList).Focus(FocusState.Programmatic);
    }

    // The list and the box are kept on the same turn.
    private TurnRow? Selected => TurnsList.SelectedItem as TurnRow;

    private void OnTurnSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing && TurnsList.SelectedItem is TurnRow row) SelectTurn(row, null);
    }

    private void OnTurnBoxSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing && TurnBox.SelectedItem is TurnRow row) SelectTurn(row, null);
    }

    // The list and the narrow window's box show the same turn.
    private void SelectTurn(TurnRow row, string? keepFile)
    {
        syncing = true;
        TurnsList.SelectedItem = row;
        TurnBox.SelectedItem = row;
        syncing = false;
        var files = row.Turn.Files.Select(f => new FileRow(f)).ToList();
        FilesHeader.Text = $"Files in turn {row.Number} ({files.Count})";
        FilesList.ItemsSource = files;
        FilesList.SelectedItem = files.FirstOrDefault(f => f.File.Key == keepFile) ?? files.FirstOrDefault();
        ShowRestore();
    }

    private void OnFileSelected(object sender, SelectionChangedEventArgs e) => ShowFile(FilesList.SelectedItem as FileRow);

    private async void ShowFile(FileRow? row)
    {
        var shown = ++diffs;
        if (row is null || Selected is not { } turn || sessionId is not { } id)
        {
            DiffHeader.Visibility = Visibility.Collapsed;
            Diff.Clear();
            return;
        }
        DiffHeader.Visibility = Visibility.Visible;
        DiffPath.Text = row.Rel;
        ToolTipService.SetToolTip(DiffPath, row.FullPath);
        DiffStatus.Text = row.Status;
        Diff.ShowLoading();
        try
        {
            var diff = await Task.Run(() => Timeline.Diff(id, turn.Turn.MessageId, row.File.Key));
            if (shown == diffs) Diff.ShowDiff(diff);
        }
        catch (UserError error) { if (shown == diffs) Diff.ShowMessage(error.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (shown == diffs) Diff.ShowMessage($"Couldn't read this file's versions ({ex.Message}).");
        }
    }

    // ---- the layout ----------------------------------------------------------------------------
    // Below 1100 px the turns list gives its width to the files and the diff, and turns are picked
    // from a box above the files instead.
    private void Fit(double width)
    {
        var now = width < NarrowBelow;
        if (now == narrow) return;
        narrow = now;
        TurnsPane.Visibility = Splitter.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        TurnsColumn.Width = narrow ? new GridLength(0) : new GridLength(240);
        TurnBox.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- actions -------------------------------------------------------------------------------
    private void ShowRestore()
    {
        var row = view is null || turns.Count == 0 ? null : Selected;
        RestoreLabel.Text = row is null ? "Restore to before this turn" : $"Restore to before turn {row.Number}";
        // A restore needs at least one file of the turn whose checkpoint Claude Code kept.
        RestoreButton.IsEnabled = row is not null && row.Turn.Files.Any(f => !f.Unknown);
        ToolTipService.SetToolTip(RestoreButton, row is null ? null
            : RestoreButton.IsEnabled ? $"Put every file this turn or a later one changed back the way it was before turn {row.Number}" : "Checkpoint missing for this turn.");
        AutomationProperties.SetName(RestoreButton, RestoreLabel.Text);
    }

    private void ShowUndo()
    {
        UndoButton.IsEnabled = sessionId is not null && undoIds.ContainsKey(sessionId);
        ToolTipService.SetToolTip(UndoButton, UndoButton.IsEnabled ? "Put the files back as they were before the last restore" : "No restore to undo.");
    }

    private void ShowError(string message, Action? retry = null)
    {
        ErrorBar.Message = message;
        if (retry is not null)
        {
            var button = new Button { Content = "Retry" };
            button.Click += (_, _) =>
            {
                ErrorBar.IsOpen = false;
                retry();
            };
            ErrorBar.ActionButton = button;
        }
        else ErrorBar.ActionButton = null;
        ErrorBar.IsOpen = true;
    }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        if (sessionId is not { } id || Selected is not { } row) return;
        ErrorBar.IsOpen = false;
        var running = Running(id);
        RestoreResult preview;
        RestoreButton.IsEnabled = false;
        try { preview = await Task.Run(() => Timeline.Restore(id, row.Turn.MessageId, running, preview: true)); }
        catch (UserError error)
        {
            ShowError(error.Message);
            return;
        }
        finally { ShowRestore(); }
        if (id != sessionId) return;
        if (preview.Files.Count == 0)
        {
            Notice?.Invoke($"The files already match how they were before turn {row.Number}.", null, null);
            return;
        }
        // Open in a terminal: Timeline refuses the restore, and says why, before touching a file.
        if (!preview.Running && !await Confirm(row, preview)) return;
        await Restore(id, row, running);
    }

    private async Task Restore(string id, TurnRow row, bool running)
    {
        RestoreResult result;
        RestoreButton.IsEnabled = false;
        try { result = await Task.Run(() => Timeline.Restore(id, row.Turn.MessageId, running)); }
        catch (UserError error)
        {
            ShowError(error.Message, error.Status == 409 && !running ? () => _ = Restore(id, row, Running(id)) : null);
            return;
        }
        finally { ShowRestore(); }
        if (result.UndoId is { } undoId) undoIds[id] = undoId;
        ShowUndo();
        var n = result.Restored;
        if (n == 0) Notice?.Invoke($"The files already match how they were before turn {row.Number}.", null, null);
        else Notice?.Invoke($"Restored {n} file{(n == 1 ? "" : "s")}.", result.UndoId is null ? null : "Undo", result.UndoId is null ? null : () => _ = Undo(id, result.UndoId));
        if (id == sessionId) Reload();
    }

    /// <summary>Lists what the restore will do to each file, and asks. Cancel is what Enter does.</summary>
    private async Task<bool> Confirm(TurnRow row, RestoreResult preview)
    {
        var n = preview.Files.Count;
        var files = $"{n} file{(n == 1 ? "" : "s")}";
        // Files whose latest change in this turn or a later one was made outside Claude's edit tools.
        var outside = new HashSet<string>(view?.Turns.TakeWhile(t => t.MessageId != row.Turn.MessageId).Append(row.Turn)
            .SelectMany(t => t.Files).Where(f => f.Outside).Select(f => f.Path) ?? [], StringComparer.OrdinalIgnoreCase);
        var list = new StackPanel { Spacing = 4 };
        foreach (var f in preview.Files)
        {
            var action = f.Action switch { "recreate" => "Recreate", "delete" => "Delete", _ => "Overwrite" };
            var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(80) }, new ColumnDefinition() } };
            line.Children.Add(Ui.Text(action, "DeckLaneHeaderStyle", wrap: false));
            var path = new StackPanel { Spacing = 2 };
            var rel = view?.Cwd is { Length: > 0 } cwd && f.Path.StartsWith(cwd.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ? f.Path[(cwd.TrimEnd('\\').Length + 1)..] : f.Path;
            var name = Ui.Text(rel, "DeckCodeStyle");
            ToolTipService.SetToolTip(name, f.Path);
            path.Children.Add(name);
            if (outside.Contains(f.Path))
            {
                var note = Ui.Text("Changed outside Claude: changes made by hand or by a command are replaced too.", "DeckCaptionStyle");
                note.Foreground = Themes.Brush("DeckWarningBrush");
                var warning = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
                warning.Children.Add(new FontIcon { Glyph = "", FontSize = 12, Foreground = Themes.Brush("DeckWarningBrush"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
                Grid.SetColumn(note, 1);
                warning.Children.Add(note);
                path.Children.Add(warning);
            }
            Grid.SetColumn(path, 1);
            line.Children.Add(path);
            AutomationProperties.SetName(line, $"{action} {rel}{(outside.Contains(f.Path) ? ", changed outside Claude" : "")}");
            list.Children.Add(line);
        }
        var body = new StackPanel
        {
            Spacing = 12, Width = 520,
            Children =
            {
                Ui.Text($"These files go back to how they were before turn {row.Number}. That undoes this turn's changes to them and every later turn's. The conversation stays as it is."),
                new ScrollViewer { Content = list, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                Ui.Text("The current versions are saved, so you can undo this restore.", "DeckCaptionStyle"),
            },
        };
        var dialog = new ContentDialog
        {
            Title = $"Restore {files} to before turn {row.Number}?",
            Content = body,
            PrimaryButtonText = $"Restore {files}",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await Ui.Show(dialog, this) == ContentDialogResult.Primary;
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        if (sessionId is { } id && undoIds.TryGetValue(id, out var undoId)) _ = Undo(id, undoId);
    }

    private async Task Undo(string id, string undoId)
    {
        ErrorBar.IsOpen = false;
        try
        {
            var done = await Task.Run(() => Timeline.Undo(undoId));
            Notice?.Invoke($"Restore undone: {done.Restored} file{(done.Restored == 1 ? "" : "s")} put back.", null, null);
            Forget(id, undoId);
        }
        catch (UserError error)
        {
            ShowError(error.Message);
            if (error.Status == 404) Forget(id, undoId); // that restore can no longer be undone
        }
        if (id == sessionId) Reload();
    }

    private void Forget(string id, string undoId)
    {
        if (undoIds.GetValueOrDefault(id) == undoId) undoIds.Remove(id);
        ShowUndo();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Reload();

    private void OnOpenFolder(object sender, RoutedEventArgs e) =>
        Deck.OpenFolder(view?.Cwd ?? (sessionId is null ? null : Deck.History.Get(sessionId)?.Cwd));

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        if (FilesList.SelectedItem is FileRow row) Deck.Copy(row.FullPath);
    }

    // ---- going back ----------------------------------------------------------------------------
    private void OnCrumb(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index < 2) BackWanted?.Invoke(backTo);
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || Ui.DialogOpen) return;
        e.Handled = true;
        BackWanted?.Invoke(backTo);
    }
}

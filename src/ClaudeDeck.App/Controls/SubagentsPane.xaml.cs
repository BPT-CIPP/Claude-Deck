using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClaudeDeck.App.Controls;

/// <summary>One subagent as a row. The same row is kept as the subagent changes, so the list keeps its place.</summary>
public sealed class SubagentItem(SubagentInfo info, long now) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public SubagentInfo Info { get; private set; } = info;
    private long now = now;

    public string Lamp => SubagentStatus.Lamp(Info.Status);
    public string Description => Info.Description;

    /// <summary>What a screen reader says for the row: the description, then type, size, time and status.</summary>
    public string Narration => $"{Info.Description}, {SubLine}";

    /// <summary>Agent type, tokens, how long, and the status in words (the lamp is never the only sign).</summary>
    public string SubLine
    {
        get
        {
            var parts = new List<string> { Info.AgentType };
            if (Info.Tokens > 0) parts.Add($"{ContextMeter.Count(Info.Tokens)} tokens");
            if (Info.DurationMs(now) is { } ms) parts.Add(SubagentStatus.Duration(ms));
            parts.Add(SubagentStatus.Label(Info.Status));
            return string.Join(" · ", parts);
        }
    }

    public void Update(SubagentInfo info, long time)
    {
        Info = info;
        now = time;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty)); // every property
    }
}

/// <summary>
/// The subagents inspector: a session's subagents as rows (lamp, description, type, tokens, time,
/// status), and for a chosen row its last messages in a <see cref="TranscriptView"/>. Read-only.
/// The window gives it the list with <see cref="SetAgents"/> whenever it changes.
/// </summary>
public sealed partial class SubagentsPane : UserControl
{
    private readonly ObservableCollection<SubagentItem> items = [];
    private IReadOnlyList<SubagentInfo> agents = [];
    private string? openId;
    private string? openStamp;
    private int reading;
    private bool loading;

    /// <summary>Whether the pane has its own Close button (a dialog has one of its own).</summary>
    public bool ShowCloseButton
    {
        set => CloseButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The Close button was pressed.</summary>
    public event Action? CloseRequested;

    public SubagentsPane()
    {
        InitializeComponent();
        List.ItemsSource = items;
        Detail.EmptyMessage = "No messages from this subagent yet.";
        ShowList();
        KeyDown += OnPaneKey;
    }

    /// <summary>Esc steps back: from a subagent's messages to the list, then out of the pane (a dialog closes itself on Esc).</summary>
    private void OnPaneKey(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape || e.Handled || Detail.IsFindOpen) return;
        if (BackButton.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            OnBack(this, new RoutedEventArgs());
        }
        else if (CloseButton.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            OnClose(this, new RoutedEventArgs());
        }
    }

    /// <summary>Takes the latest list (and the time it is measured at). A subagent that is open reloads when its transcript has grown.</summary>
    public void SetAgents(IReadOnlyList<SubagentInfo> latest, long now)
    {
        loading = false;
        agents = latest;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (!latest.Any(a => a.AgentId == items[i].Info.AgentId)) items.RemoveAt(i);
        }
        for (var i = 0; i < latest.Count; i++)
        {
            var at = IndexOf(latest[i].AgentId);
            if (at < 0) items.Insert(i, new SubagentItem(latest[i], now));
            else
            {
                items[at].Update(latest[i], now);
                if (at != i) items.Move(at, i);
            }
        }
        if (openId is not null && latest.All(a => a.AgentId != openId)) openId = null;
        Refresh();
        if (openId is not null) _ = LoadDetail(reset: false);
    }

    private int IndexOf(string id)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Info.AgentId == id) return i;
        }
        return -1;
    }

    /// <summary>Another session is shown and its subagents have not been read yet: the pane says it is loading until <see cref="SetAgents"/> gives the list.</summary>
    public void BeginLoading()
    {
        items.Clear();
        agents = [];
        loading = true;
        ShowList();
    }

    /// <summary>Back to the list (a different session was picked, say).</summary>
    public void ShowList()
    {
        openId = null;
        openStamp = null;
        Refresh();
    }

    private void Refresh()
    {
        var detail = openId is not null && agents.FirstOrDefault(a => a.AgentId == openId) is not null;
        var info = detail ? agents.First(a => a.AgentId == openId) : null;
        BackButton.Visibility = DetailLine.Visibility = Detail.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = !detail && agents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LoadingPanel.Visibility = !detail && agents.Count == 0 && loading ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = !detail && agents.Count == 0 && !loading ? Visibility.Visible : Visibility.Collapsed;
        Title.Text = info is null ? (loading ? "Subagents" : $"Subagents ({agents.Count})") : info.Description;
        if (info is not null)
        {
            var parts = new List<string> { info.AgentType };
            if (info.Model is { Length: > 0 } model) parts.Add(model);
            parts.Add(SubagentStatus.Label(info.Status));
            if (info.Tokens > 0) parts.Add($"{ContextMeter.Count(info.Tokens)} tokens");
            if (info.ToolCalls > 0) parts.Add($"{info.ToolCalls} tool call{(info.ToolCalls == 1 ? "" : "s")}");
            DetailLine.Text = string.Join(" · ", parts);
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SubagentItem item) Open(item);
    }

    private void Open(SubagentItem item)
    {
        openId = item.Info.AgentId;
        openStamp = null;
        Detail.Reset();
        Refresh();
        _ = LoadDetail(reset: true);
        // The row that had focus is hidden now; the keyboard moves to Back.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded) BackButton.Focus(FocusState.Keyboard);
        });
    }

    /// <summary>Reads the open subagent's last messages off the UI thread; skipped while its file is unchanged.</summary>
    private async Task LoadDetail(bool reset)
    {
        if (openId is not { } id || agents.FirstOrDefault(a => a.AgentId == id) is not { } info) return;
        if (Interlocked.Exchange(ref reading, 1) == 1) return;
        try
        {
            string? stamp = null;
            try
            {
                var file = new FileInfo(info.File);
                stamp = $"{file.Length}:{file.LastWriteTimeUtc.Ticks}";
            }
            catch (IOException) { /* gone for now */ }
            if (stamp is null || stamp == openStamp) return;
            if (reset) Detail.SetLoading(true);
            List<TranscriptItem> read;
            try { read = await Task.Run(() => History.ReadSubagentTranscript(info.File, 60)); }
            catch (IOException) { return; } // being written; the next refresh reads it
            if (openId != id) return; // another was opened, or the list was shown again
            openStamp = stamp;
            Detail.SetLoading(false);
            // The first read starts at the newest message. A refresh keeps the reader's place (or follows the end when the reader is there).
            Detail.SetItems(read, keepPosition: !reset);
            if (reset) Detail.ScrollToEnd();
        }
        finally
        {
            Interlocked.Exchange(ref reading, 0);
        }
    }

    /// <summary>For the smoke picture: opens the first subagent.</summary>
    internal void OpenForCapture()
    {
        if (items.Count == 0) return;
        Open(items[0]);
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        var id = openId;
        ShowList();
        Detail.Reset();
        // Back is hidden now; focus returns to the row that was open.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsLoaded) return;
            var item = items.FirstOrDefault(i => i.Info.AgentId == id) ?? items.FirstOrDefault();
            if (item is not null && List.ContainerFromItem(item) is Control row && row.Focus(FocusState.Keyboard)) return;
            List.Focus(FocusState.Keyboard);
        });
    }

    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}

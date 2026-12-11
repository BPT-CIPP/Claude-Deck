using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClaudeDeck.App;

/// <summary>
/// The plan usage meter in the title bar: how much of the current 5-hour session limit is used, at a
/// glance. Its popover has that limit, then the weekly limits, each with when it resets, and the
/// conversations that used the most tokens this week. It reads account data only; no model runs.
/// </summary>
internal sealed class UsageMeter
{
    private readonly UsageMonitor monitor = new();
    private readonly Button button = new() { Padding = new Thickness(8, 4, 8, 4), MinHeight = 32 };
    private readonly TextBlock label = new();
    private readonly ProgressBar bar = new() { Width = 48, Maximum = 100, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly StackPanel popover = new() { Width = 380, Spacing = 10 };
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMinutes(5) };

    /// <summary>A conversation in the "most tokens" list was clicked: its session id.</summary>
    public event Action<string>? ConversationWanted;

    public Button Button => button;

    public UsageMeter()
    {
        label.Style = Ui.Style("DeckCaptionStyle");
        label.VerticalAlignment = VerticalAlignment.Center;
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { label, bar } };
        button.Flyout = new Flyout { Content = popover, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        ToolTipService.SetToolTip(button, "Plan usage");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Plan usage");
        button.Flyout.Opening += (_, _) => Fill(monitor.State);
        var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        monitor.Changed += state => ui.TryEnqueue(() => Show(state));
        poll.Tick += (_, _) => Refresh(force: false);
        Show(monitor.State);
    }

    public void Start()
    {
        Refresh(force: false);
        poll.Start();
    }

    public void Stop()
    {
        poll.Stop();
        monitor.Dispose();
    }

    private void Refresh(bool force) => Task.Run(() =>
    {
        try { monitor.Refresh(force); } catch (Exception ex) { Log.Write($"Plan usage: {ex.Message}"); }
    });

    /// <summary>
    /// The current 5-hour session limit: "session" in Claude Code's list of limits, "five_hour" in
    /// the older reply. Picked by kind, since Claude Code may mark a weekly limit as the active one.
    /// </summary>
    private static UsageLimit? SessionLimit(UsageState state) =>
        state.Limits.FirstOrDefault(l => l.Kind is "session" or "five_hour" || l.Name == "Session");

    /// <summary>A bar's color says how near the limit is; the number beside it says the same.</summary>
    private static void Tint(ProgressBar bar, int percent)
    {
        if (percent >= 95) bar.Foreground = Themes.Brush("DeckDangerBrush");
        else if (percent >= 80) bar.Foreground = Themes.Brush("DeckWarningBrush");
        else bar.ClearValue(Control.ForegroundProperty);
    }

    private void Show(UsageState state)
    {
        var session = SessionLimit(state);
        label.Text = session is null ? "Plan usage" : $"5-hour {session.Percent}%";
        bar.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        if (session is not null)
        {
            bar.Value = Math.Clamp(session.Percent, 0, 100);
            Tint(bar, session.Percent);
        }
        var said = session is null ? "Plan usage" : $"Plan usage: {session.Percent} percent of the 5-hour limit used. {Resets(session.ResetsAt)}";
        ToolTipService.SetToolTip(button, session is null ? "Plan usage" : $"5-hour limit: {session.Percent}% used. {Resets(session.ResetsAt)}. Click for the weekly limits.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, said);
        if (popover.XamlRoot is not null) Fill(state);
    }

    private static string Resets(long? at)
    {
        if (at is not { } time) return "";
        var left = DateTimeOffset.FromUnixTimeMilliseconds(time) - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero) return "Resets now";
        return left.TotalHours < 24 ? $"Resets in {(int)left.TotalHours}h {left.Minutes}m" : $"Resets {DateTimeOffset.FromUnixTimeMilliseconds(time).LocalDateTime:ddd HH:mm}";
    }

    private void Fill(UsageState state)
    {
        popover.Children.Clear();
        var refresh = Ui.Button("Refresh", () => Refresh(force: true));
        var checkedAt = state.FetchedAt is { } t ? $"Checked {Deck.Ago(t)} ago".Replace("now ago", "just now") : "";
        var head = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
        head.Children.Add(Ui.Text("Plan usage", "DeckSectionTitleStyle"));
        var when = Ui.Text(checkedAt, "DeckCaptionStyle", wrap: false);
        when.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(when, 1);
        head.Children.Add(when);
        Grid.SetColumn(refresh, 2);
        head.Children.Add(refresh);
        popover.Children.Add(head);

        if (!string.IsNullOrEmpty(state.Message)) popover.Children.Add(Ui.Text(state.Message, "DeckCaptionStyle"));
        void Limit(UsageLimit limit)
        {
            var row = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
            row.Children.Add(Ui.Text(limit.Long, wrap: false));
            var percent = Ui.Text($"{limit.Percent}%", "DeckBodyStrongStyle", wrap: false);
            Grid.SetColumn(percent, 1);
            row.Children.Add(percent);
            var limitBar = new ProgressBar { Value = Math.Clamp(limit.Percent, 0, 100), Maximum = 100 };
            Tint(limitBar, limit.Percent);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(limitBar, $"{limit.Long}, {limit.Percent} percent used");
            popover.Children.Add(new StackPanel { Spacing = 4, Children = { row, limitBar, Ui.Text(Resets(limit.ResetsAt), "DeckCaptionStyle") } });
        }
        // The 5-hour limit the button shows, then the weekly ones, then any other.
        var session = SessionLimit(state);
        if (session is not null) Limit(session);
        var rest = state.Limits.Where(l => l != session).ToList();
        if (rest.Count > 0)
        {
            popover.Children.Add(new Border { Height = 1, Background = Themes.Brush("DeckBorderSubtleBrush") });
            popover.Children.Add(Ui.Text("Weekly limits", "DeckLaneHeaderStyle"));
            foreach (var limit in rest.OrderBy(l => l.Name.StartsWith("Week", StringComparison.Ordinal) ? 0 : 1)) Limit(limit);
        }

        // The plan week: since its weekly reset when the plan gave one, else the last seven days.
        var window = MostTokens.Window(state, Clock.Now());
        var rows = MostTokens.Rows(Deck.History.UsageSince(window.Since));
        popover.Children.Add(new Border { Height = 1, Background = Themes.Brush("DeckBorderSubtleBrush") });
        var heading = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        heading.Children.Add(Ui.Text("Most tokens this week", "DeckLaneHeaderStyle", wrap: false));
        var since = Ui.Text(window.Caption, "DeckCaptionStyle", wrap: false);
        Grid.SetColumn(since, 1);
        heading.Children.Add(since);
        popover.Children.Add(heading);
        if (rows.Count == 0)
        {
            popover.Children.Add(Ui.Text("No token usage recorded this week", "DeckCaptionStyle"));
            return;
        }
        foreach (var row in rows.Take(MostTokens.PopoverRows)) popover.Children.Add(TokenRowButton(row, Wanted));
        var all = Ui.Button("Show all", () =>
        {
            button.Flyout.Hide();
            _ = OpenAll?.Invoke(BuildMostTokens());
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(all, "Show all conversations by tokens this week");
        all.HorizontalAlignment = HorizontalAlignment.Right;
        popover.Children.Add(all);
    }

    // A conversation was chosen: the flyout closes and History opens it.
    private void Wanted(string id)
    {
        button.Flyout.Hide();
        ConversationWanted?.Invoke(id);
    }

    /// <summary>Shows a dialog (the window's own, which keeps one at a time); set by the window. "Show all" uses it.</summary>
    public Func<ContentDialog, Task>? OpenAll { get; set; }

    /// <summary>The full "Most tokens this week" list, from the latest reading, for the popover's Show all and the palette.</summary>
    internal MostTokensDialog BuildMostTokens()
    {
        var window = MostTokens.Window(monitor.State, Clock.Now());
        return new MostTokensDialog(window, MostTokens.Rows(Deck.History.UsageSince(window.Since)), id => ConversationWanted?.Invoke(id));
    }

    /// <summary>The popover's content, filled from the latest reading and taken out of its flyout (for tools\smoke-app.ps1's pictures).</summary>
    internal FrameworkElement PopoverForCapture()
    {
        Fill(monitor.State);
        ((Flyout)button.Flyout).Content = null;
        return popover;
    }

    /// <summary>One conversation of the list: its title, its folder, and its tokens (digits of equal width, so they line up).</summary>
    internal static Button TokenRowButton(TokenRow row, Action<string> open)
    {
        var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
        var title = Ui.Text(row.Title, wrap: false);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        line.Children.Add(title);
        var folder = Ui.Text(row.Folder, "DeckCaptionStyle", wrap: false);
        folder.MaxWidth = 120;
        folder.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(folder, 1);
        line.Children.Add(folder);
        var count = Ui.Text(Deck.Count(row.Tokens), "DeckCaptionStyle", wrap: false);
        count.MinWidth = 44;
        count.HorizontalTextAlignment = TextAlignment.Right;
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
        Grid.SetColumn(count, 2);
        line.Children.Add(count);
        var go = new Button { Content = line, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 4, 8, 4) };
        ToolTipService.SetToolTip(go, $"{row.Title}\n{(string.IsNullOrEmpty(row.Cwd) ? "No folder" : row.Cwd)}\n{row.Tokens:N0} tokens");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(go, $"{row.Title}, {row.Folder}, {Deck.Count(row.Tokens)} tokens. Open in History");
        go.Click += (_, _) => open(row.SessionId);
        return go;
    }
}

/// <summary>
/// Every conversation that used tokens since the week began, most first: search by title or folder,
/// narrow to a folder, and click one to open it in History.
/// </summary>
internal sealed class MostTokensDialog : ContentDialog
{
    private readonly IReadOnlyList<TokenRow> rows;
    private readonly TextBox search = new() { PlaceholderText = "Search conversations", IsSpellCheckEnabled = false };
    private readonly ComboBox folders = new() { MinWidth = 160, MaxWidth = 220 };
    private readonly TextBlock count = Ui.Text("", "DeckCaptionStyle");
    private readonly StackPanel list = new();
    private readonly Action<string> open;
    private string? chosen;
    private bool filling;

    public MostTokensDialog(TokenWindow window, IReadOnlyList<TokenRow> rows, Action<string> open)
    {
        this.rows = rows;
        this.open = open;
        Style = Ui.Style("DefaultContentDialogStyle");
        Resources["ContentDialogMaxWidth"] = 668.0;
        Title = "Most tokens this week";
        CloseButtonText = "Close";
        var body = new StackPanel { MaxWidth = 620, MinWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch, Spacing = 8 };
        body.Children.Add(Ui.Text(window.Caption, "DeckCaptionStyle"));
        if (rows.Count == 0)
        {
            body.Children.Add(Ui.Text("No token usage recorded this week", "DeckCaptionStyle"));
            Content = body;
            return;
        }
        folders.Items.Add("All folders");
        foreach (var name in MostTokens.Folders(rows)) folders.Items.Add(name);
        folders.SelectedIndex = 0;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Search conversations");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(folders, "Folder");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(count, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var filters = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        filters.Children.Add(search);
        Grid.SetColumn(folders, 1);
        filters.Children.Add(folders);
        body.Children.Add(filters);
        body.Children.Add(count);
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380, HorizontalScrollMode = ScrollMode.Disabled });
        Content = body;
        search.TextChanged += (_, _) => Fill();
        folders.SelectionChanged += (_, _) =>
        {
            if (!filling) Fill();
        };
        Opened += (_, _) => search.Focus(FocusState.Programmatic);
        // History opens once the dialog has gone, so it takes the keyboard.
        Closed += (_, _) =>
        {
            if (chosen is not null) open(chosen);
        };
        Fill();
    }

    /// <summary>The dialog's content, taken out of it (for tools\smoke-app.ps1's pictures, which leave dialogs out).</summary>
    internal FrameworkElement TakeContent()
    {
        var content = (FrameworkElement)Content;
        Content = null;
        return content;
    }

    private void Fill()
    {
        var folder = folders.SelectedIndex > 0 ? folders.SelectedItem as string : null;
        var found = MostTokens.Filter(rows, search.Text, folder);
        list.Children.Clear();
        if (found.Count == 0)
        {
            count.Text = "No conversations match.";
            list.Children.Add(Ui.Button("Clear filter", () =>
            {
                filling = true;
                search.Text = "";
                folders.SelectedIndex = 0;
                filling = false;
                Fill();
            }));
            return;
        }
        count.Text = found.Count == rows.Count ? $"{found.Count} conversation{(found.Count == 1 ? "" : "s")}" : $"{found.Count} of {rows.Count} conversations";
        foreach (var row in found)
        {
            list.Children.Add(UsageMeter.TokenRowButton(row, id =>
            {
                chosen = id;
                Hide();
            }));
        }
    }
}

/// <summary>
/// Claude Code itself: which program is used, its version, whether a newer one is out, and
/// "Update now" (Claude Code's own `claude update`, run only when asked).
/// </summary>
internal sealed class ClaudeWatch
{
    private readonly ClaudeUpdater updater = new();
    private readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly DispatcherTimer npm = new() { Interval = TimeSpan.FromHours(6) };
    private string? stamp;
    private bool offered;

    public string? Path { get; private set; }
    public string? Version { get; private set; }
    public ClaudeRelease? Latest { get; private set; }
    public AutoUpdate Auto { get; private set; } = new(true, null, "latest");
    public bool Updating => updater.Running;

    /// <summary>Something about Claude Code changed: redraw what shows it.</summary>
    public event Action? Changed;
    /// <summary>A newer Claude Code is out (told once per version): the version.</summary>
    public event Action<string>? UpdateOffered;
    public event Action<string, string?, Action?>? Notice;

    public ClaudeWatch()
    {
        watch.Tick += (_, _) => Detect();
        npm.Tick += (_, _) => CheckLatest();
    }

    /// <param name="probe">Also ask Claude Code for its model list when its version is new to Claude Deck.</param>
    public void Start(bool probe)
    {
        Detect(then: () =>
        {
            CheckLatest();
            if (probe) RefreshModels();
        });
        watch.Start();
        npm.Start();
    }

    /// <summary>
    /// The model menus list the versions Claude Code itself offers. That list is asked of Claude
    /// Code once per version of it (a short-lived claude process, no prompt sent) and kept in
    /// models.json.
    /// </summary>
    private void RefreshModels()
    {
        var (path, version) = (Path, Version);
        if (path is null || version is null) return;
        Task.Run(() =>
        {
            try
            {
                if (Models.Load().ClaudeVersion == version) return;
                // As for any other way of starting Claude Code: only on the Claude plan.
                if (!Prefs.Load().AllowApiBilling && Billing.FindApiBilling().Count > 0) return;
                var pid = 0;
                var models = Models.Probe(path, started =>
                {
                    pid = started;
                    Deck.Live.Ignore(started);
                });
                if (pid != 0) Deck.Live.Release(pid);
                Models.Remember(models, version);
            }
            catch (Exception ex) { Log.Write($"Model list: {ex.Message}"); }
        });
    }

    public void Stop()
    {
        watch.Stop();
        npm.Stop();
    }

    /// <summary>Finds Claude Code and asks its version again when its file has changed.</summary>
    public void Detect(Action? then = null)
    {
        var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Task.Run(() =>
        {
            var program = ClaudeLocator.Locate(Prefs.Load().ClaudePath);
            var now = program is null ? null : ClaudeCode.Stamp(program.Path);
            var version = Version;
            if (program?.Path != Path || now != stamp) version = program is null ? null : ClaudeCode.Version(program.Path);
            var auto = ClaudeCode.AutoUpdateStatus();
            ui.TryEnqueue(() =>
            {
                var changed = program?.Path != Path || version != Version;
                Path = program?.Path;
                stamp = now;
                Version = version;
                Auto = auto;
                if (changed) Changed?.Invoke();
                then?.Invoke();
            });
        });
    }

    /// <summary>
    /// Asks npm which Claude Code is newest: public, about 60 bytes, no sign-in. Skipped when
    /// Claude Code's own updates are off or its non-essential traffic is turned off.
    /// </summary>
    private void CheckLatest()
    {
        var (path, auto, version) = (Path, Auto, Version);
        var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Task.Run(() =>
        {
            ClaudeRelease? latest = null;
            try { latest = ClaudeCode.CheckLatest(path, auto); } catch (Exception ex) { Log.Write($"Newest Claude Code: {ex.Message}"); }
            ui.TryEnqueue(() =>
            {
                Latest = latest;
                Changed?.Invoke();
                if (!offered && ClaudeCode.UpdateAvailable(latest, version))
                {
                    offered = true;
                    UpdateOffered?.Invoke(latest!.Version);
                }
            });
        });
    }

    public bool UpdateAvailable => ClaudeCode.UpdateAvailable(Latest, Version);

    /// <summary>Runs `claude update`, one at a time, and says how it went.</summary>
    public async void Update()
    {
        if (Path is not { } path || updater.Running) return;
        Changed?.Invoke();
        Notice?.Invoke("Updating Claude Code. This can take a minute.", null, null);
        ClaudeUpdateResult result;
        try { result = await Task.Run(() => updater.Update(path, Version)); }
        catch (Exception ex)
        {
            Notice?.Invoke($"Claude Code could not be updated: {ex.Message}", null, null);
            Changed?.Invoke();
            return;
        }
        var message = result switch
        {
            { Locked: true } => "Claude Code is in use, so its program file couldn't be replaced. End the sessions that are running, then update again.",
            { Ok: false, NpmLookup: true } => "Claude Code couldn't get the newest version number from npm in time. Try again in a moment.",
            { Ok: false } => $"Claude Code's update did not finish: {result.Reason ?? "no reason given"}.",
            _ when result.After is not null && result.After != result.Before => $"Claude Code is now {result.After}. Sessions already running keep the version they started with.",
            _ => "Claude Code is up to date.",
        };
        Notice?.Invoke(message, null, null);
        offered = false;
        Detect(then: CheckLatest);
    }

    /// <summary>Preferences' rows about Claude Code: its version, and updating it.</summary>
    public IEnumerable<FrameworkElement> PreferenceRows()
    {
        var status = Version is null ? "Not found" : UpdateAvailable ? $"{Version}. {Latest!.Version} is available." : Latest is null ? Version : $"{Version} (up to date)";
        var update = Ui.Button(Updating ? "Updating..." : "Update Claude Code now", Update);
        update.IsEnabled = Path is not null && !Updating;
        yield return Ui.Row("Version", Auto.Enabled ? "Claude Code also updates itself in the terminal sessions it runs." : $"Claude Code's own updates are turned off ({Auto.BlockedBy}).", Ui.Across(Ui.Text(status, "DeckCodeStyle", wrap: false), update));
    }
}

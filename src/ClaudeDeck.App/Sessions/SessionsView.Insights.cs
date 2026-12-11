using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ClaudeDeck.App.Controls;

namespace ClaudeDeck.App.Sessions;

/// <summary>
/// The facts row's insights: the subagents pill and its inspector, the context meter with Compact,
/// and the token breakdown. The logic is in Core (<see cref="SubagentReader"/>, <see cref="ContextMeter"/>,
/// <see cref="TokenBreakdown"/>); this file only draws it.
/// </summary>
public sealed partial class SessionsView
{
    /// <summary>The inspector's width beside the terminal, and the window width below which it opens as a dialog instead.</summary>
    private const double InspectorWidth = 340, DialogBelowWidth = 1100;

    private readonly SubagentReader subagentReader = new();
    private IReadOnlyList<SubagentInfo> subagents = [];
    private string? insightsSession;
    private bool inspectorOpen;
    private Button? subagentsPill;
    private string? factsKey, factsSession;
    private bool tokensFlyoutOpen, factsDirty;
    private int subagentsAgain;
    private bool addingSubagentsFact;
    private SubagentsPane? dialogPane;
    private long subagentsReadAt;
    private int subagentsReading;

    private void InitInsights()
    {
        Inspector.Width = InspectorWidth;
        Inspector.CloseRequested += CloseInspector;
        // The list moves on while a session runs; the open inspector asks again every couple of seconds.
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        clock.Tick += (_, _) =>
        {
            if (inspectorOpen || dialogPane is not null) RefreshSubagents(force: true);
        };
        // Started while the view is in the window; a tick after the window began closing would touch controls being torn down.
        Loaded += (_, _) => clock.Start();
        Unloaded += (_, _) => clock.Stop();
        SizeChanged += (_, _) =>
        {
            // The terminal keeps its width: a window that has become too narrow for the inspector closes it.
            if (inspectorOpen && !InspectorFits) CloseInspector(focus: false);
        };
    }

    private double WindowWidth => XamlRoot?.Size.Width ?? ActualWidth;

    /// <summary>
    /// The inspector goes beside the terminal when the window is wide enough and the session pane still
    /// has its minimum width with the list at its narrowest (the list gives up width first, see ApplyListWidth).
    /// </summary>
    private bool InspectorFits => WindowWidth >= DialogBelowWidth && ActualWidth >= MinViewWidth + InspectorWidth;

    // ---- the subagents -------------------------------------------------------------------------
    /// <summary>Looks at the selected session's subagent files off the UI thread and updates the pill and the inspector.</summary>
    private void RefreshSubagents(bool force = false)
    {
        if (Selected is not { } s) return;
        var file = s.SessionId is null ? null : Deck.History.FileFor(s.SessionId);
        if (file is null)
        {
            SetSubagents(s.Id, []);
            return;
        }
        if (!force && Clock.Now() - subagentsReadAt < 1500) return;
        if (Interlocked.Exchange(ref subagentsReading, 1) == 1)
        {
            // A read is under way (maybe for another session): ask again when it is done.
            if (force) Volatile.Write(ref subagentsAgain, 1);
            return;
        }
        subagentsReadAt = Clock.Now();
        var id = s.Id;
        var running = s.State == "running";
        _ = Task.Run(() =>
        {
            try
            {
                var now = Clock.Now();
                var list = subagentReader.Read(file, now, running);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (Selected?.Id == id) SetSubagents(id, list);
                });
            }
            catch (Exception) { /* a file in the middle of being written; the next read has it */ }
            finally
            {
                Interlocked.Exchange(ref subagentsReading, 0);
                DispatcherQueue.TryEnqueue(() =>
                {
                    // Another session was picked, the session started or ended, or a forced read was skipped meanwhile: read again.
                    var again = Interlocked.Exchange(ref subagentsAgain, 0) == 1;
                    var stale = Selected is not { } now2 || now2.Id != id || (now2.State == "running") != running;
                    if (again || stale) RefreshSubagents(force: true);
                });
            }
        });
    }

    private void SetSubagents(string sessionId, IReadOnlyList<SubagentInfo> list)
    {
        insightsSession = sessionId;
        subagents = list;
        var now = Clock.Now();
        Inspector.SetAgents(list, now);
        dialogPane?.SetAgents(list, now);
        // The pill shows the count and whether any is running; ShowFacts draws the row again only when that changed.
        // (Not from inside AddSubagentsFact: it is drawing the row and uses the list as it stands afterwards.)
        if (!addingSubagentsFact && Selected is { } s) ShowFacts(s);
    }

    /// <summary>
    /// Whether the facts row needs drawing: only when something it shows has changed, so a flyout, focus or a
    /// press in progress isn't lost to a refresh that changed nothing. While the token breakdown is open the
    /// row is left alone and drawn once it closes.
    /// </summary>
    private bool FactsChanged(SessionView s)
    {
        var sub = insightsSession == s.Id ? $"{subagents.Count}:{subagents.Count(a => a.Status == SubagentStatus.Running)}" : "0:0";
        var tokens = s.Tokens is { } t ? string.Join(",", TokenBreakdown.Rows(t, s.SubagentTokens).Select(r => r.Count)) : "";
        var key = string.Join("|", s.Id, s.Cwd, s.GitBranch, s.SessionId, s.Model, s.Command, s.CostUSD, s.UserTurns, s.ContextTokens, tokens,
            s.State, s.Status, s.IsExternal, sub, ActualTheme, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Models.LoadCached()));
        if (key == factsKey && factsSession == s.Id && Facts.Children.Count > 0) return false;
        if (tokensFlyoutOpen && factsSession == s.Id)
        {
            factsDirty = true;
            return false;
        }
        factsKey = key;
        factsSession = s.Id;
        return true;
    }

    /// <summary>The "N subagents" pill, first in the facts row; hidden when the session has none.</summary>
    private void AddSubagentsFact(SessionView s)
    {
        addingSubagentsFact = true;
        try { RefreshForFacts(s); }
        finally { addingSubagentsFact = false; }
        AddSubagentsPill();
    }

    private void RefreshForFacts(SessionView s)
    {
        if (insightsSession != s.Id)
        {
            // Another session: the list starts empty and fills in with the first read.
            insightsSession = s.Id;
            subagents = [];
            Inspector.BeginLoading();
            RefreshSubagents(force: true);
        }
        ApplyInspector();
        RefreshSubagents();
    }

    private void AddSubagentsPill()
    {
        subagentsPill = null;
        if (subagents.Count == 0) return;
        var running = subagents.Count(a => a.Status == SubagentStatus.Running);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (running > 0) content.Children.Add(new StatusLamp { Lane = "working", VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = SubagentStatus.Count(subagents.Count), Style = Ui.Style("DeckCaptionStyle"), Foreground = Themes.Brush("DeckTextPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center });
        var pill = new Button
        {
            Content = content, Padding = new Thickness(10, 0, 10, 0), MinHeight = 22, Height = 24, CornerRadius = new CornerRadius(12),
            Background = Themes.Brush("DeckSurfaceElevatedBrush"), BorderBrush = Themes.Brush("DeckBorderSubtleBrush"),
        };
        var summary = running > 0 ? $"{SubagentStatus.Count(subagents.Count)}, {running} running" : SubagentStatus.Count(subagents.Count);
        ToolTipService.SetToolTip(pill, "Show the subagents this session started");
        AutomationProperties.SetName(pill, $"{summary}. Show the subagents.");
        pill.Click += (_, _) => ToggleInspector();
        subagentsPill = pill;
        Facts.Children.Add(pill);
    }

    // ---- the inspector: beside the terminal, or a dialog in a narrow window ---------------------------
    private void ToggleInspector()
    {
        if (inspectorOpen) CloseInspector(focus: false); // the pill keeps focus
        else OpenInspector();
    }

    private async void OpenInspector()
    {
        if (InspectorFits)
        {
            inspectorOpen = true;
            ApplyInspector();
            RefreshSubagents(force: true);
            return;
        }
        if (dialogPane is not null) return;
        var pane = new SubagentsPane { Width = 480, Height = 520, ShowCloseButton = false };
        var dialog = new ContentDialog { Content = pane, CloseButtonText = "Close", DefaultButton = ContentDialogButton.Close };
        pane.SetAgents(subagents, Clock.Now());
        dialogPane = pane;
        RefreshSubagents(force: true);
        try { await Ui.Show(dialog, this); }
        finally { dialogPane = null; }
    }

    private void CloseInspector() => CloseInspector(focus: true);

    /// <summary>Closes the inspector. With <paramref name="focus"/>, the keyboard goes to the terminal, or to the pill when there is none.</summary>
    private void CloseInspector(bool focus)
    {
        inspectorOpen = false;
        ApplyInspector();
        if (!focus) return;
        if (terminalFocused || Selected is { State: "running" }) FocusSurface();
        else subagentsPill?.Focus(FocusState.Keyboard);
    }

    /// <summary>Shows the inspector in its own column when it is open and a session is selected; the terminal takes the rest.</summary>
    private void ApplyInspector()
    {
        Inspector.Visibility = inspectorOpen && Selected is not null ? Visibility.Visible : Visibility.Collapsed;
        ApplyListWidth(); // the list gives up width to the inspector before the terminal does
    }

    // ---- the context meter ---------------------------------------------------------------------
    private static TextBlock FactLabel(string label) =>
        new() { Text = label, Style = Ui.Style("DeckLaneHeaderStyle"), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>"Context  124k / 1M (12%)", a 48 x 5 bar, and Compact from 70% while the session is idle.</summary>
    private void AddContextFact(SessionView s)
    {
        if (s.ContextTokens is not { } tokens) return;
        var window = ContextMeter.WindowFor(ContextMeter.LaunchedModel(s.Command), s.Model, Models.LoadCached().Models, tokens);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(FactLabel("Context"));
        var text = new TextBlock { Text = ContextMeter.Describe(tokens, window), Style = Ui.Style("DeckCaptionStyle"), VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(text);
        if (window is not { } size)
        {
            const string unknown = "The size of this session's context window isn't known, so only the count is shown.";
            ToolTipService.SetToolTip(panel, unknown);
            // The text block is what a screen reader reads, so the name and the explanation sit on it.
            AutomationProperties.SetName(text, $"Context: {ContextMeter.Count(tokens)} tokens");
            AutomationProperties.SetHelpText(text, unknown);
            Facts.Children.Add(panel);
            return;
        }
        var percent = ContextMeter.Percent(tokens, size);
        var fill = ContextMeter.Level(percent) switch { "danger" => "DeckDangerBrush", "warn" => "DeckWarningBrush", _ => "DeckAccentBrush" };
        var bar = new Grid { Width = 48, Height = 5, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = Themes.Brush("DeckBorderStrongBrush") });
        bar.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Background = Themes.Brush(fill),
            Width = percent == 0 ? 0 : Math.Max(3, 48 * percent / 100.0),
        });
        panel.Children.Add(bar);
        AutomationProperties.SetName(text, $"Context: {ContextMeter.Count(tokens)} of {ContextMeter.Count(size)} tokens, {percent} percent used");
        var idle = !s.IsExternal && s.State == "running" && s.Status == "idle";
        if (ContextMeter.ShowCompact(percent, idle))
        {
            var compact = new Button { Content = "Compact", Padding = new Thickness(8, 0, 8, 0), MinHeight = 22, Height = 24, FontSize = 12 };
            ToolTipService.SetToolTip(compact, "Ask Claude to summarize earlier turns and free context space");
            compact.Click += (_, _) => _ = CompactAsync(s);
            panel.Children.Add(compact);
        }
        Facts.Children.Add(panel);
    }

    private async Task CompactAsync(SessionView s)
    {
        if (!await Ui.Confirm(this, "Compact this conversation?", "Claude summarizes earlier turns to free context space.", "Compact")) return;
        SendToClaude(s, "/compact");
    }

    // ---- the token breakdown -------------------------------------------------------------------
    /// <summary>"Tokens  48.2k": choosing it opens the breakdown by Input, Output, Cache read, Cache write and Subagents.</summary>
    private void AddTokensFact(SessionView s)
    {
        if (s.Tokens is not { Total: > 0 } tokens) return;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(FactLabel("Tokens"));
        var button = new HyperlinkButton
        {
            Content = new TextBlock { Text = ContextMeter.Count(tokens.Total), Style = Ui.Style("DeckCaptionStyle"), VerticalAlignment = VerticalAlignment.Center },
            Padding = new Thickness(2, 0, 2, 0),
        };
        ToolTipService.SetToolTip(button, "Show the breakdown");
        AutomationProperties.SetName(button, $"Tokens {ContextMeter.Count(tokens.Total)}. Show the breakdown.");

        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 4, MinWidth = 220 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rows = TokenBreakdown.Rows(tokens, s.SubagentTokens);
        for (var i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = rows[i];
            var label = new TextBlock { Text = row.Label, Style = Ui.Style(row.IsTotal ? "DeckBodyStrongStyle" : "DeckBodyStyle") };
            // Right-aligned with tabular numerals, so the digits line up.
            var count = new TextBlock
            {
                Text = row.Count.ToString("N0"), Style = Ui.Style(row.IsTotal ? "DeckBodyStrongStyle" : "DeckBodyStyle"),
                HorizontalAlignment = HorizontalAlignment.Right, HorizontalTextAlignment = TextAlignment.Right,
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
            Grid.SetRow(label, i);
            Grid.SetRow(count, i);
            Grid.SetColumn(count, 1);
            if (row.IsTotal)
            {
                var rule = new Border { Height = 1, Background = Themes.Brush("DeckBorderSubtleBrush"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, 0, 0) };
                Grid.SetRow(rule, i);
                Grid.SetColumnSpan(rule, 2);
                grid.Children.Add(rule);
                label.Margin = count.Margin = new Thickness(0, 4, 0, 0);
            }
            grid.Children.Add(label);
            grid.Children.Add(count);
        }
        var flyout = new Flyout { Content = grid };
        tokensFlyoutOpen = false;
        flyout.Opened += (_, _) => tokensFlyoutOpen = true;
        flyout.Closed += (_, _) =>
        {
            tokensFlyoutOpen = false;
            // A refresh that came while the breakdown was open is drawn now.
            if (factsDirty && Selected is { } current)
            {
                factsDirty = false;
                ShowFacts(current);
            }
        };
        Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.SetAttachedFlyout(button, flyout);
        button.Click += (_, _) => Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.ShowAttachedFlyout(button);
        tokensButton = button;
        panel.Children.Add(button);
        Facts.Children.Add(panel);
    }

    private HyperlinkButton? tokensButton;

    /// <summary>For tools/smoke-app.ps1 (CLAUDE_DECK_CAPTURE_PANE): opens the inspector, a subagent in it, or the token breakdown, so a picture can show it.</summary>
    internal async Task CaptureInsight(string what)
    {
        if (what is "subagents" or "subagent")
        {
            inspectorOpen = true;
            ApplyInspector();
            RefreshSubagents(force: true);
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (what == "subagent") Inspector.OpenForCapture();
        }
        else if (what == "tokens" && tokensButton is not null) Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.ShowAttachedFlyout(tokensButton);
        await Task.Delay(TimeSpan.FromSeconds(2));
    }
}

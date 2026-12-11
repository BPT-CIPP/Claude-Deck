using ClaudeDeck.App.Sessions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace ClaudeDeck.App;

/// <summary>
/// The window: a title bar, the navigation between views, and the views. The Sessions view is
/// kept alive whichever view is shown, since its terminal belongs to running sessions.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly string[] Views = ["sessions", "history", "settings", "preferences"];
    private readonly SessionsView sessions;
    private readonly PreferencesView preferences = new();
    private readonly Dictionary<string, FrameworkElement> pages = [];
    private readonly Attention attention;
    private string view = "sessions";
    private bool paneNarrowed;
    private bool closing;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Bar);
        // Below this the three panes (navigation, session list, session) no longer fit side by side.
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) presenter.PreferredMinimumHeight = MinWindowHeight;
        var icon = Path.Combine(AppContext.BaseDirectory, "claude-deck.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        ApplyTheme();

        attention = new Attention(this);
        // The title bar's mascot sweats and waits with the taskbar's, frame for frame.
        MascotIcons.AddDrops(SweatA);
        MascotIcons.AddDrops(SweatB);
        attention.Shown += name =>
        {
            SweatA.Visibility = name == "working-1" ? Visibility.Visible : Visibility.Collapsed;
            SweatB.Visibility = name == "working-2" ? Visibility.Visible : Visibility.Collapsed;
            WaitingDot.Visibility = name == "waiting" ? Visibility.Visible : Visibility.Collapsed;
        };
        sessions = new SessionsView();
        SessionsHost.Child = sessions;
        pages["preferences"] = preferences;
        sessions.CountsChanged += (needsYou, working) =>
        {
            NeedsYouBadge.Value = needsYou;
            NeedsYouBadge.Visibility = needsYou > 0 ? Visibility.Visible : Visibility.Collapsed;
            Title = Bar.Title = needsYou > 0 ? $"({needsYou}) Claude Deck" : "Claude Deck";
            attention.Show(needsYou, working);
        };
        sessions.Shortcut += OnShortcut;
        sessions.LayoutChanged += UpdateMinWidth;
        sessions.Notice += Toast;
        sessions.ErrorNotice += message => Toast(message, null, null, null, InfoBarSeverity.Error);

        pages["history"] = history;
        async void GoTo(string id)
        {
            if (await ShowAsync("sessions")) sessions.Select(id, focus: true);
        }
        history.StartWanted += () => OnShortcut("ctrl+n");
        history.SessionStarted += GoTo;
        history.SessionWanted += GoTo;
        history.Notice += Toast;
        history.ChangesWanted += (id, title) => ChangesWanted?.Invoke(id, title, "history");
        sessions.ChangesWanted += (id, title) => ChangesWanted?.Invoke(id, title, "sessions");
        pages["settings"] = settings;
        SlashPressed += which => { if (which == "settings") settings.FocusSearch(); };
        AddKey(VirtualKey.S, VirtualKeyModifiers.Control, "ctrl+s");
        AddKey(VirtualKey.F, VirtualKeyModifiers.Control, "ctrl+f");
        settings.UnsavedChanged += unsaved => SettingsBadge.Visibility = unsaved ? Visibility.Visible : Visibility.Collapsed;
        BillingBar.ActionButton = Ui.Button("Open Billing preferences", () => Show("preferences"));
        preferences.BillingChanged += () => _ = CheckBilling();
        preferences.MascotMotionChanged += attention.MotionChanged;
        var changes = new ChangesViews.ChangesPage();
        pages["changes"] = changes;
        ChangesWanted += (id, title, backTo) =>
        {
            changes.Open(id, title, backTo);
            // The navigation keeps showing where Changes was opened from.
            SelectNav(backTo);
            Show("changes");
        };
        changes.BackWanted += Show;
        changes.Notice += Toast;
        // Clicking the navigation item that is already selected still goes to its view (from Changes).
        Nav.ItemInvoked += (_, args) =>
        {
            if (args.InvokedItemContainer is NavigationViewItem { Tag: string tag } && tag != view) Show(tag);
        };
        SlashPressed += which => { if (which == "history") history.FocusSearch(); };
        SlashPressed += which => { if (which == "preferences") preferences.FocusSearch(); };
        MorePaletteEntries = _ => history.Entries.Select(entry => new PaletteEntry("History", entry.Title ?? entry.Meta.Title ?? "Untitled conversation",
            entry.Folder is null ? null : Path.GetFileName(entry.Folder.TrimEnd('\\', '/')), () =>
            {
                Show("history");
                history.Select(entry.SessionId);
            }, WhenSearching: true));
        // Read in the background now, so the palette can find past conversations before History is opened.
        history.Reload();
        ConversationWanted += id =>
        {
            Show("history");
            history.Select(id);
        };
        StartUpkeep();
        Nav.SelectedItem = SessionsItem;

        Deck.Live.Notice += notice => DispatcherQueue.TryEnqueue(() =>
        {
            var folder = sessions.All.FirstOrDefault(s => s.Id == notice.Id)?.Cwd;
            attention.Notify(notice, string.IsNullOrEmpty(folder) ? null : Path.GetFileName(folder.TrimEnd('\\', '/')));
        });
        attention.Opened += id =>
        {
            Show("sessions");
            sessions.Select(id, focus: true);
            Activate();
        };
        preferences.TestNotification += () =>
        {
            if (!attention.SendTest()) Toast("Windows did not take the notification. Check that notifications are on for Claude Deck in Windows Settings.");
        };
        preferences.AddDesktopShortcut += () => AddDesktopShortcut();
        preferences.PinToTaskbar += async () =>
        {
            // An exception out of an async handler is unhandled and ends the program (and every session in it).
            try
            {
                var message = await TaskbarPin.Request();
                if (message is not null) Toast(message);
                else await ShowPinSteps();
            }
            catch (Exception ex)
            {
                Log.Write($"Pin to taskbar: {ex.GetType().Name}: {ex.Message}");
                Toast($"Claude Deck could not ask Windows to pin it: {ex.Message}", null, null, null, InfoBarSeverity.Error);
            }
        };
        Themes.Changed += () =>
        {
            ApplyTheme();
            sessions.Relook();
            foreach (var page in pages.Values.OfType<PreferencesView>()) page.Fill();
        };

        AddKey(VirtualKey.N, VirtualKeyModifiers.Control, "ctrl+n");
        AddKey(VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "ctrl+shift+n");
        AddKey(VirtualKey.K, VirtualKeyModifiers.Control, "ctrl+k");
        AddKey(VirtualKey.B, VirtualKeyModifiers.Control, "ctrl+b");
        AddKey(VirtualKey.W, VirtualKeyModifiers.Control, "ctrl+w");
        AddKey(VirtualKey.Tab, VirtualKeyModifiers.Control, "ctrl+tab");
        AddKey(VirtualKey.Tab, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "ctrl+shift+tab");
        AddKey(VirtualKey.F2, VirtualKeyModifiers.None, "f2");
        AddKey(VirtualKey.F6, VirtualKeyModifiers.None, "f6");
        for (var i = 0; i < Views.Length; i++) AddKey(VirtualKey.Number1 + i, VirtualKeyModifiers.Menu, $"alt+{i + 1}");
        Root.KeyDown += OnRootKey;

        Root.SizeChanged += (_, e) =>
        {
            Nav.PaneDisplayMode = e.NewSize.Width >= 1280 && !paneNarrowed ? NavigationViewPaneDisplayMode.Left : NavigationViewPaneDisplayMode.LeftCompact;
            UpdateMinWidth();
        };
        // A display scale change (another monitor, the Windows setting) changes what a pixel is.
        Root.Loaded += (_, _) =>
        {
            Root.XamlRoot.Changed += (_, _) => UpdateMinWidth();
            UpdateMinWidth();
        };
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) _ = CheckBilling();
        };
        // Closing waits for the sessions to end. The title bar's X (and Alt+F4) arrive at the
        // AppWindow, which is held open while that happens and closed after; a close asked for in
        // code arrives at the window, and is held the same way.
        AppWindow.Closing += (sender, e) =>
        {
            if (closing) return;
            e.Cancel = true;
            _ = ShutDown();
        };
        Closed += (sender, e) =>
        {
            if (closing) return;
            e.Handled = true;
            _ = ShutDown();
        };

        // For checking the window by eye with nobody at the keyboard: save pictures of it after a
        // while, then close. Set CLAUDE_DECK_CAPTURE to a PNG's path; the terminal pane goes there
        // and the window around it beside it, as <name>.window.png.
        if (Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE") is { Length: > 0 } picture) _ = CaptureThenClose(picture);
    }

    /// <summary>The smallest the window can be made, in pixels.</summary>
    private const int MinWindowWidth = 720, MinWindowHeight = 520;

    /// <summary>
    /// The window's least width: the compact navigation pane plus what the session view needs
    /// (list, splitter and a session pane its header fits in), in physical pixels at the display's scale.
    /// </summary>
    private void UpdateMinWidth()
    {
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        var width = (int)Math.Ceiling(scale * (Nav.CompactPaneLength + sessions.MinViewWidth));
        presenter.PreferredMinimumWidth = Math.Max(MinWindowWidth, width);
    }

    private bool shuttingDown;

    /// <summary>
    /// Ends everything, then closes the window. Settings that aren't saved are asked about first,
    /// and staying keeps everything running. Claude gets to finish its transcripts before the
    /// window goes.
    /// </summary>
    private async Task ShutDown()
    {
        if (shuttingDown || leaving) return;
        if (settings.HasUnsavedChanges)
        {
            leaving = true;
            var ok = await settings.ConfirmLeave();
            leaving = false;
            if (!ok) return;
        }
        shuttingDown = true;
        Log.Write("Closing");
        attention.Close();
        StopUpkeep();
        await Deck.Stop();
        Log.Write("Sessions ended");
        closing = true;
        Close();
    }

    /// <summary>Show the files a conversation changed: its session id, its title, and the view to go back to.</summary>
    public event Action<string, string, string>? ChangesWanted;

    /// <summary>A page other than Sessions, made by whoever knows how, the first time it is shown.</summary>
    public void AddPage(string which, FrameworkElement page) => pages[which] = page;

    internal PreferencesView Preferences => preferences;

    // ---- views ---------------------------------------------------------------------------------
    private void OnNavSelection(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!syncingNav && args.SelectedItem is NavigationViewItem { Tag: string tag }) Show(tag);
    }

    private void SelectNav(string which)
    {
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == which);
        if (item is null || ReferenceEquals(Nav.SelectedItem, item)) return;
        syncingNav = true;
        Nav.SelectedItem = item;
        syncingNav = false;
    }

    private readonly HistoryViews.HistoryPage history = new();
    private bool syncingNav;
    private readonly SettingsViews.SettingsPage settings = new();
    private bool leaving;

    /// <summary>
    /// Goes to a view. Leaving Claude Code settings with changes that aren't saved asks first:
    /// save, discard, or stay.
    /// </summary>
    public void Show(string which) => _ = ShowAsync(which);

    /// <summary>Goes to a view. False when the person chose to stay where they were.</summary>
    public async Task<bool> ShowAsync(string which)
    {
        if (view == "settings" && which != "settings" && settings.HasUnsavedChanges)
        {
            if (leaving) return false;
            leaving = true;
            var ok = await settings.ConfirmLeave();
            leaving = false;
            if (!ok)
            {
                // Staying: the navigation goes back to showing where the person is.
                SelectNav("settings");
                return false;
            }
        }
        ShowNow(which);
        return true;
    }

    private void ShowNow(string which)
    {
        view = which;
        // A page with no navigation item of its own (Changes) leaves the navigation as it is.
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == which);
        if (item is not null) SelectNav(which);
        var page = pages.GetValueOrDefault(which);
        SessionsHost.Visibility = which == "sessions" ? Visibility.Visible : Visibility.Collapsed;
        PageHost.Visibility = page is not null ? Visibility.Visible : Visibility.Collapsed;
        if (page is not null && !ReferenceEquals(PageHost.Child, page)) PageHost.Child = page;
    }

    private void OnPaneToggle(TitleBar sender, object args)
    {
        // The open navigation pane is offered only where the session view still fits beside it.
        if (Nav.PaneDisplayMode != NavigationViewPaneDisplayMode.Left && Root.ActualWidth < Nav.OpenPaneLength + sessions.MinViewWidth) return;
        paneNarrowed = Nav.PaneDisplayMode == NavigationViewPaneDisplayMode.Left;
        Nav.PaneDisplayMode = paneNarrowed ? NavigationViewPaneDisplayMode.LeftCompact : NavigationViewPaneDisplayMode.Left;
    }

    // ---- keys ----------------------------------------------------------------------------------
    private void AddKey(VirtualKey key, VirtualKeyModifiers modifiers, string name)
    {
        // Root fills the window, and WinUI gives an element with accelerators a tooltip naming
        // them: left on, hovering anywhere (the terminal pane too) showed "Ctrl+S".
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) =>
        {
            e.Handled = true;
            OnShortcut(name);
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    /// <summary>A key of the window's own, whether it was pressed in the terminal or outside it.</summary>
    private async void OnShortcut(string key)
    {
        if (Ui.DialogOpen) return;
        switch (key)
        {
            case "alt+1" when view == "sessions":
                sessions.ToggleTerminalFocus(); // the way out of the terminal by keyboard, and back
                break;
            case "alt+1" or "alt+2" or "alt+3" or "alt+4":
                if (await ShowAsync(Views[key[^1] - '1']) && view == "sessions") sessions.FocusSurface();
                break;
            case "ctrl+tab" or "ctrl+shift+tab":
                if (await ShowAsync("sessions")) sessions.SelectNext(key == "ctrl+tab" ? 1 : -1);
                break;
            case "ctrl+shift+n":
                if (await ShowAsync("sessions")) sessions.QuickStart();
                break;
            case "ctrl+n":
                if (await ShowAsync("sessions")) _ = sessions.NewSession();
                break;
            case "ctrl+k":
                _ = OpenPalette();
                break;
            case "ctrl+f":
                if (view == "sessions") sessions.FocusFilter();
                else if (view == "history") history.FocusSearch();
                else if (view == "settings") settings.FocusSearch();
                else if (view == "preferences") preferences.FocusSearch();
                break;
            case "ctrl+s" when view == "settings":
                settings.Save();
                break;
            case "f2" when view == "sessions":
                sessions.BeginRename();
                break;
            case "ctrl+b" when view == "sessions":
                sessions.ToggleRail();
                break;
            case "ctrl+w" when view == "sessions":
                _ = sessions.EndOrRemoveSelected();
                break;
            case "f6" or "shift+f6" when view == "sessions":
                sessions.ToggleTerminalFocus();
                break;
        }
    }

    private void OnRootKey(object sender, KeyRoutedEventArgs e)
    {
        // "/" goes to the filter and "?" to the list of keys, unless they are being typed somewhere.
        if (e.Key != (VirtualKey)191 || e.OriginalSource is TextBox or PasswordBox or AutoSuggestBox or RichEditBox) return;
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        e.Handled = true;
        if (shift) _ = OpenDialog(new ShortcutsDialog());
        else if (view == "sessions") sessions.FocusFilter();
        else SlashPressed?.Invoke(view);
    }

    /// <summary>"/" on a view other than Sessions: that view's own search box.</summary>
    public event Action<string>? SlashPressed;

    // ---- the palette, dialogs, notices ---------------------------------------------------------
    private void OnSearch(object sender, RoutedEventArgs e) => _ = OpenPalette();

    private void OnShortcuts(object sender, RoutedEventArgs e) => _ = OpenDialog(new ShortcutsDialog());

    /// <summary>More for the palette to find, from views that have something (History's conversations).</summary>
    internal Func<string, IEnumerable<PaletteEntry>>? MorePaletteEntries { get; set; }

    private IEnumerable<PaletteEntry> PaletteEntries(string query)
    {
        foreach (var s in sessions.All)
        {
            var row = new SessionRow(s);
            yield return new PaletteEntry("Sessions", row.Title, row.SubLine, () =>
            {
                Show("sessions");
                sessions.Select(s.Id, focus: true);
            }, Lamp: row.Lamp);
        }
        PaletteEntry Command(string title, Action run, string? keys = null) => new("Commands", title, null, run, keys);
        yield return Command("New session...", () => OnShortcut("ctrl+n"), "Ctrl+N");
        yield return Command("Quick start in the default folder", () => OnShortcut("ctrl+shift+n"), "Ctrl+Shift+N");
        if (sessions.Current is { } current)
        {
            if (!current.IsExternal) yield return Command("Rename this session", () => { Show("sessions"); sessions.BeginRename(); }, "F2");
            yield return Command(current.State == "running" ? "End this session" : "Remove this session from the list", () => { Show("sessions"); _ = sessions.EndOrRemoveSelected(); }, "Ctrl+W");
            if (!string.IsNullOrEmpty(current.Cwd)) yield return Command("Open this session's folder", () => Deck.OpenFolder(current.Cwd));
        }
        yield return Command("Show the session list as lamps only, or in full", () => { Show("sessions"); sessions.ToggleRail(); }, "Ctrl+B");
        yield return Command("Go to the session list", () => { Show("sessions"); sessions.FocusList(); }, "Alt+1");
        yield return Command("Open History", () => Show("history"), "Alt+2");
        yield return Command("Edit Claude Code settings", () => Show("settings"), "Alt+3");
        yield return Command("Open Preferences", () => Show("preferences"), "Alt+4");
        yield return Command("Most tokens this week", () => _ = OpenDialog(usage.BuildMostTokens()));
        yield return Command("Show keyboard shortcuts", () => _ = OpenDialog(new ShortcutsDialog()), "?");
        yield return Command("Take the guided tour", () => TourWanted?.Invoke());
        if (MorePaletteEntries is not null)
            foreach (var entry in MorePaletteEntries(query)) yield return entry;
    }

    private Task OpenPalette() => OpenDialog(new Palette(query => PaletteEntries(query).ToList()));

    /// <summary>
    /// The Add desktop shortcut button. A shortcut of that name that points elsewhere is said so and left alone;
    /// when what it points at is gone, the notice offers to replace it.
    /// </summary>
    private void AddDesktopShortcut(bool replace = false)
    {
        try
        {
            var spec = DeckShortcuts.For(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.ProcessPath ?? "");
            var outcome = DeckShortcuts.Create(spec, replace);
            switch (outcome.Result)
            {
                case ShortcutResult.Created:
                    Toast($"Added a Claude Deck shortcut to your desktop ({spec.Path}).");
                    break;
                case ShortcutResult.AlreadyThere:
                    Toast("A Claude Deck shortcut is already on your desktop.");
                    break;
                case ShortcutResult.PointsElsewhere when outcome.OtherTarget is null:
                    Toast("A file named Claude Deck on your desktop is not a shortcut Windows can read. Rename or delete it, then add the shortcut again.");
                    break;
                case ShortcutResult.PointsElsewhere when outcome.OtherTargetMissing:
                    Toast($"The Claude Deck shortcut on your desktop points to {outcome.OtherTarget}, which is no longer there.", "Replace it", () => AddDesktopShortcut(replace: true));
                    break;
                case ShortcutResult.PointsElsewhere:
                    Toast($"The Claude Deck shortcut on your desktop points to another copy ({outcome.OtherTarget}). Delete it to add one for this copy.");
                    break;
            }
        }
        catch (UserError error) { Toast(error.Message, null, null, null, InfoBarSeverity.Error); }
        catch (Exception ex)
        {
            Log.Write($"Add desktop shortcut: {ex.GetType().Name}: {ex.Message}");
            Toast($"Claude Deck could not add the shortcut: {ex.Message}", null, null, null, InfoBarSeverity.Error);
        }
    }

    /// <summary>The two steps Windows itself offers for pinning, for a PC where the pin request is unavailable.</summary>
    private Task ShowPinSteps() => OpenDialog(new ContentDialog
    {
        Title = "Pin Claude Deck from its taskbar button",
        Content = Ui.Text("Windows did not offer to pin it from here.\n\n1. Right-click Claude Deck's button on the taskbar.\n2. Choose Pin to taskbar.", "DeckBodyStyle"),
        CloseButtonText = "Close",
    });

    /// <summary>Shows a dialog, one at a time, and puts the keyboard back where it was afterwards.</summary>
    public async Task OpenDialog(ContentDialog dialog)
    {
        var fromTerminal = view == "sessions" && sessions.TerminalHasFocus;
        await Ui.Show(dialog, Root);
        if (fromTerminal && view == "sessions") sessions.FocusSurface();
    }

    /// <summary>
    /// A passing notice, bottom right: at most three at once, gone by themselves after a few seconds.
    /// With a command, the notice shows it on its own line with a Copy command button and stays until closed.
    /// </summary>
    public void Toast(string message, string? action = null, Action? run = null) => Toast(message, action, run, null);

    private void Toast(string message, string? action, Action? run, string? command, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        var bar = new InfoBar { Message = message, IsOpen = true, IsClosable = true, Severity = severity, Background = Themes.Brush("DeckSurfaceElevatedBrush") };
        var live = severity == InfoBarSeverity.Error
            ? Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive
            : Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(bar, live);
        void Remove() => Toasts.Children.Remove(bar);
        if (!string.IsNullOrEmpty(command))
        {
            var text = Ui.Text(command, "DeckCodeStyle");
            text.IsTextSelectionEnabled = true;
            bar.Content = new Border
            {
                Background = Themes.Brush("DeckSurfaceSunkBrush"),
                BorderBrush = Themes.Brush("DeckBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 12),
                Child = text,
            };
            bar.Tag = command;
            Button? copy = null;
            copy = Ui.Button("Copy command", () =>
            {
                Deck.Copy(command);
                copy!.Content = "Copied";
            });
            bar.ActionButton = copy;
        }
        else if (action is not null && run is not null)
        {
            var button = new Button { Content = action };
            button.Click += (_, _) =>
            {
                Remove();
                run();
            };
            bar.ActionButton = button;
        }
        bar.Closed += (_, _) => Remove();
        // Over three, the oldest passing notice goes first; a notice with a command stays until closed.
        while (Toasts.Children.Count >= 3)
            Toasts.Children.Remove(Toasts.Children.FirstOrDefault(t => t is not FrameworkElement { Tag: string }) ?? Toasts.Children[0]);
        Toasts.Children.Add(bar);
        if (!string.IsNullOrEmpty(command)) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(action is null ? 5 : 10) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Remove();
        };
        timer.Start();
    }

    /// <summary>
    /// Shows an error's message as a notice. When the error carries a command to run by hand, the
    /// command moves to its own line with a Copy command button, and the notice stays until closed.
    /// </summary>
    public void ShowError(UserError error)
    {
        var command = Update.Command(error);
        if (string.IsNullOrEmpty(command))
        {
            Toast(error.Message, null, null, null, InfoBarSeverity.Error);
            return;
        }
        // The message may end with the command (the update refusals do); it is shown on its own line instead.
        var message = error.Message.EndsWith(command, StringComparison.Ordinal) ? error.Message[..^command.Length].TrimEnd() : error.Message;
        Toast(message, null, null, command, InfoBarSeverity.Error);
    }

    // ---- theme, billing ------------------------------------------------------------------------
    private void ApplyTheme()
    {
        Themes.Apply(Root);
        // The minimize, maximize and close buttons, drawn by Windows, to match.
        AppWindow.TitleBar.PreferredTheme = Root.RequestedTheme switch
        {
            ElementTheme.Light => Microsoft.UI.Windowing.TitleBarTheme.Light,
            ElementTheme.Dark => Microsoft.UI.Windowing.TitleBarTheme.Dark,
            _ => Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode,
        };
    }

    private async Task CheckBilling()
    {
        var found = await Task.Run(() => Prefs.Load().AllowApiBilling ? [] : Billing.FindApiBilling());
        BillingBar.Message = found.Count == 0 ? "" : $"Found: {string.Join("; ", found)}. Remove {(found.Count == 1 ? "it" : "them")} to use your Claude plan, or see Billing in Preferences.";
        BillingBar.IsOpen = found.Count > 0;
        sessions.SetBillingBlocked(found.Count > 0);
    }

    // ---- pictures, for checking by eye ---------------------------------------------------------
    private async Task CaptureThenClose(string picture)
    {
        var seconds = int.TryParse(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_AFTER"), out var s) ? s : 12;
        // With CLAUDE_DECK_CAPTURE_START, a session is started in that folder first, to have one to look at.
        if (Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_START") is { Length: > 0 } folder)
        {
            try { sessions.Select(Deck.Terminals.Create(new LaunchOptions { Cwd = folder, Name = "Smoke check", Color = "cyan" }).Id, focus: true); }
            catch (UserError error) { Log.Write($"Capture: {error.Message}"); }
        }
        // With CLAUDE_DECK_CAPTURE_VIEW, that view is the one pictured.
        var shown = Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_VIEW");
        if (shown is { Length: > 0 } && Views.Contains(shown)) Show(shown);
        // "changes": the Changes page of the most recent conversation. It only reads.
        else if (shown == "changes" && await Task.Run(() =>
        {
            Deck.History.RefreshIfOlderThan(1000);
            return Deck.History.List().FirstOrDefault();
        }) is { } recent) ChangesWanted?.Invoke(recent.SessionId, recent.Title ?? "Untitled conversation", "history");
        // With CLAUDE_DECK_CAPTURE_DIALOG, the plan usage popover ("usage") or the full tokens list ("tokens")
        // is put in the banners, since a picture of the window leaves out flyouts and dialogs.
        var content = Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_DIALOG") switch
        {
            "usage" => usage.PopoverForCapture(),
            "tokens" => usage.BuildMostTokens().TakeContent(),
            _ => null,
        };
        if (content is not null) Banners.Children.Add(content);
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        // With CLAUDE_DECK_CAPTURE_SWITCH, a second session is started and shown, then the first is shown again.
        if (Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_SWITCH") == "1" && Deck.Terminals.List().FirstOrDefault() is { } first)
        {
            var folder2 = Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_START") ?? "";
            try
            {
                var second = Deck.Terminals.Create(new LaunchOptions { Cwd = folder2, Name = "Second", Color = "red" });
                await Task.Delay(TimeSpan.FromSeconds(2));
                sessions.Select(second.Id, focus: false);
                await Task.Delay(TimeSpan.FromSeconds(2));
                sessions.Select(first.Id, focus: false);
                await Task.Delay(TimeSpan.FromSeconds(3));
            }
            catch (UserError error) { Log.Write($"Capture: {error.Message}"); }
        }
        // With CLAUDE_DECK_CAPTURE_SELECT, "outside" picks the outside session with the longest title
        // (the header at its widest), and "ended" ends the started session and picks it.
        var pick = Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_SELECT");
        if (pick == "outside" && Deck.Live.Sessions.Where(x => x.IsExternal).OrderByDescending(x => (x.Name != "" ? x.Name : x.Title ?? "").Length).FirstOrDefault() is { } outside)
            sessions.Select(outside.Id, focus: false);
        else if (pick == "ended" && Deck.Live.Sessions.FirstOrDefault(x => !x.IsExternal) is { } own)
        {
            try { await Deck.Terminals.End(own.Id, remove: false); } catch (UserError error) { Log.Write($"Capture: {error.Message}"); }
            await Task.Delay(TimeSpan.FromSeconds(2));
            sessions.Select(own.Id, focus: false);
        }
        // With CLAUDE_DECK_CAPTURE_PANE (subagents, subagent or tokens), the facts row's inspector or breakdown is opened first.
        if (Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_PANE") is { Length: > 0 } pane) await sessions.CaptureInsight(pane);
        // With CLAUDE_DECK_CAPTURE_SIZE ("width,height", or "width,height,x,y" to move it too, in
        // pixels), the window is resized first and pictured a moment after, to check that it lays
        // itself out again, on another monitor as well.
        var size = (Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_SIZE") ?? "").Split(',').Select(n => int.TryParse(n, out var v) ? v : (int?)null).ToArray();
        if (size.Length is 2 or 4 && size.All(n => n is not null))
        {
            if (size.Length == 4) AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(size[2]!.Value, size[3]!.Value, size[0]!.Value, size[1]!.Value));
            else AppWindow.Resize(new Windows.Graphics.SizeInt32(size[0]!.Value, size[1]!.Value));
            await Task.Delay(TimeSpan.FromSeconds(3));
            Log.Write($"Capture: window {AppWindow.Size.Width}x{AppWindow.Size.Height}, client {AppWindow.ClientSize.Width}x{AppWindow.ClientSize.Height}, root {Root.ActualWidth:0}x{Root.ActualHeight:0} at scale {Root.XamlRoot.RasterizationScale}");
        }
        try
        {
            // The terminal draws only while it is the view shown, and a picture of it never comes otherwise.
            if (view == "sessions") await Task.WhenAny(sessions.Terminal.Capture(picture), Task.Delay(5000));
            var render = new RenderTargetBitmap();
            await render.RenderAsync(Root);
            var pixels = await render.GetPixelsAsync();
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)render.PixelWidth, (uint)render.PixelHeight, 96, 96, System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(pixels));
            await encoder.FlushAsync();
            var bytes = new byte[stream.Size];
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(bytes);
            File.WriteAllBytes(Path.ChangeExtension(picture, ".window.png"), bytes);
        }
        catch (Exception ex) { Log.Write($"Capture: {ex}"); }
        Close();
    }
}

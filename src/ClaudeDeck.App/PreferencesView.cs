using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace ClaudeDeck.App;

/// <summary>
/// Claude Deck's own preferences, on one page. Each control saves as it is changed; there is no
/// Save button.
/// </summary>
internal sealed class PreferencesView : UserControl
{
    private readonly InfoBar problem = new() { Severity = InfoBarSeverity.Error, IsOpen = false };
    private readonly StackPanel page = new() { Spacing = 24, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(24, 16, 24, 24) };
    private bool filling;
    // Made once, so the typed text and focus survive Fill() putting the page together again.
    private readonly AutoSuggestBox search = new() { PlaceholderText = "Search preferences", QueryIcon = new SymbolIcon(Symbol.Find), Width = 280, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock title = Ui.Text("Preferences", "DeckPageTitleStyle");
    // Title left, search right; made once so the search box keeps a single parent across Fill() calls.
    private readonly Grid header = new() { ColumnSpacing = 16 };
    private readonly StackPanel noMatch = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    // The Tags section's buttons from the last Fill, to put the keyboard focus back after a redraw.
    private readonly Dictionary<string, Button> editButtons = [];
    private Button? newTagButton;

    /// <summary>Preferences' own buttons that the window carries out.</summary>
    public event Action? TestNotification;
    public event Action? AddDesktopShortcut;
    public event Action? PinToTaskbar;
    public event Action? TakeTour;
    /// <summary>"Allow API billing" was turned on or off.</summary>
    public event Action? BillingChanged;
    /// <summary>"Animate the mascot" was turned on or off.</summary>
    public event Action? MascotMotionChanged;

    /// <summary>The Claude Code section's extra rows (version, update), set by what knows them.</summary>
    public Func<IEnumerable<FrameworkElement>>? ClaudeRows { get; set; }

    /// <summary>The About section's extra rows (check for updates).</summary>
    public Func<IEnumerable<FrameworkElement>>? AboutRows { get; set; }

    public PreferencesView()
    {
        Content = new ScrollViewer { Content = Ui.FormWidth(page) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Search preferences");
        ToolTipService.SetToolTip(search, "Search preferences (Ctrl+F or /)");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(title);
        Grid.SetColumn(search, 1);
        header.Children.Add(search);
        var clear = Ui.Button("Clear search", () =>
        {
            search.Text = "";
            search.Focus(FocusState.Keyboard);
        });
        clear.HorizontalAlignment = HorizontalAlignment.Left;
        noMatch.Children.Add(Ui.Text("No preferences match.", "DeckCaptionStyle"));
        noMatch.Children.Add(clear);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(noMatch, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        search.TextChanged += (_, _) => ApplySearch();
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape || search.Text.Length == 0) return;
            search.Text = "";
            e.Handled = true;
        };
        Loaded += (_, _) => Fill();
    }

    /// <summary>"/" or Ctrl+F: the search box.</summary>
    public void FocusSearch() => search.Focus(FocusState.Keyboard);

    private void ApplySearch()
    {
        var shown = Ui.Filter(page, search.Text);
        noMatch.Visibility = shown == 0 && search.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Save(string key, JsonNode value, Action? then = null)
    {
        if (filling) return;
        try
        {
            problem.IsOpen = false;
            Prefs.Save(new JsonObject { [key] = value });
            then?.Invoke();
        }
        catch (UserError error)
        {
            problem.Message = error.Message;
            problem.IsOpen = true;
        }
    }

    /// <summary>Builds the page from what is saved now.</summary>
    public void Fill()
    {
        filling = true;
        var prefs = Prefs.Load();
        page.Children.Clear();
        page.Children.Add(header);
        page.Children.Add(problem);

        // ---- Claude Code ----
        var path = new TextBox { Text = prefs.ClaudePath, PlaceholderText = "Found automatically", Width = 360, IsSpellCheckEnabled = false };
        var found = Ui.Text("", "DeckCaptionStyle");
        void Detect()
        {
            var program = ClaudeLocator.Locate(path.Text.Trim());
            found.Text = program is null ? "Claude Code was not found. Install it, or give its path here." : $"Using {program.Path} ({program.Source}).";
        }
        path.LostFocus += (_, _) => Save("claudePath", path.Text.Trim(), Detect);
        var browse = Ui.Button("Browse...", async () =>
        {
            var picker = new FileOpenPicker(App.WindowId);
            picker.FileTypeFilter.Add(".exe");
            if (await picker.PickSingleFileAsync() is { } picked)
            {
                path.Text = picked.Path;
                Save("claudePath", picked.Path, Detect);
            }
        });
        // Before the section is built, so the section's searchable text holds the detected path.
        Detect();
        var claudeRows = new List<FrameworkElement> { Ui.Row("Program", "Where claude.exe is. Leave empty to have it found.", Ui.Across(path, browse)), found };
        if (ClaudeRows is not null) claudeRows.AddRange(ClaudeRows());
        page.Children.Add(Ui.Section("Claude Code", [.. claudeRows]));

        // ---- New sessions ----
        var folder = new TextBox { Text = prefs.Text("defaultFolder"), Width = 360, IsSpellCheckEnabled = false };
        folder.LostFocus += (_, _) => Save("defaultFolder", folder.Text.Trim());
        var pickFolder = Ui.Button("Browse...", async () =>
        {
            if (await new FolderPicker(App.WindowId).PickSingleFolderAsync() is { } picked)
            {
                folder.Text = picked.Path;
                Save("defaultFolder", picked.Path);
            }
        });
        page.Children.Add(Ui.Section("New sessions",
            Ui.Row("Default folder", "Where Ctrl+Shift+N starts a session, and what the New session dialog opens on.", Ui.Across(folder, pickFolder)),
            Named("Pinned folders", prefs.Values["favorites"]!.AsArray().Select(f => f!.GetValue<string>()).ToList(), "favorites", f => f, "None pinned yet. Pin a folder with the pin button in the New session dialog."),
            Named("Saved presets", prefs.Values["presets"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()).ToList(), "presets", null, "None saved yet. Save one from the New session dialog.")));

        // ---- Tags ----
        page.Children.Add(TagsSection());

        // ---- Notifications ----
        page.Children.Add(Ui.Section("Notifications",
            Ui.Row("When a session needs you", "A Windows notification when Claude asks a question or wants permission, while Claude Deck isn't in front.", Toggle(prefs, "notifyOnWaiting")),
            Ui.Row("When a session finishes", "A Windows notification when Claude finishes its turn.", Toggle(prefs, "notifyOnFinished")),
            Ui.Row("Play a sound", null, Toggle(prefs, "notifySound")),
            Ui.Row("Check that they show", "Windows shows these only when notifications are on for Claude Deck in Windows Settings.", Ui.Button("Send a test", () => TestNotification?.Invoke()))));

        // ---- Appearance ----
        var theme = new ComboBox { Width = 220 };
        foreach (var (_, name) in Themes.Offered) theme.Items.Add(name);
        theme.SelectedIndex = Math.Max(0, Array.FindIndex(Themes.Offered, t => t.Id == Themes.Resolve(prefs.Theme)));
        theme.SelectionChanged += (_, _) => Save("theme", Themes.Offered[theme.SelectedIndex].Id, Themes.RaiseChanged);
        var appearance = new List<FrameworkElement> { Ui.Row("Theme", "Match Windows follows Windows' own light, dark or high contrast setting.", theme) };
        if (Themes.Resolve(prefs.Theme) != prefs.Theme)
            appearance.Add(Ui.Text($"The theme saved from the browser version ({prefs.Theme}) isn't offered here, so the nearest one is shown.", "DeckCaptionStyle"));
        appearance.Add(Ui.Row("Text font", "Lists, labels and reading text.", Font(prefs, "fontText", Prefs.Fonts)));
        appearance.Add(Ui.Row("Heading font", "Titles and the small headings above groups.", Font(prefs, "fontLabels", Prefs.Fonts)));
        appearance.Add(Ui.Row("Code font", "The terminal, paths, commands and diffs. Fixed-width fonts only.", Font(prefs, "fontCode", Prefs.CodeFonts)));
        appearance.Add(Ui.Row("Animate the mascot", "Show animated sweat drops on the mascot while a session works, even when Windows animations are off. Turn off to keep them still.", Toggle(prefs, "animateMascot", () => MascotMotionChanged?.Invoke())));
        page.Children.Add(Ui.Section("Appearance", [.. appearance]));

        // ---- Sessions list ----
        var days = new NumberBox { Value = prefs.Number("clearEndedDays"), Minimum = Prefs.Ranges["clearEndedDays"].Least, Maximum = Prefs.Ranges["clearEndedDays"].Most, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 140 };
        days.IsEnabled = prefs.Flag("clearEnded");
        days.ValueChanged += (_, e) =>
        {
            if (!double.IsNaN(e.NewValue)) Save("clearEndedDays", (int)Math.Round(e.NewValue), () => Deck.Live.ClearEnded());
        };
        page.Children.Add(Ui.Section("Sessions list",
        [
            Ui.Row("Show sessions started outside Claude Deck", "Claude Code running in other terminals, listed with its status.", Toggle(prefs, "showExternal", () => Deck.Live.Poke(0))),
            .. AutoEndRows(prefs),
            Ui.Row("Clear ended sessions after a while", "Takes them off the Sessions list. Their conversations stay in History.", Toggle(prefs, "clearEnded", () =>
            {
                days.IsEnabled = Prefs.Load().Flag("clearEnded");
                Deck.Live.ClearEnded();
            })),
            Ui.Row("Days an ended session stays listed", "From 1 to 365.", days),
        ]));

        // ---- Shortcuts ----
        page.Children.Add(Ui.Section("Shortcuts",
            ActionRow("Desktop","Puts a Claude Deck shortcut on your desktop, with the same icon as the Start menu one.", "Add desktop shortcut", () => AddDesktopShortcut?.Invoke()),
            ActionRow("Taskbar", "Asks Windows to pin Claude Deck to the taskbar. Windows shows its own confirmation.", "Pin to taskbar", () => PinToTaskbar?.Invoke())));

        // ---- Billing ----
        var billing = new ToggleSwitch { IsOn = prefs.AllowApiBilling };
        billing.Toggled += async (_, _) =>
        {
            if (filling) return;
            if (billing.IsOn && !await Ui.Confirm(this, "Allow API or cloud billing?",
                    "Claude Code is set up to bill an API or cloud account in place of your Claude plan. Sessions you start may then be charged per use.", "Allow API billing"))
            {
                filling = true;
                billing.IsOn = false;
                filling = false;
                return;
            }
            Save("allowApiBilling", billing.IsOn, () => BillingChanged?.Invoke());
        };
        page.Children.Add(Ui.Section("Billing",
            Ui.Row("Allow API billing", "Off, Claude Deck starts only sessions that use your Claude plan. Turn on only if you are authorized to incur per-use charges.", billing)));

        // ---- About ----
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";
        var about = new List<FrameworkElement>
        {
            Ui.Row("Version", null, Ui.Text(version, "DeckCodeStyle")),
            Ui.Row("Data folder", DeckPaths.DataDir(), Ui.Across(Ui.Button("Open", () => Deck.OpenFolder(DeckPaths.DataDir())), Ui.Button("Copy path", () => Deck.Copy(DeckPaths.DataDir())))),
        };
        // Windows' own per-user list of programs to start at sign-in: the same entry
        // Start-ClaudeDeckApp.ps1 -InstallStartup makes.
        const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run", runName = "Claude Deck";
        var startsNow = false;
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey)) startsNow = key?.GetValue(runName) is string;
        var startup = new ToggleSwitch { IsOn = startsNow };
        startup.Toggled += (_, _) =>
        {
            if (filling) return;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runKey);
                if (startup.IsOn) key.SetValue(runName, $"\"{Environment.ProcessPath}\"");
                else key.DeleteValue(runName, throwOnMissingValue: false);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                problem.Message = $"Windows did not let Claude Deck change what starts at sign-in: {ex.Message}";
                problem.IsOpen = true;
            }
        };
        about.Add(Ui.Row("Start with Windows", "Opens Claude Deck each time you sign in.", startup));
        if (AboutRows is not null) about.AddRange(AboutRows());
        about.Add(Ui.Row("Guided tour", "A short walk through the window.", Ui.Button("Take the tour", () => TakeTour?.Invoke())));
        page.Children.Add(Ui.Section("About", [.. about]));
        page.Children.Add(noMatch);
        // For tools/smoke-app.ps1's pictures: CLAUDE_DECK_CAPTURE_PREFS_FIND searches for that text (with a picture asked for),
        // which brings rows below the fold into the picture.
        if (search.Text.Length == 0 && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE")) && Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_PREFS_FIND") is { Length: > 0 } find)
            search.Text = find;
        ApplySearch();
        filling = false;
    }

    // ---- Auto end ----

    /// <summary>
    /// The row of "End idle sessions after a while": the toggle, with the idle time (saved in minutes,
    /// shown as a number and a unit) and the "Compact the conversation first" option in beneath it and,
    /// when the time is longer than the prompt cache lasts, a caution.
    /// </summary>
    private FrameworkElement[] AutoEndRows(Prefs prefs)
    {
        var (shown, savedUnit) = AutoEnd.Split(prefs.Number("autoEndMinutes"));
        var idleTime = new NumberBox { SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 140 };
        var idleUnit = new ComboBox { Width = 120, Items = { "minutes", "hours" } };
        string Unit() => idleUnit.SelectedIndex == 1 ? "hours" : "minutes";
        void Bounds(string unit)
        {
            var (least, most) = Prefs.Ranges["autoEndMinutes"];
            var per = unit == "hours" ? 60 : 1;
            idleTime.Minimum = Math.Ceiling(least / (double)per);
            idleTime.Maximum = most / per;
        }
        Bounds(savedUnit);
        idleTime.Value = shown;
        idleUnit.SelectedIndex = savedUnit == "hours" ? 1 : 0;

        var cacheCaution = new InfoBar
        {
            Severity = InfoBarSeverity.Warning, IsClosable = false, Title = "Compacting will miss the prompt cache",
            Message = $"Claude's prompt cache expires after {AutoEnd.Describe(AutoEnd.CacheMinutes)} of inactivity, so compacting at this timeout uses more tokens. Set the idle time to {AutoEnd.Describe(AutoEnd.CacheSafeMinutes)} or less to compact while the conversation is still cached.",
            Visibility = Visibility.Collapsed, // closed, it takes no room in the group
        };
        void ShowCaution()
        {
            var saved = Prefs.Load();
            cacheCaution.IsOpen = saved.Flag("autoEnd") && saved.Flag("autoEndCompact") && AutoEnd.MissesCache(saved.Number("autoEndMinutes"));
            cacheCaution.Visibility = cacheCaution.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        }
        var compact = Toggle(prefs, "autoEndCompact", ShowCaution);
        void Enable()
        {
            idleTime.IsEnabled = idleUnit.IsEnabled = compact.IsEnabled = Prefs.Load().Flag("autoEnd");
            ShowCaution();
        }
        var converting = false;
        idleTime.ValueChanged += (_, e) =>
        {
            if (!converting && !double.IsNaN(e.NewValue)) Save("autoEndMinutes", AutoEnd.ToMinutes(e.NewValue, Unit()), ShowCaution);
        };
        idleUnit.SelectionChanged += (_, _) =>
        {
            if (filling) return;
            // The same time in the other unit, rounded up to a whole hour, so switching never shortens it.
            var minutes = Prefs.Load().Number("autoEndMinutes");
            var unit = Unit();
            converting = true;
            Bounds(unit);
            idleTime.Value = AutoEnd.ShownIn(minutes, unit);
            converting = false;
            Save("autoEndMinutes", AutoEnd.ToMinutes(idleTime.Value, unit), ShowCaution);
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(idleTime, "Idle time before a session ends");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(idleUnit, "Idle time unit");
        var on = Toggle(prefs, "autoEnd", Enable);
        Enable();

        // One row of the card: the toggle, and both settings that depend on it sit in together beside a guide line,
        // so a search for either one shows the toggle above it.
        var dependent = new Border
        {
            Margin = new Thickness(24, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0),
            BorderThickness = new Thickness(2, 0, 0, 0), BorderBrush = Themes.Brush("DeckBorderSubtleBrush"),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    Ui.Row("Idle time before a session ends", "From 5 minutes to 7 days, counted from the session's last activity.", Ui.Across(idleTime, idleUnit)),
                    Ui.Row("Compact the conversation first", $"Runs /compact before ending so resuming starts from a summary. Works best at {AutoEnd.Describe(AutoEnd.CacheSafeMinutes)} or less while the {AutoEnd.Describe(AutoEnd.CacheMinutes)} prompt cache is warm.", compact),
                    cacheCaution,
                },
            },
        };
        return
        [
            new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    Ui.Row("End idle sessions after a while", "Auto end closes a session that has sat idle for the time below, to free up this PC. Only idle sessions running in Claude Deck are ended: one that is working or needs you is left alone. An ended session stays under Ended with its conversation, and can be resumed.", on),
                    dependent,
                },
            },
        ];
    }

    // ---- Tags ----

    /// <summary>The Tags section: every tag with its swatch, and buttons to change them or make more.</summary>
    private StackPanel TagsSection()
    {
        editButtons.Clear();
        var rows = new List<FrameworkElement>();
        var all = Tags.All();
        if (all.Count == 0) rows.Add(Ui.Text("No tags yet. Make one with New tag.", "DeckCaptionStyle"));
        foreach (var tag in all) rows.Add(TagRow(tag));
        newTagButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new FontIcon { Glyph = "", FontSize = 12 }, new TextBlock { Text = "New tag..." } },
            },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(newTagButton, "New tag");
        newTagButton.Click += async (_, _) =>
        {
            if (await TagDialog.Show(this) is { } made) Redraw(made.Id);
        };
        var actions = new List<FrameworkElement> { newTagButton };
        if (Tags.MissingBuiltIn().Count > 0)
            actions.Add(Ui.Button("Restore built-in tags", () => Run(() => Tags.RestoreBuiltIn())));
        rows.Add(Ui.Across([.. actions]));
        return Ui.Section("Tags", [.. rows]);
    }

    private Grid TagRow(TagDef tag)
    {
        var swatch = Deck.Swatch(tag.Id, ActualTheme, 14);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { Ui.Text(tag.Name) } };
        if (Tags.IsBuiltIn(tag.Id)) text.Children.Add(Ui.Text("Built-in", "DeckCaptionStyle"));
        var edit = Ui.Button("Edit", async () =>
        {
            if (await TagDialog.Show(this, tag) is not null) Redraw(tag.Id);
        });
        editButtons[tag.Id] = edit;
        var buttons = new List<FrameworkElement> { edit };
        if (Tags.IsChanged(tag)) buttons.Add(Ui.Button("Reset", () => Run(() => Tags.Reset(tag.Id), tag.Id)));
        buttons.Add(Ui.Button("Delete", async () =>
        {
            if (!await Ui.Confirm(this, $"Delete the {tag.Name} tag?", "Sessions and conversations with it are left untagged.", "Delete tag")) return;
            Run(() =>
            {
                Tags.Delete(tag.Id);
                // Claude Deck's own sessions that had it are left untagged too. One that ended meanwhile is skipped.
                foreach (var session in Deck.Terminals.List().Where(t => t.Color == tag.Id))
                {
                    try { Deck.Terminals.Update(session.Id, color: ""); }
                    catch (UserError) { /* the session is gone, so nothing is left to untag */ }
                }
            });
        }));
        foreach (var button in buttons) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{((Button)button).Content} {tag.Name}");
        var row = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        row.Children.Add(swatch);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var across = Ui.Across([.. buttons]);
        Grid.SetColumn(across, 2);
        row.Children.Add(across);
        return row;
    }

    /// <summary>
    /// Carries out a change to the tags, shows what went wrong in the page's bar, and redraws the page
    /// (also after a failure, since part of the change may have been made). The keyboard focus goes to
    /// <paramref name="focusTag"/>'s Edit button, or to New tag.
    /// </summary>
    private void Run(Action change, string? focusTag = null)
    {
        try
        {
            problem.IsOpen = false;
            change();
        }
        catch (UserError error)
        {
            problem.Message = error.Message;
            problem.IsOpen = true;
        }
        Redraw(focusTag);
    }

    /// <summary>Builds the page again, then puts the keyboard focus back where the person was.</summary>
    private void Redraw(string? focusTag)
    {
        Fill();
        var target = focusTag is not null && editButtons.TryGetValue(focusTag, out var edit) ? edit : newTagButton;
        // The rebuilt controls are in the tree only after this pass.
        DispatcherQueue.TryEnqueue(() => target?.Focus(FocusState.Keyboard));
    }

    /// <summary>
    /// A row with one button. The button's accessible name is its visible text (not the row's label, which Ui.Row
    /// would give it), so a voice command that says what the button says finds it.
    /// </summary>
    private static Grid ActionRow(string label, string description, string buttonText, Action click)
    {
        var button = Ui.Button(buttonText, click);
        var row = Ui.Row(label, description, button);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, buttonText);
        return row;
    }

    private ToggleSwitch Toggle(Prefs prefs, string key, Action? then = null)
    {
        var toggle = new ToggleSwitch { IsOn = prefs.Flag(key) };
        toggle.Toggled += (_, _) => Save(key, toggle.IsOn, then);
        return toggle;
    }

    private ComboBox Font(Prefs prefs, string key, string[] allowed)
    {
        var fonts = Themes.Fonts.Where(f => allowed.Contains(f.Id)).ToList();
        var box = new ComboBox { Width = 220 };
        foreach (var font in fonts) box.Items.Add(font.Name);
        box.SelectedIndex = Math.Max(0, fonts.FindIndex(f => f.Id == prefs.Text(key)));
        box.SelectionChanged += (_, _) => Save(key, fonts[box.SelectedIndex].Id, Themes.RaiseChanged);
        return box;
    }

    /// <summary>A list kept in Preferences (pinned folders, presets), each entry with a button to take it out.</summary>
    private Expander Named(string title, List<string> names, string key, Func<string, string>? tip, string empty)
    {
        var list = new StackPanel { Spacing = 6 };
        if (names.Count == 0) list.Children.Add(Ui.Text(empty, "DeckCaptionStyle"));
        for (var i = 0; i < names.Count; i++)
        {
            var index = i;
            var remove = Ui.Button(key == "favorites" ? "Unpin" : "Delete", () =>
            {
                var entries = Prefs.Load().Values[key]!.AsArray();
                if (index >= entries.Count) return;
                entries.RemoveAt(index);
                Save(key, entries.DeepClone(), Fill);
            });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, $"{remove.Content} {names[i]}");
            list.Children.Add(Ui.Row(names[i], null, remove));
        }
        return new Expander { Header = $"{title} ({names.Count})", Content = list, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    }
}

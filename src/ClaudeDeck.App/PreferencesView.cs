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
    private readonly StackPanel page = new() { Spacing = 24, MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(24, 16, 24, 24) };
    private bool filling;

    /// <summary>Preferences' own buttons that the window carries out.</summary>
    public event Action? TestNotification;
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
        Content = new ScrollViewer { Content = page };
        Loaded += (_, _) => Fill();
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
        var title = Ui.Text("Preferences", "DeckPageTitleStyle");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        page.Children.Add(title);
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
        var claudeRows = new List<FrameworkElement> { Ui.Row("Program", "Where claude.exe is. Leave empty to have it found.", Ui.Across(path, browse)), found };
        if (ClaudeRows is not null) claudeRows.AddRange(ClaudeRows());
        page.Children.Add(Ui.Section("Claude Code", [.. claudeRows]));
        Detect();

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
        appearance.Add(Ui.Row("Animate the mascot", "While a session works, the mascot in the title bar and on the taskbar sweats, its drops changing sides every second. Off, they hold still.", Toggle(prefs, "animateMascot", () => MascotMotionChanged?.Invoke())));
        page.Children.Add(Ui.Section("Appearance", [.. appearance]));

        // ---- Sessions list ----
        var days = new NumberBox { Value = prefs.Number("clearEndedDays"), Minimum = Prefs.Ranges["clearEndedDays"].Least, Maximum = Prefs.Ranges["clearEndedDays"].Most, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 140 };
        days.IsEnabled = prefs.Flag("clearEnded");
        days.ValueChanged += (_, e) =>
        {
            if (!double.IsNaN(e.NewValue)) Save("clearEndedDays", (int)Math.Round(e.NewValue), () => Deck.Live.ClearEnded());
        };
        page.Children.Add(Ui.Section("Sessions list",
            Ui.Row("Show sessions started outside Claude Deck", "Claude Code running in other terminals, listed with its status.", Toggle(prefs, "showExternal", () => Deck.Live.Poke(0))),
            Ui.Row("Clear ended sessions after a while", "Takes them off the Sessions list. Their conversations stay in History.", Toggle(prefs, "clearEnded", () =>
            {
                days.IsEnabled = Prefs.Load().Flag("clearEnded");
                Deck.Live.ClearEnded();
            })),
            Ui.Row("Days an ended session stays listed", "From 1 to 365.", days)));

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
        filling = false;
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

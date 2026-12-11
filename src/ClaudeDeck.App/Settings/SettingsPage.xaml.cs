using System.Collections.ObjectModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace ClaudeDeck.App.SettingsViews;

/// <summary>One entry of the scope rail: a settings file, a CLAUDE.md, or a list of extensions.</summary>
public sealed class ScopeItem(string id, string label, string tip)
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    public string Tip { get; } = tip;
    public override string ToString() => Label;
}

/// <summary>A heading of the scope rail and the entries under it.</summary>
public sealed class ScopeGroup(string name, IEnumerable<ScopeItem> items) : ObservableCollection<ScopeItem>(items)
{
    public string Name { get; } = name;
}

/// <summary>
/// Claude Code settings: its settings files, its CLAUDE.md instructions, its plugin marketplaces
/// and its MCP servers. A file is edited in memory and written only by Save, which backs the file
/// up first and refuses when the file changed on disk since it was read. Marketplaces and MCP
/// servers change through Claude Code's own commands.
/// </summary>
public sealed partial class SettingsPage : UserControl
{
    private const string PluginsScope = "plugins";
    private const string MarketplacesScope = "marketplaces";
    private const string McpScope = "mcp";

    // The rail's names for Core's scopes, by the file each one edits.
    private static readonly Dictionary<string, (string Label, string Tip)> ScopeNames = new()
    {
        ["user"] = ("User settings.json", @"Your settings for every project: .claude\settings.json in your user folder"),
        ["project"] = ("Project settings.json", @"A project's shared settings, usually committed with it: .claude\settings.json"),
        ["local"] = ("Project local settings.json", @"A project's settings just for you, kept out of git: .claude\settings.local.json"),
        ["memory-user"] = ("User CLAUDE.md", "Instructions Claude reads in every project"),
        ["memory-project"] = ("Project CLAUDE.md", "Instructions Claude reads in one project: CLAUDE.md in its folder"),
    };

    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly List<ScopeItem> scopeItems;
    private string scope = "user";
    private string folder = "";
    private string section = "common";
    private int loadGen;
    private int busyCount;
    private bool started;
    private bool selecting;
    private bool fillingFolder;
    private bool saving;
    private bool reportedDirty;
    private string? bodyMessage;
    private string? savedNote;

    // The open file and the one JSON document every section edits.
    private SettingsFile? file;
    private JsonObject original = [];
    private JsonObject? model;
    private bool brokenOnDisk;
    private string rawText = "";
    private string? rawError;
    private string memoryOriginal = "";
    private string memoryText = "";
    private bool conflict;
    private readonly Dictionary<string, string> fieldErrors = [];
    private IReadOnlyList<SettingsBackup> backups = [];

    /// <summary>True when the open file has unsaved edits, false once they are saved or dropped. For the navigation's dot.</summary>
    public event Action<bool>? UnsavedChanged;

    public SettingsPage()
    {
        InitializeComponent();
        var groups = new List<ScopeGroup>
        {
            new("Settings files", Scopes("json")),
            new("Instructions (CLAUDE.md)", Scopes("text")),
            new("Extensions",
            [
                new(PluginsScope, "Plugins", "Install, turn on and turn off Claude Code plugins"),
                new(MarketplacesScope, "Plugin marketplaces", "Where Claude Code finds plugins to install"),
                new(McpScope, "MCP servers", "The MCP servers Claude Code starts in its sessions"),
            ]),
        };
        scopeItems = groups.SelectMany(g => g).ToList();
        ScopeSource.Source = groups;
        Rail.ItemsSource = ScopeSource.View;
        foreach (var item in scopeItems) ScopePicker.Items.Add(item);
        // A closed bar takes no room, margin included.
        foreach (var bar in new[] { ErrorBar, ConflictBar, FileNotice, ResultBar })
        {
            bar.Visibility = Visibility.Collapsed;
            bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => bar.Visibility = bar.IsOpen ? Visibility.Visible : Visibility.Collapsed);
        }
        Loaded += OnLoaded;
        SizeChanged += (_, e) => Fold(e.NewSize.Width < 900);
        // Code-built parts take their colors when built, so a new theme builds them again.
        Themes.Changed += () =>
        {
            if (started) ShowBody();
        };
    }

    private static IEnumerable<ScopeItem> Scopes(string kind) =>
        SettingsFiles.Scopes.Where(s => s.Kind == kind).Select(s => ScopeNames.TryGetValue(s.Id, out var name) ? new ScopeItem(s.Id, name.Label, name.Tip) : new ScopeItem(s.Id, s.Label, s.Label));

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        FillFolderChoices();
        if (started) return;
        started = true;
        // For tools\smoke-app.ps1's pictures: CLAUDE_DECK_CAPTURE_SCOPE opens that scope (with a picture asked for), CLAUDE_DECK_CAPTURE_PLUGIN_TAB its tab.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE")) && Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_SCOPE") is { Length: > 0 } wanted && scopeItems.Any(i => i.Id == wanted))
        {
            scope = wanted;
            if (Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_PLUGIN_TAB") is "browse") pluginTab = "browse";
        }
        ShowScopeSelection();
        _ = Open();
    }

    // ---- what the window calls -------------------------------------------------------------------
    /// <summary>The open file has edits that aren't saved.</summary>
    public bool HasUnsavedChanges
    {
        get
        {
            if (file is null) return false;
            if (file.Kind == "text") return memoryText != memoryOriginal;
            if (brokenOnDisk) return model is not null || rawText != Norm(file.Text);
            return rawError is not null || model is null || !JsonNode.DeepEquals(model, original);
        }
    }

    /// <summary>Saves the open file (Ctrl+S).</summary>
    public void Save() => _ = SaveAsync(force: false);

    /// <summary>
    /// Before the window shows another view or closes: with unsaved edits, asks to save them, drop
    /// them, or stay. True when it is fine to leave.
    /// </summary>
    public async Task<bool> ConfirmLeave()
    {
        if (!HasUnsavedChanges || file is null) return true;
        var keys = file.Kind == "json" && !brokenOnDisk ? ChangedKeys() : [];
        var canSave = CanSave;
        var body = keys.Count > 0
            ? $"You have {keys.Count} unsaved change{(keys.Count == 1 ? "" : "s")} ({string.Join(", ", keys)})."
            : "You have unsaved changes.";
        if (!canSave) body += rawError is not null ? " Fix the JSON syntax error to save them." : " Fix the highlighted values to save them.";
        var dialog = new ContentDialog
        {
            Title = $"Save changes to {Path.GetFileName(file.Path)}?",
            Content = Ui.Text(body),
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Discard changes",
            CloseButtonText = "Cancel",
            DefaultButton = canSave ? ContentDialogButton.Primary : ContentDialogButton.Close,
            IsPrimaryButtonEnabled = canSave,
        };
        switch (await Ui.Show(dialog, this))
        {
            case ContentDialogResult.Primary:
                return await SaveAsync(force: false);
            case ContentDialogResult.Secondary:
                Apply(file);
                ShowChrome();
                ShowBody();
                Changed();
                return true;
            default:
                return false;
        }
    }

    /// <summary>"/": the search box in the page header.</summary>
    public void FocusSearch() => HeaderSearch.Focus(FocusState.Keyboard);

    // ---- scopes and the project folder -----------------------------------------------------------
    private SettingsScope? FileScope => SettingsFiles.Scopes.FirstOrDefault(s => s.Id == scope);

    private string? FolderArg => folder == "" ? null : folder;

    private void ShowScopeSelection()
    {
        selecting = true;
        var item = scopeItems.First(i => i.Id == scope);
        Rail.SelectedItem = item;
        ScopePicker.SelectedItem = item;
        selecting = false;
    }

    private void OnRailSelection(object sender, SelectionChangedEventArgs e)
    {
        if (!selecting && Rail.SelectedItem is ScopeItem item) RequestScope(item.Id);
    }

    private void OnScopePicked(object sender, SelectionChangedEventArgs e)
    {
        if (!selecting && ScopePicker.SelectedItem is ScopeItem item) RequestScope(item.Id);
    }

    private void OnTrailClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0) RequestScope("user");
    }

    private async void RequestScope(string id) => await GoToScope(id);

    /// <summary>Opens a scope, asking about unsaved edits first. True when the scope is open, false when the person stayed.</summary>
    private async Task<bool> GoToScope(string id)
    {
        if (id == scope) return true;
        // Out of the rail's own selection event before its selection may be put back.
        await Task.Yield();
        if (saving || !await ConfirmLeave())
        {
            ShowScopeSelection();
            return false;
        }
        scope = id;
        ShowScopeSelection();
        await Open();
        return true;
    }

    /// <summary>The folders of the sessions listed now, as quick choices.</summary>
    private void FillFolderChoices()
    {
        fillingFolder = true;
        var choices = Deck.Live.Sessions.Select(s => s.Cwd).OfType<string>().Where(c => c != "")
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
        if (folder != "" && !choices.Contains(folder, StringComparer.OrdinalIgnoreCase)) choices.Insert(0, folder);
        FolderBox.Items.Clear();
        foreach (var choice in choices) FolderBox.Items.Add(choice);
        FolderBox.SelectedItem = choices.FirstOrDefault(c => string.Equals(c, folder, StringComparison.OrdinalIgnoreCase));
        FolderBox.Text = folder;
        fillingFolder = false;
    }

    private void OnFolderPicked(object sender, SelectionChangedEventArgs e)
    {
        if (!fillingFolder && FolderBox.SelectedItem is string path) RequestFolder(path);
    }

    private void OnFolderTyped(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        args.Handled = true;
        RequestFolder(args.Text.Trim().Trim('"'));
    }

    private async void OnBrowseFolder(object sender, RoutedEventArgs e)
    {
        if (await new FolderPicker(App.WindowId).PickSingleFolderAsync() is { } picked) RequestFolder(picked.Path);
    }

    private async void RequestFolder(string path)
    {
        // Out of the box's own selection event before its items are refilled.
        await Task.Yield();
        if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || saving || !await ConfirmLeave())
        {
            FillFolderChoices();
            return;
        }
        folder = path;
        FillFolderChoices();
        await Open();
    }

    private void Fold(bool narrow)
    {
        RailColumn.Width = new GridLength(narrow ? 0 : 220);
        Rail.Visibility = PageTitle.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        ScopePicker.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- opening a scope -------------------------------------------------------------------------
    /// <summary>Reads the scope's file (or list) again. Edits not saved are dropped: ask first.</summary>
    private async Task Open()
    {
        var gen = ++loadGen;
        file = null;
        model = null;
        original = [];
        brokenOnDisk = false;
        rawText = memoryText = memoryOriginal = "";
        rawError = savedNote = null;
        conflict = false;
        fieldErrors.Clear();
        backups = [];
        ErrorBar.IsOpen = ConflictBar.IsOpen = FileNotice.IsOpen = ResultBar.IsOpen = false;
        bodyMessage = scope switch
        {
            PluginsScope => "Asking Claude Code for its plugins...",
            MarketplacesScope => "Asking Claude Code for its plugin marketplaces...",
            McpScope => "Reading Claude Code's MCP servers...",
            _ => "Reading the file...",
        };
        ShowChrome();
        ShowBody();
        Changed();

        if (scope is PluginsScope or MarketplacesScope or McpScope)
        {
            await Reload(gen);
            return;
        }
        var def = FileScope!;
        if (def.NeedsFolder && folder == "")
        {
            bodyMessage = "Choose a project folder above to edit its settings.";
            ShowBody();
            return;
        }
        SetBusy(true);
        try
        {
            var target = FolderArg;
            var (read, list) = await Task.Run(() => (SettingsFiles.Read(def.Id, target), ListBackups(def.Id, target)));
            if (def.Kind == "json") await LoadSchema();
            if (gen != loadGen) return;
            backups = list;
            bodyMessage = null;
            Apply(read);
        }
        catch (Exception ex) when (ex is UserError or IOException or UnauthorizedAccessException)
        {
            if (gen != loadGen) return;
            bodyMessage = ex is UserError ? ex.Message : $"The file couldn't be read: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
        ShowChrome();
        ShowBody();
        Changed();
    }

    private static IReadOnlyList<SettingsBackup> ListBackups(string scopeId, string? target)
    {
        try { return SettingsFiles.ListBackups(scopeId, target).Backups; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Puts the file's own content into the editor, dropping any edits.</summary>
    private void Apply(SettingsFile read)
    {
        file = read;
        conflict = false;
        ConflictBar.IsOpen = false;
        fieldErrors.Clear();
        if (read.Kind == "text")
        {
            memoryOriginal = memoryText = Norm(read.Text);
        }
        else
        {
            brokenOnDisk = false;
            rawError = null;
            JsonObject parsed = [];
            if (read.Exists && read.Text.Trim() != "")
            {
                if (TryParseObject(read.Text, out var found, out var error)) parsed = found!;
                else
                {
                    brokenOnDisk = true;
                    rawError = error;
                }
            }
            original = parsed;
            model = brokenOnDisk ? null : (JsonObject)parsed.DeepClone();
            rawText = brokenOnDisk ? Norm(read.Text) : Pretty(parsed);
            // A file that isn't valid JSON can only be fixed as text.
            if (brokenOnDisk) section = "raw";
        }

        FileNotice.ActionButton = null;
        if (brokenOnDisk)
        {
            FileNotice.Severity = InfoBarSeverity.Error;
            FileNotice.Title = "";
            FileNotice.Message = "This file has a JSON syntax error. Fix it here or restore a backup.";
            if (backups.Count > 0)
            {
                var menu = new MenuFlyout();
                FillBackupMenu(menu);
                FileNotice.ActionButton = new DropDownButton { Content = "Restore backup", Flyout = menu };
            }
            FileNotice.IsOpen = true;
        }
        else if (!read.Exists)
        {
            FileNotice.Severity = InfoBarSeverity.Informational;
            FileNotice.Title = "";
            FileNotice.Message = "No file exists at this path yet. Make changes and save to create it.";
            FileNotice.IsOpen = true;
        }
        else FileNotice.IsOpen = false;
    }

    /// <summary>Shows and hides the parts of the page that belong to the scope, and the trail.</summary>
    private void ShowChrome()
    {
        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        var def = FileScope;
        var isFile = def is not null;
        FolderBar.Visibility = Shown(def?.NeedsFolder == true || scope == McpScope);
        FolderHint.Text = scope == McpScope ? "Optional: lists that project's own servers too." : "";
        FileLine.Visibility = Shown(file is not null);
        FilePath.Text = file?.Path ?? "";
        ToolTipService.SetToolTip(FilePath, file?.Path);
        Sections.Visibility = Shown(file?.Kind == "json");
        PluginCommands.Visibility = Shown(scope == PluginsScope);
        MarketCommands.Visibility = Shown(scope == MarketplacesScope);
        McpCommands.Visibility = Shown(scope == McpScope);
        SaveBar.Visibility = Shown(isFile && file is not null);
        ShowCommands();

        selecting = true;
        Sections.SelectedItem = Sections.Items.FirstOrDefault(i => (string)i.Tag == section);
        PluginTabs.SelectedItem = PluginTabs.Items.FirstOrDefault(i => (string)i.Tag == pluginTab);
        selecting = false;

        var crumbs = new List<string> { "Claude Code settings", scopeItems.First(i => i.Id == scope).Label };
        if ((def?.NeedsFolder == true || scope == McpScope) && folder != "") crumbs.Add(Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } leaf ? leaf : folder);
        Trail.ItemsSource = crumbs;
        RefreshSaveBar();
    }

    private void OnSectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (selecting || sender.SelectedItem?.Tag is not string tag || tag == section) return;
        section = tag;
        ShowBody();
    }

    /// <summary>Builds the open section, editor or list again from what is in memory.</summary>
    private void ShowBody()
    {
        cardRefresh.Clear();
        applyAllFilter = null;
        Body.Child = scope switch
        {
            PluginsScope => PluginsView(),
            MarketplacesScope => MarketplacesView(),
            McpScope => McpView(),
            _ when file is null => Message(bodyMessage ?? ""),
            _ when file.Kind == "text" => MemoryEditor(),
            _ when model is null && section != "raw" => BrokenNotice(),
            _ => section switch
            {
                "all" => AllSettings(),
                "permissions" => PermissionsSection(),
                "env" => EnvironmentSection(),
                "raw" => RawEditor(),
                _ => CommonSection(),
            },
        };
    }

    // ---- the save bar --------------------------------------------------------------------------
    private bool CanSave => HasUnsavedChanges && rawError is null && fieldErrors.Count == 0 && !conflict && !saving;

    /// <summary>Something was edited: the save bar says what, and the window hears whether anything is unsaved.</summary>
    private void Changed()
    {
        var dirty = HasUnsavedChanges;
        if (dirty) savedNote = null;
        RefreshSaveBar();
        if (dirty == reportedDirty) return;
        reportedDirty = dirty;
        UnsavedChanged?.Invoke(dirty);
    }

    private void RefreshSaveBar()
    {
        if (file is null) return;
        var dirty = HasUnsavedChanges;
        SaveStatus.Text = conflict ? "This file changed on disk since you opened it."
            : rawError is not null ? "Fix the JSON syntax error before saving."
            : fieldErrors.Count > 0 ? "Fix the highlighted values before saving."
            : !dirty ? savedNote ?? (file.Exists ? "No unsaved changes." : "No file here yet. Saving creates it.")
            : file.Kind == "text" || brokenOnDisk ? "Unsaved changes."
            : ChangedKeys() is { Count: > 0 } keys ? $"{keys.Count} unsaved change{(keys.Count == 1 ? "" : "s")}: {string.Join(", ", keys)}"
            : "Unsaved changes.";
        ToolTipService.SetToolTip(SaveStatus, SaveStatus.Text);
        SaveButton.IsEnabled = CanSave;
        RevertButton.IsEnabled = dirty && !saving;
        ToolTipService.SetToolTip(RevertButton, dirty ? "Put back what the file had when it was opened" : "No unsaved changes.");
        BackupsButton.Content = $"Backups ({backups.Count})";
        BackupsButton.IsEnabled = backups.Count > 0 && !saving;
        FillBackupMenu(BackupsMenu);
    }

    private void FillBackupMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        foreach (var backup in backups)
        {
            var item = new MenuFlyoutItem { Text = $"{When(backup.SavedAt) ?? backup.Name}  ({backup.Size:N0} bytes)" };
            item.Click += async (_, _) => await RestoreBackup(backup);
            menu.Items.Add(item);
        }
    }

    /// <summary>The settings that differ from the file, one level into objects: model, permissions.allow.</summary>
    private List<string> ChangedKeys()
    {
        var found = new List<string>();
        if (model is null) return found;
        foreach (var key in original.Select(p => p.Key).Concat(model.Select(p => p.Key)).Distinct())
        {
            var before = original[key];
            var after = model[key];
            if (JsonNode.DeepEquals(before, after)) continue;
            if (before is JsonObject a && after is JsonObject b)
                found.AddRange(a.Select(p => p.Key).Concat(b.Select(p => p.Key)).Distinct().Where(k => !JsonNode.DeepEquals(a[k], b[k])).Select(k => $"{key}.{k}"));
            else found.Add(key);
        }
        return found;
    }

    private void OnSave(object sender, RoutedEventArgs e) => Save();

    private void OnRevert(object sender, RoutedEventArgs e)
    {
        if (file is null) return;
        Apply(file);
        ShowChrome();
        ShowBody();
        Changed();
    }

    /// <summary>Writes the editor's content over the file it was read from. False when it wasn't saved.</summary>
    private async Task<bool> SaveAsync(bool force)
    {
        if (file is null || saving) return false;
        if (!HasUnsavedChanges) return true;
        if (rawError is not null || fieldErrors.Count > 0)
        {
            ShowError(rawError is not null ? "Fix the JSON syntax error before saving." : "Fix the highlighted values before saving.");
            return false;
        }
        var target = file;
        var gen = loadGen;
        // What is written now; anything typed while it is written stays unsaved.
        var savedModel = model?.DeepClone() as JsonObject;
        var savedMemory = memoryText;
        var text = target.Kind == "json" ? Pretty(savedModel!) + "\n" : savedMemory;
        saving = true;
        SetBusy(true);
        ErrorBar.IsOpen = false;
        RefreshSaveBar();
        try
        {
            var written = await Task.Run(() => SettingsFiles.Write(target.Scope, target.Folder, text, target.Stamp, force));
            var list = await Task.Run(() => ListBackups(target.Scope, target.Folder));
            if (gen != loadGen) return true;
            file = written;
            backups = list;
            conflict = false;
            ConflictBar.IsOpen = false;
            FileNotice.IsOpen = false;
            if (target.Kind == "json")
            {
                original = savedModel!;
                brokenOnDisk = false;
            }
            else memoryOriginal = savedMemory;
            savedNote = written.BackupPath is null ? "Saved." : "Saved. The version before it was backed up.";
            foreach (var refresh in cardRefresh.ToList()) refresh();
            return true;
        }
        catch (UserError error) when (error.Status == 409)
        {
            if (gen == loadGen)
            {
                conflict = true;
                ConflictBar.IsOpen = true;
            }
            return false;
        }
        catch (Exception ex) when (ex is UserError or IOException or UnauthorizedAccessException)
        {
            if (gen == loadGen) ShowError(ex is UserError ? ex.Message : $"The file couldn't be saved: {ex.Message}");
            return false;
        }
        finally
        {
            saving = false;
            SetBusy(false);
            if (gen == loadGen)
            {
                ShowChrome();
                Changed();
            }
        }
    }

    private async Task RestoreBackup(SettingsBackup backup)
    {
        if (file is null || saving) return;
        var body = $"The file goes back to the version saved {When(backup.SavedAt) ?? backup.Name}. What it has now is backed up first, so you can restore that again.";
        if (HasUnsavedChanges) body += " Your unsaved changes are dropped.";
        if (!await Ui.Confirm(this, "Restore this backup?", body, "Restore backup")) return;
        var target = file;
        var gen = loadGen;
        saving = true;
        SetBusy(true);
        ErrorBar.IsOpen = false;
        RefreshSaveBar();
        try
        {
            var restored = await Task.Run(() => SettingsFiles.Restore(target.Scope, target.Folder, backup.Name, target.Stamp));
            var list = await Task.Run(() => ListBackups(target.Scope, target.Folder));
            if (gen != loadGen) return;
            backups = list;
            Apply(restored);
            savedNote = "Backup restored. The version before it was backed up.";
        }
        catch (UserError error) when (error.Status == 409)
        {
            if (gen == loadGen) ShowError("This file changed on disk since you opened it. Reload it, then restore the backup again.", "Reload", () => _ = Open());
        }
        catch (Exception ex) when (ex is UserError or IOException or UnauthorizedAccessException)
        {
            if (gen == loadGen) ShowError(ex is UserError ? ex.Message : $"The backup couldn't be restored: {ex.Message}");
        }
        finally
        {
            saving = false;
            SetBusy(false);
            if (gen == loadGen)
            {
                ShowChrome();
                ShowBody();
                Changed();
            }
        }
    }

    private void OnConflictReload(object sender, RoutedEventArgs e) => _ = Open();

    private async void OnConflictOverwrite(object sender, RoutedEventArgs e)
    {
        if (!await Ui.Confirm(this, "Overwrite the file on disk?", "Changes made outside Claude Deck since you opened this file will be replaced. The file as it is on disk now is backed up first.", "Overwrite file")) return;
        conflict = false;
        ConflictBar.IsOpen = false;
        _ = SaveAsync(force: true);
    }

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        if (file is not null) Deck.Copy(file.Path);
    }

    /// <summary>The file's folder, or the nearest one above it that exists yet.</summary>
    private void OnOpenFileFolder(object sender, RoutedEventArgs e)
    {
        var dir = Path.GetDirectoryName(file?.Path);
        while (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) dir = Path.GetDirectoryName(dir);
        Deck.OpenFolder(dir);
    }

    // ---- small helpers ---------------------------------------------------------------------------
    private void SetBusy(bool on)
    {
        busyCount = Math.Max(0, busyCount + (on ? 1 : -1));
        Busy.Visibility = busyCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(string message, string? action = null, Action? run = null)
    {
        ErrorBar.Message = message;
        if (action is not null && run is not null)
        {
            var button = new Button { Content = action };
            button.Click += (_, _) =>
            {
                ErrorBar.IsOpen = false;
                run();
            };
            ErrorBar.ActionButton = button;
        }
        else ErrorBar.ActionButton = null;
        ErrorBar.IsOpen = true;
    }

    private void ShowResult(string message)
    {
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
    }

    private static string? When(long? ms) => ms is { } t ? DateTimeOffset.FromUnixTimeMilliseconds(t).LocalDateTime.ToString("g") : null;

    /// <summary>Plain \n line breaks: a TextBox gives \r, a file may have \r\n.</summary>
    private static string Norm(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string Pretty(JsonNode node) => Norm(node.ToJsonString(PrettyJson));

    /// <summary>Parses settings text: a JSON object, checked as strictly as Save checks it.</summary>
    private static bool TryParseObject(string text, out JsonObject? parsed, out string? error)
    {
        parsed = null;
        if (!TryParseValue(text, out var node, out error)) return false;
        if (node is not JsonObject obj)
        {
            error = "Settings must be a JSON object, in braces: { ... }";
            return false;
        }
        parsed = obj;
        return true;
    }

    /// <summary>Parses one JSON value. The error names the line and column.</summary>
    private static bool TryParseValue(string text, out JsonNode? parsed, out string? error)
    {
        parsed = null;
        error = null;
        try
        {
            parsed = JsonNode.Parse(text);
            // A key given twice is found only when the object is first read.
            if (parsed is JsonObject obj) _ = obj.Count;
            return true;
        }
        catch (JsonException ex)
        {
            var said = ex.Message;
            foreach (var cut in new[] { " Path:", " LineNumber:" })
                if (said.IndexOf(cut, StringComparison.Ordinal) is var at and > 0) said = said[..at];
            error = ex.LineNumber is { } line ? $"Line {line + 1}, column {ex.BytePositionInLine + 1}: {said.Trim()}" : said.Trim();
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            error = $"The JSON can't be read: {ex.Message}";
            return false;
        }
    }
}

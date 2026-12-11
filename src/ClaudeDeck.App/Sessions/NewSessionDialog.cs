using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;

namespace ClaudeDeck.App.Sessions;

/// <summary>
/// Starts a session: the folder, then what is optional (name, model, effort, permissions, tag,
/// worktree, more folders, extra arguments, a first prompt). The command it will run is shown
/// as it is built.
/// </summary>
public sealed class NewSessionDialog : ContentDialog
{
    private const string FromSettings = "From your settings";

    private readonly TextBox folder = new() { PlaceholderText = @"C:\path\to\project", IsSpellCheckEnabled = false };
    private readonly ToggleButton pin = new() { Content = new FontIcon { Glyph = "\uE718", FontSize = 14 }, Width = 32, Height = 32, Padding = new Thickness(0) };
    private readonly StackPanel chips = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBox name = new() { PlaceholderText = "Optional", MaxLength = 120 };
    private readonly RadioButtons startWith = new() { MaxColumns = 2 };
    private readonly ComboBox model = new() { IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox effort = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox permissions = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly RadioButtons tag = new() { MaxColumns = 4 };
    // The tags the choices stand for, after "No tag". Read again when "New tag..." adds one.
    private List<TagDef> tags = Tags.All();
    private readonly CheckBox worktree = new() { Content = "Work in a new git worktree" };
    private readonly TextBox worktreeName = new() { PlaceholderText = "Worktree name (optional)", IsEnabled = false, IsSpellCheckEnabled = false };
    private readonly TextBox addDirs = new() { PlaceholderText = "One folder per line", AcceptsReturn = true, MinHeight = 56, IsSpellCheckEnabled = false };
    private readonly TextBox extraArgs = new() { PlaceholderText = "--verbose", IsSpellCheckEnabled = false };
    private readonly TextBox prompt = new() { PlaceholderText = "Claude starts on this as soon as the session opens", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 160 };
    private readonly TextBlock preview = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly InfoBar problem = new() { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false };

    /// <summary>The session that was started, once the dialog closes with its main button.</summary>
    public string? Created { get; private set; }

    public NewSessionDialog(IReadOnlyList<SessionView> sessions)
    {
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
        Title = "New session";
        PrimaryButtonText = "Start session";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        Resources["ContentDialogMaxWidth"] = 688.0;

        var prefs = Prefs.Load();
        folder.Text = prefs.Text("defaultFolder");
        preview.Style = (Style)Application.Current.Resources["DeckCodeStyle"];
        foreach (var box in new[] { worktreeName, addDirs, extraArgs }) box.FontFamily = (FontFamily)Application.Current.Resources["DeckCodeFontFamily"];

        startWith.Items.Add("New conversation");
        startWith.Items.Add("Continue the most recent in this folder");
        startWith.SelectedIndex = 0;
        model.Items.Add(FromSettings);
        foreach (var alias in Launch.ModelAliases) model.Items.Add(alias);
        // Then the exact versions Claude Code itself lists, for pinning one.
        foreach (var known in Models.Load().Models.Select(m => m.ResolvedModel).Where(id => id != "").Distinct()) model.Items.Add(known);
        model.SelectedIndex = 0;

        // Presets: the options saved under a name, to fill the form in one pick.
        preset.Items.Add("No preset");
        foreach (var saved in prefs.Values["presets"]!.AsArray()) preset.Items.Add(saved!["name"]!.GetValue<string>());
        preset.SelectedIndex = 0;
        preset.SelectionChanged += (_, _) => ApplyPreset();
        var presetName = new TextBox { PlaceholderText = "Preset name", Width = 220, MaxLength = 60 };
        var savePreset = new Button { Content = "Save" };
        var saveAs = new Button { Content = "Save as preset...", Flyout = new Flyout { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { presetName, savePreset } } } };
        savePreset.Click += (_, _) =>
        {
            if (SavePreset(presetName.Text.Trim())) saveAs.Flyout.Hide();
        };
        var nameRow = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        Place(nameRow, Labeled("Name", name), 0);
        Place(nameRow, Labeled("Preset", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { preset, saveAs } }), 1);
        Fill(effort, Launch.Efforts);
        Fill(permissions, Launch.PermissionModes);
        FillTags(null);
        AutomationProperties.SetName(tag, "Tag");
        var newTag = new Button { Content = "New tag...", HorizontalAlignment = HorizontalAlignment.Left };
        var newTagFlyout = new Flyout();
        newTagFlyout.Opening += (_, _) => newTagFlyout.Content = NewTagFields(newTagFlyout);
        newTag.Flyout = newTagFlyout;

        var browse = new Button { Content = "Browse..." };
        browse.Click += async (_, _) =>
        {
            var picked = await new FolderPicker(App.WindowId).PickSingleFolderAsync();
            if (picked is not null) folder.Text = picked.Path;
        };
        ToolTipService.SetToolTip(pin, "Pin this folder");
        AutomationProperties.SetName(pin, "Pin this folder");
        pin.Click += (_, _) => TogglePin();

        // Pinned folders first, then the folders of the sessions listed now.
        var pinned = prefs.Values["favorites"]!.AsArray().Select(f => f!.GetValue<string>()).ToList();
        var recent = sessions.Select(s => s.Cwd).OfType<string>().Where(c => !pinned.Contains(c, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Take(4);
        foreach (var path in pinned.Concat(recent).Take(8))
        {
            var chip = new Button { Content = Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } leaf ? leaf : path, Padding = new Thickness(8, 2, 8, 2), MinHeight = 28 };
            ToolTipService.SetToolTip(chip, path);
            chip.Click += (_, _) => folder.Text = path;
            chips.Children.Add(chip);
        }

        var more = new Expander
        {
            Header = "More options (git worktree, additional folders, extra arguments)", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 8, Children = { worktree, worktreeName, Labeled("Additional folders", addDirs), Labeled("Extra command-line arguments", extraArgs) } },
        };

        var folderRow = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
        Place(folderRow, folder, 0);
        Place(folderRow, browse, 1);
        Place(folderRow, pin, 2);
        var three = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition(), new ColumnDefinition() } };
        Place(three, Labeled("Model", model), 0);
        Place(three, Labeled("Effort", effort), 1);
        Place(three, Labeled("Permissions", permissions), 2);
        var copy = new HyperlinkButton { Content = "Copy", Padding = new Thickness(4, 0, 4, 0) };
        copy.Click += (_, _) => Deck.Copy(preview.Text);
        var runs = new Grid { ColumnSpacing = 8, Padding = new Thickness(8), CornerRadius = new CornerRadius(4), Background = Themes.Brush("DeckSurfaceSunkBrush"), ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        Place(runs, preview, 0);
        Place(runs, copy, 1);
        Loaded += (_, _) => runs.Background = Themes.Brush("DeckSurfaceSunkBrush");

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 12, Width = 620,
                Children =
                {
                    Labeled("Folder", new StackPanel { Spacing = 6, Children = { folderRow, chips } }),
                    nameRow,
                    Labeled("Start with", startWith),
                    three,
                    Labeled("Tag", new StackPanel { Spacing = 6, Children = { tag, newTag } }),
                    more,
                    Labeled("First prompt (optional)", prompt),
                    runs,
                    problem,
                },
            },
        };

        folder.TextChanged += (_, _) => Changed();
        name.TextChanged += (_, _) => Changed();
        worktreeName.TextChanged += (_, _) => Changed();
        addDirs.TextChanged += (_, _) => Changed();
        extraArgs.TextChanged += (_, _) => Changed();
        prompt.TextChanged += (_, _) => Changed();
        startWith.SelectionChanged += (_, _) => Changed();
        effort.SelectionChanged += (_, _) => Changed();
        permissions.SelectionChanged += (_, _) => Changed();
        model.SelectionChanged += (_, _) => Changed();
        model.TextSubmitted += (_, _) => Changed();
        worktree.Click += (_, _) => Changed();
        PrimaryButtonClick += OnStart;
        Changed();
    }

    /// <summary>
    /// "No tag", then each tag with a swatch of its color. <paramref name="select"/> is the tag chosen; without
    /// one (or when it isn't in the list) the first tag is, when there is one.
    /// </summary>
    private void FillTags(string? select)
    {
        tags = Tags.All();
        tag.Items.Clear();
        var none = new TextBlock { Text = "No tag", VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(none, "No tag");
        tag.Items.Add(none);
        foreach (var def in tags)
        {
            var choice = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            choice.Children.Add(Deck.Swatch(def.Id, Themes.Shown, 12));
            choice.Children.Add(new TextBlock { Text = def.Name, VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(choice, def.Name);
            tag.Items.Add(choice);
        }
        var at = select is null ? -1 : tags.FindIndex(t => t.Id == select);
        tag.SelectedIndex = at >= 0 ? at + 1 : tags.Count > 0 ? 1 : 0;
    }

    /// <summary>
    /// The "New tag..." flyout: a name and a color. A flyout rather than the tag dialog, because Windows
    /// shows one dialog at a time and this one is open. The new tag is chosen.
    /// </summary>
    private StackPanel NewTagFields(Flyout flyout)
    {
        var body = TagDialog.Build(null, ActualTheme, out var name, out var picker, out var problem, out _);
        body.Width = 320;
        void Create()
        {
            try
            {
                var made = Tags.Add(name.Text, TagDialog.Hex(picker.Color));
                FillTags(made.Id);
                flyout.Hide();
            }
            catch (UserError error)
            {
                TagDialog.Reject(name, problem, error.Message);
            }
        }
        var create = new Button { Content = "Create", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        create.Click += (_, _) => Create();
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => flyout.Hide();
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { create, cancel } });
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Create();
        };
        // The name box takes the keyboard as the flyout opens.
        void Focus(object? sender, object args)
        {
            flyout.Opened -= Focus;
            name.Focus(FocusState.Programmatic);
        }
        flyout.Opened += Focus;
        return body;
    }

    private static void Fill(ComboBox box, IEnumerable<string> values)
    {
        box.Items.Add(FromSettings);
        foreach (var value in values) box.Items.Add(value);
        box.SelectedIndex = 0;
    }

    private static void Place(Grid grid, FrameworkElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static StackPanel Labeled(string label, FrameworkElement control)
    {
        AutomationProperties.SetName(control, label);
        return new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = label, Style = (Style)Application.Current.Resources["DeckLaneHeaderStyle"] }, control },
        };
    }

    private static string Choice(ComboBox box) => box.SelectedItem as string is { } value && value != FromSettings ? value : "";

    private string ModelChoice => (model.SelectedItem as string ?? model.Text ?? "").Trim() is { } value && value != FromSettings ? value : "";

    private LaunchOptions Options() => new()
    {
        Cwd = folder.Text,
        Name = name.Text,
        Mode = startWith.SelectedIndex == 1 ? "continue" : "new",
        Model = ModelChoice,
        Effort = Choice(effort),
        PermissionMode = Choice(permissions),
        Color = tag.SelectedIndex > 0 && tag.SelectedIndex <= tags.Count ? tags[tag.SelectedIndex - 1].Id : "",
        Worktree = worktree.IsChecked == true ? worktreeName.Text.Trim() is { Length: > 0 } named ? named : "*" : "",
        AddDirs = addDirs.Text.Split('\r', '\n').Select(line => line.Trim()).Where(line => line != "").ToList(),
        ExtraArgs = extraArgs.Text,
        Prompt = prompt.Text,
    };

    /// <summary>The form changed: show the command it now builds, or what is wrong with it.</summary>
    private void Changed()
    {
        var continuing = startWith.SelectedIndex == 1;
        worktree.IsEnabled = !continuing;
        ToolTipService.SetToolTip(worktree, continuing ? "Worktrees apply to new conversations only." : null);
        worktreeName.IsEnabled = !continuing && worktree.IsChecked == true;
        var pinned = Prefs.Load().Values["favorites"]!.AsArray().Any(f => string.Equals(f!.GetValue<string>(), folder.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        pin.IsChecked = pinned;
        try
        {
            var o = Launch.Normalize(Options());
            Launch.RequireFolder(o.Cwd);
            preview.Text = Launch.DisplayCommand(Launch.BuildArgs(o, "<new>").Args);
            problem.IsOpen = false;
            IsPrimaryButtonEnabled = true;
        }
        catch (UserError error)
        {
            preview.Text = "";
            problem.Message = error.Message;
            problem.IsOpen = true;
            IsPrimaryButtonEnabled = false;
        }
    }

    private readonly ComboBox preset = new() { MinWidth = 160 };

    /// <summary>Fills the form from the chosen preset. What a preset leaves out stays as it is.</summary>
    private void ApplyPreset()
    {
        if (preset.SelectedIndex <= 0) return;
        var saved = Prefs.Load().Values["presets"]!.AsArray().ElementAtOrDefault(preset.SelectedIndex - 1);
        if (saved?["options"] is not JsonObject o) return;
        string? Text(string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
        static void Pick(ComboBox box, string? value)
        {
            if (value is null) return;
            box.SelectedItem = box.Items.Contains(value) ? value : box.Items[0];
        }
        if (Text("cwd") is { Length: > 0 } cwd) folder.Text = cwd;
        if (Text("model") is { } chosen)
        {
            if (chosen == "") model.SelectedIndex = 0;
            else if (model.Items.Contains(chosen)) model.SelectedItem = chosen;
            else model.Text = chosen;
        }
        Pick(effort, Text("effort"));
        Pick(permissions, Text("permissionMode"));
        // A preset remembers its tag by id; "" is no tag, and so is a tag deleted since.
        if (Text("color") is { } color)
        {
            tag.SelectedIndex = tags.FindIndex(t => t.Id == color) is >= 0 and var at ? at + 1 : 0;
        }
        if (Text("extraArgs") is { } extra) extraArgs.Text = extra;
        if (o["addDirs"] is JsonArray dirs) addDirs.Text = string.Join("\r\n", dirs.Select(d => d?.ToString()));
        // Saved by either version: true, a name, or false.
        var tree = o["worktree"];
        worktree.IsChecked = tree is JsonValue t && (t.TryGetValue<bool>(out var on) ? on : t.TryGetValue<string>(out var named) && named != "");
        worktreeName.Text = tree is JsonValue n && n.TryGetValue<string>(out var treeName) ? treeName : "";
        Changed();
    }

    /// <summary>Saves the form's options under a name, in place of a preset of the same name.</summary>
    private bool SavePreset(string presetName)
    {
        if (presetName == "") return false;
        try
        {
            var o = Launch.Normalize(Options());
            var options = new JsonObject
            {
                ["cwd"] = o.Cwd, ["model"] = o.Model, ["effort"] = o.Effort, ["permissionMode"] = o.PermissionMode, ["color"] = o.Color,
                ["extraArgs"] = o.ExtraArgs, ["addDirs"] = new JsonArray(o.AddDirs.Select(d => (JsonNode)d).ToArray()),
                ["worktree"] = o.Worktree == "" ? false : o.Worktree == "*" ? true : o.Worktree,
            };
            var presets = Prefs.Load().Values["presets"]!.AsArray().Where(p => !string.Equals(p!["name"]!.GetValue<string>(), presetName, StringComparison.OrdinalIgnoreCase)).Select(p => p!.DeepClone()).ToList();
            presets.Add(new JsonObject { ["name"] = presetName, ["options"] = options });
            Prefs.Save(new JsonObject { ["presets"] = new JsonArray([.. presets]) });
            if (!preset.Items.Contains(presetName)) preset.Items.Add(presetName);
            return true;
        }
        catch (UserError error)
        {
            problem.Message = error.Message;
            problem.IsOpen = true;
            return false;
        }
    }

    private void TogglePin()
    {
        var path = folder.Text.Trim();
        if (path == "") return;
        var favorites = Prefs.Load().Values["favorites"]!.AsArray().Select(f => f!.GetValue<string>()).ToList();
        var at = favorites.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) favorites.RemoveAt(at);
        else favorites.Add(path);
        Prefs.Save(new JsonObject { ["favorites"] = new JsonArray(favorites.Select(f => (JsonNode)f).ToArray()) });
        Changed();
    }

    private void OnStart(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            Created = Deck.Terminals.Create(Options()).Id;
        }
        catch (UserError error)
        {
            // Stay open, with why it didn't start (the billing guard, Claude Code missing).
            args.Cancel = true;
            problem.Message = error.Message;
            problem.IsOpen = true;
        }
    }
}

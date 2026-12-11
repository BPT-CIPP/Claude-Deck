using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;

namespace ClaudeDeck.App.SettingsViews;

/// <summary>
/// The sections of a settings file (Common, All settings, Permissions, Environment, Raw JSON) and
/// the CLAUDE.md editor. Every section edits the same JSON document in memory, so moving between
/// them keeps what was typed.
/// </summary>
public sealed partial class SettingsPage
{
    // The settings people change most, from the browser version's list, with plain names.
    private static readonly (string Key, string Name)[] Common =
    [
        ("model", "Model"), ("effortLevel", "Effort level"), ("tui", "Terminal renderer"), ("theme", "Claude Code terminal theme"),
        ("viewMode", "Transcript view"), ("outputStyle", "Output style"), ("alwaysThinkingEnabled", "Extended thinking by default"),
        ("autoCompactEnabled", "Compact automatically"), ("language", "Response language"), ("respectGitignore", "File picker follows .gitignore"),
        ("includeGitInstructions", "Built-in git instructions"), ("cleanupPeriodDays", "Days to keep sessions"),
        ("inputNeededNotifEnabled", "Phone notification when input is needed"), ("spinnerTipsEnabled", "Tips while Claude works"),
        ("autoUpdatesChannel", "Update channel"), ("verbose", "Full tool output"),
    ];

    // Settings easily taken for Claude Deck's own.
    private static readonly Dictionary<string, string> Notes = new()
    {
        ["theme"] = "Sets the colors of Claude Code's own interface in its terminal. Claude Deck's look is in Preferences, Appearance.",
    };

    private static readonly (string Name, string Title, string Note, string Placeholder)[] PermissionLists =
    [
        ("allow", "Allow without asking", "Tool rules Claude may use freely, like Bash(git status:*) or Read(./src/**).", "Bash(npm run test:*)"),
        ("ask", "Always ask first", "Rules that always ask first, even in modes that allow more.", "Bash(git push:*)"),
        ("deny", "Never allow", "Rules that are always refused, like Read(./.env) or WebFetch.", "Read(./.env)"),
        ("additionalDirectories", "Additional folders", "Folders outside the project Claude can work in, by full path.", @"C:\path\to\folder"),
    ];

    /// <summary>A setting a card edits: where it lives in the document, and what the schema says of it.</summary>
    private sealed record Slot(string Key, string Title, SettingsSchemaEntry Entry, Func<JsonNode?> Get, Func<JsonNode?> Saved, Action<JsonNode?> Set);

    private sealed class EnvRow
    {
        public string Name = "";
        public string Value = "";
        public JsonNode? Original;
    }

    private IReadOnlyList<SettingsSchemaEntry>? schema;
    private Dictionary<string, SettingsSchemaEntry> schemaByKey = [];
    private SettingsSchemaEntry? defaultModeEntry;
    private string? schemaError;
    private readonly List<Action> cardRefresh = [];
    private string allQuery = "";
    // Re-applies the All settings filter; set while that section is open. The header search box supplies the query.
    private Action? applyAllFilter;
    private bool allOnlySet;
    private List<EnvRow> envRows = [];

    /// <summary>Reads the settings schema the app ships, once.</summary>
    private async Task LoadSchema()
    {
        if (schema is not null || schemaError is not null) return;
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "claude-code-settings.schema.json");
        try
        {
            (schema, defaultModeEntry) = await Task.Run(() =>
            {
                var entries = SettingsSchema.Load(path);
                // The default permission mode is inside "permissions": described the same way, on its own.
                SettingsSchemaEntry? mode = null;
                if (JsonFiles.ReadNode(path) is JsonObject root && root["properties"] is JsonObject props
                    && props["permissions"] is JsonObject permissions && permissions["properties"] is JsonObject inner && inner["defaultMode"] is { } node)
                {
                    var probe = (JsonObject)root.DeepClone();
                    probe["properties"] = new JsonObject { ["defaultMode"] = node.DeepClone() };
                    mode = SettingsSchema.Parse(probe).FirstOrDefault();
                }
                return (entries, mode);
            });
            schemaByKey = schema.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First());
        }
        catch (UserError error)
        {
            schemaError = error.Message;
        }
    }

    // ---- building blocks -----------------------------------------------------------------------
    private static FontFamily CodeFont => (FontFamily)Application.Current.Resources["DeckCodeFontFamily"];

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A scrolling page. Card and form pages pass <paramref name="capped"/>; tables and editors stay full width.</summary>
    private static ScrollViewer Scrolled(StackPanel content, bool capped = false)
    {
        content.Padding = new Thickness(24, 12, 24, 24);
        content.HorizontalAlignment = HorizontalAlignment.Stretch;
        return new ScrollViewer { Content = capped ? Ui.FormWidth(content) : content, HorizontalScrollMode = ScrollMode.Disabled };
    }

    private static TextBlock Note(string text)
    {
        var note = Ui.Text(text, "DeckCaptionStyle");
        note.MaxWidth = Ui.Size("DeckReadingMaxWidth");
        note.HorizontalAlignment = HorizontalAlignment.Left;
        return note;
    }

    private static Border Card(UIElement? child = null) => new()
    {
        Child = child, Padding = new Thickness(16, 12, 16, 12), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
        BorderBrush = Themes.Brush("DeckBorderSubtleBrush"), Background = Themes.Brush("DeckSurfaceLayerBrush"),
    };

    private static FrameworkElement Message(string text)
    {
        var block = Ui.Text(text);
        block.Foreground = Themes.Brush("DeckTextSecondaryBrush");
        block.MaxWidth = 520;
        block.HorizontalAlignment = HorizontalAlignment.Center;
        block.VerticalAlignment = VerticalAlignment.Center;
        block.HorizontalTextAlignment = TextAlignment.Center;
        return block;
    }

    private static TextBlock ErrorText()
    {
        var error = Ui.Text("", "DeckCaptionStyle");
        error.Foreground = Themes.Brush("DeckDangerBrush");
        error.Visibility = Visibility.Collapsed;
        return error;
    }

    /// <summary>A long description shows its first lines, with Show more for the rest.</summary>
    private static FrameworkElement Description(string text)
    {
        var block = Ui.Text(text.Trim(), "DeckCaptionStyle");
        block.MaxLines = 3;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        block.IsTextSelectionEnabled = true;
        block.MaxWidth = Ui.Size("DeckReadingMaxWidth");
        block.HorizontalAlignment = HorizontalAlignment.Left;
        if (text.Length <= 180 && !text.Contains('\n')) return block;
        var more = new HyperlinkButton { Content = "Show more", Padding = new Thickness(0), FontSize = 12 };
        more.Click += (_, _) =>
        {
            var opening = block.MaxLines != 0;
            block.MaxLines = opening ? 0 : 3;
            more.Content = opening ? "Show less" : "Show more";
        };
        return new StackPanel { Spacing = 2, Children = { block, more } };
    }

    /// <summary>"alwaysThinkingEnabled" as "Always thinking enabled".</summary>
    private static string Humanize(string key)
    {
        if (key.Length == 0 || !char.IsLetter(key[0])) return key;
        var words = Regex.Replace(key, "(?<=[a-z0-9])(?=[A-Z])", " ").Split(' ');
        return string.Join(' ', words.Select((w, i) => i == 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w.Length > 1 && w.All(char.IsUpper) ? w : w.ToLowerInvariant()));
    }

    /// <summary>A value as text: a string as it is, anything else as JSON.</summary>
    private static string Show(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node?.ToJsonString(PrettyJson) ?? "";

    private Slot TopLevel(SettingsSchemaEntry entry, string? title = null) =>
        new(entry.Key, title ?? Humanize(entry.Key), entry, () => model?[entry.Key], () => original[entry.Key], value => SetValue(entry.Key, value));

    private void SetValue(string key, JsonNode? value)
    {
        if (model is null) return;
        if (value is null) model.Remove(key);
        else model[key] = value;
        Changed();
    }

    /// <summary>Sets one value inside "permissions", dropping "permissions" when it ends up empty.</summary>
    private void SetPermission(string name, JsonNode? value)
    {
        if (model is null) return;
        if (model["permissions"] is not JsonObject permissions)
        {
            if (value is null) return;
            permissions = [];
            model["permissions"] = permissions;
        }
        if (value is null) permissions.Remove(name);
        else permissions[name] = value;
        if (permissions.Count == 0) model.Remove("permissions");
        Changed();
    }

    // ---- setting cards ---------------------------------------------------------------------------
    /// <summary>
    /// One setting: its name, what it does, and a control for its type. A dot marks an unsaved
    /// change; Reset to default takes the setting out of the file.
    /// </summary>
    private Border SettingCard(Slot slot)
    {
        var host = Card();
        void Build()
        {
            var dot = new Ellipse { Width = 6, Height = 6, Fill = Themes.Brush("DeckAccentBrush"), VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(dot, "Unsaved change");
            AutomationProperties.SetName(dot, "Unsaved change");
            var name = Ui.Text(slot.Title, "DeckBodyStrongStyle", wrap: false);
            var code = Ui.Text(slot.Key, "DeckCodeStyle", wrap: false);
            code.Foreground = Themes.Brush("DeckTextTertiaryBrush");
            code.VerticalAlignment = VerticalAlignment.Center;
            code.IsTextSelectionEnabled = true;
            var left = new StackPanel { Spacing = 4, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, name, code } } } };
            if (Notes.TryGetValue(slot.Key, out var note)) left.Children.Add(Ui.Text(note, "DeckCaptionStyle"));
            if (slot.Entry.Description != "") left.Children.Add(Description(slot.Entry.Description));

            var error = ErrorText();
            var reset = new HyperlinkButton { Content = "Reset to default", Padding = new Thickness(0), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
            AutomationProperties.SetName(reset, $"Reset {slot.Title} to its default");
            void Refresh()
            {
                var value = slot.Get();
                dot.Visibility = Shown(!JsonNode.DeepEquals(value, slot.Saved()));
                reset.Visibility = Shown(value is not null && slot.Entry.Type != "boolean");
                error.Text = fieldErrors.GetValueOrDefault(slot.Key) ?? "";
                error.Visibility = Shown(error.Text != "");
            }
            var control = ValueControl(slot, Refresh);
            reset.Click += (_, _) =>
            {
                fieldErrors.Remove(slot.Key);
                slot.Set(null);
                Build();
            };
            var right = new StackPanel { Spacing = 4, Width = 320, VerticalAlignment = VerticalAlignment.Top, Children = { control, error, reset } };
            var grid = new Grid { ColumnSpacing = 24, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
            grid.Children.Add(left);
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            host.Child = grid;
            Refresh();
            cardRefresh.Add(Refresh);
        }
        Build();
        return host;
    }

    /// <summary>The control for a setting's type. A value of another type than the schema's is edited as JSON.</summary>
    private FrameworkElement ValueControl(Slot slot, Action refresh)
    {
        var value = slot.Get();
        var kind = value?.GetValueKind() ?? JsonValueKind.Undefined;
        FrameworkElement control = slot.Entry.Type switch
        {
            "boolean" when kind is JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False => ThreeWay(slot, refresh),
            "enum" when kind is JsonValueKind.Undefined or JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False =>
                Choice(slot, slot.Entry.Enum, slot.Entry.AllowCustom, refresh),
            "string" when slot.Key == "model" && kind is JsonValueKind.Undefined or JsonValueKind.String =>
                Choice(slot, Launch.ModelAliases.Select(a => (JsonNode?)JsonValue.Create(a)).ToList(), true, refresh),
            "string" when kind is JsonValueKind.Undefined or JsonValueKind.String => TextValue(slot, refresh),
            "number" or "integer" when kind is JsonValueKind.Undefined or JsonValueKind.Number => NumberValue(slot, slot.Entry.Type == "integer", refresh),
            _ => JsonValueBox(slot, refresh),
        };
        if (control is not StackPanel) AutomationProperties.SetName(control, slot.Title);
        return control;
    }

    /// <summary>Default, On or Off: Default leaves the setting out of the file.</summary>
    private StackPanel ThreeWay(Slot slot, Action refresh)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(panel, slot.Title);
        var options = new (string Label, bool? Value)[] { ("Default", null), ("On", true), ("Off", false) };
        var buttons = new List<ToggleButton>();
        void Mark()
        {
            var now = slot.Get();
            for (var i = 0; i < options.Length; i++)
            {
                buttons[i].IsChecked = options[i].Value switch
                {
                    null => now is null,
                    true => now?.GetValueKind() == JsonValueKind.True,
                    false => now?.GetValueKind() == JsonValueKind.False,
                };
            }
        }
        foreach (var (label, flag) in options)
        {
            var button = new ToggleButton { Content = label, MinWidth = 72 };
            AutomationProperties.SetName(button, $"{slot.Title}: {label}");
            button.Click += (_, _) =>
            {
                slot.Set(flag is { } on ? JsonValue.Create(on) : null);
                Mark();
                refresh();
            };
            buttons.Add(button);
            panel.Children.Add(button);
        }
        Mark();
        return panel;
    }

    /// <summary>A list of choices, with Not set first. With allowCustom, another value can be typed.</summary>
    private ComboBox Choice(Slot slot, IReadOnlyList<JsonNode?> options, bool allowCustom, Action refresh)
    {
        const string NotSet = "Not set (default)";
        var value = slot.Get();
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsEditable = allowCustom, PlaceholderText = NotSet };
        var values = new List<JsonNode?> { null };
        box.Items.Add(NotSet);
        foreach (var option in options.Where(o => o is not null))
        {
            values.Add(option);
            box.Items.Add(Show(option));
        }
        if (value is not null && !values.Any(v => JsonNode.DeepEquals(v, value)))
        {
            values.Add(value.DeepClone());
            box.Items.Add(Show(value));
        }
        box.SelectedIndex = value is null ? 0 : values.FindIndex(v => JsonNode.DeepEquals(v, value));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            slot.Set(values[box.SelectedIndex]?.DeepClone());
            refresh();
        };
        if (allowCustom)
        {
            box.TextSubmitted += (_, args) =>
            {
                var text = args.Text.Trim();
                // One of the choices: the box selects it by itself.
                if (text == NotSet || values.Skip(1).Any(v => Show(v) == text)) return;
                args.Handled = true;
                slot.Set(text == "" ? null : JsonValue.Create(text));
                refresh();
            };
        }
        return box;
    }

    private TextBox TextValue(Slot slot, Action refresh)
    {
        var box = new TextBox { Text = Show(slot.Get()), PlaceholderText = "Not set (default)", IsSpellCheckEnabled = false };
        var shown = box.Text;
        box.TextChanged += (_, _) =>
        {
            if (box.Text == shown) return;
            shown = box.Text;
            slot.Set(box.Text == "" ? null : JsonValue.Create(box.Text));
            refresh();
        };
        return box;
    }

    private NumberBox NumberValue(Slot slot, bool integer, Action refresh)
    {
        var box = new NumberBox
        {
            PlaceholderText = "Not set (default)", SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch,
            Value = slot.Get() is JsonValue v && v.TryGetValue<double>(out var number) ? number : double.NaN,
        };
        box.ValueChanged += (_, e) =>
        {
            if (double.IsNaN(e.NewValue))
            {
                fieldErrors.Remove(slot.Key);
                slot.Set(null);
            }
            else if (integer && e.NewValue != Math.Floor(e.NewValue))
            {
                fieldErrors[slot.Key] = "Enter a whole number.";
                Changed();
            }
            else
            {
                fieldErrors.Remove(slot.Key);
                slot.Set(integer ? JsonValue.Create((long)e.NewValue) : JsonValue.Create(e.NewValue));
            }
            refresh();
        };
        return box;
    }

    /// <summary>Lists, objects and anything the schema has no single type for, typed as JSON.</summary>
    private TextBox JsonValueBox(Slot slot, Action refresh)
    {
        var value = slot.Get();
        var box = new TextBox
        {
            Text = value is null ? "" : Pretty(value), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 220,
            FontFamily = CodeFont, FontSize = 12, IsSpellCheckEnabled = false, PlaceholderText = "Not set. Type JSON here.",
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        var shown = Norm(box.Text);
        box.TextChanged += (_, _) =>
        {
            var text = Norm(box.Text);
            if (text == shown) return;
            shown = text;
            if (text.Trim() == "")
            {
                fieldErrors.Remove(slot.Key);
                slot.Set(null);
            }
            else if (TryParseValue(text, out var node, out var error))
            {
                fieldErrors.Remove(slot.Key);
                slot.Set(node);
            }
            else
            {
                fieldErrors[slot.Key] = error ?? "Not valid JSON.";
                Changed();
            }
            refresh();
        };
        return box;
    }

    // ---- Common ----------------------------------------------------------------------------------
    private FrameworkElement CommonSection()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Note("The settings people change most. A setting left at its default follows the next level up: project settings override your user settings, and local settings override both."));
        if (schema is null) panel.Children.Add(Note(schemaError ?? "The settings schema is still being read."));
        foreach (var (key, name) in Common)
            if (schemaByKey.TryGetValue(key, out var entry)) panel.Children.Add(SettingCard(TopLevel(entry, name)));
        return Scrolled(panel, capped: true);
    }

    // ---- All settings ----------------------------------------------------------------------------
    private FrameworkElement AllSettings()
    {
        var panel = new StackPanel { Spacing = 8 };
        // The header search box is the one search box: its text is the filter.
        allQuery = HeaderSearch.Text;
        var onlySet = new CheckBox { Content = "Only show set", IsChecked = allOnlySet, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(onlySet, "Only the settings this file sets");
        var count = Ui.Text("", "DeckCaptionStyle", wrap: false);
        count.VerticalAlignment = VerticalAlignment.Center;
        var clear = new HyperlinkButton { Content = "Clear filter", VerticalAlignment = VerticalAlignment.Center, Visibility = Shown(allQuery != "") };
        var filters = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
        filters.Children.Add(onlySet);
        Grid.SetColumn(count, 1);
        filters.Children.Add(count);
        Grid.SetColumn(clear, 2);
        filters.Children.Add(clear);
        panel.Children.Add(filters);
        if (schema is null) panel.Children.Add(Note(schemaError ?? "The settings schema is still being read."));

        var cards = new List<(SettingsSchemaEntry Entry, Border Card)>();
        foreach (var entry in (schema ?? []).OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            var card = SettingCard(TopLevel(entry));
            cards.Add((entry, card));
            panel.Children.Add(card);
        }

        // Keys the file has that the schema doesn't know: newer than the schema, or misspelled.
        var unknown = model!.Select(p => p.Key).Where(k => !schemaByKey.ContainsKey(k)).ToList();
        var unknownHeading = Ui.Text("Not in the schema", "DeckSectionTitleStyle");
        AutomationProperties.SetHeadingLevel(unknownHeading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        unknownHeading.Margin = new Thickness(0, 16, 0, 0);
        var unknownNote = Note("These keys are in the file but not in the settings schema Claude Deck ships. They may be newer than it, or misspelled. They stay as they are unless you change them.");
        var unknownCards = new List<(string Key, Border Card)>();
        if (unknown.Count > 0)
        {
            panel.Children.Add(unknownHeading);
            panel.Children.Add(unknownNote);
            foreach (var key in unknown)
            {
                var card = SettingCard(TopLevel(new SettingsSchemaEntry(key, "other", "", [], null)));
                unknownCards.Add((key, card));
                panel.Children.Add(card);
            }
        }
        var none = Note("No settings match.");
        panel.Children.Add(none);

        void Filter()
        {
            var query = allQuery.Trim();
            clear.Visibility = Shown(allQuery != "");
            bool Matches(string key, string description) =>
                (!allOnlySet || model?.ContainsKey(key) == true) &&
                (query == "" || key.Contains(query, StringComparison.OrdinalIgnoreCase) || description.Contains(query, StringComparison.OrdinalIgnoreCase));
            var shown = 0;
            foreach (var (entry, card) in cards)
            {
                var match = Matches(entry.Key, entry.Description);
                card.Visibility = Shown(match);
                if (match) shown++;
            }
            var unknownShown = 0;
            foreach (var (key, card) in unknownCards)
            {
                var match = Matches(key, "");
                card.Visibility = Shown(match);
                if (match) unknownShown++;
            }
            unknownHeading.Visibility = unknownNote.Visibility = Shown(unknownShown > 0);
            var total = cards.Count + unknownCards.Count;
            shown += unknownShown;
            count.Text = shown == total ? $"{total:N0} settings" : $"{shown:N0} of {total:N0} settings";
            none.Visibility = Shown(shown == 0);
        }
        applyAllFilter = Filter;
        clear.Click += (_, _) =>
        {
            HeaderSearch.Text = "";
            HeaderSearch.ItemsSource = null;
            allQuery = "";
            Filter();
        };
        onlySet.Click += (_, _) =>
        {
            allOnlySet = onlySet.IsChecked == true;
            Filter();
        };
        Filter();
        return Scrolled(panel, capped: true);
    }

    // ---- Permissions -----------------------------------------------------------------------------
    private FrameworkElement PermissionsSection()
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Note("Rules use Claude Code's permission syntax: a tool name, with a pattern in parentheses when needed, like Bash(git status:*) or Read(./src/**)."));
        var modeEntry = defaultModeEntry ?? new SettingsSchemaEntry("defaultMode", "enum", "", Launch.PermissionModes.Select(m => (JsonNode?)JsonValue.Create(m)).ToList(), null, AllowCustom: true);
        panel.Children.Add(SettingCard(new Slot("permissions.defaultMode", "Default permission mode", modeEntry,
            () => (model?["permissions"] as JsonObject)?["defaultMode"], () => (original["permissions"] as JsonObject)?["defaultMode"], value => SetPermission("defaultMode", value))));
        foreach (var (name, title, note, placeholder) in PermissionLists) panel.Children.Add(RuleList(name, title, note, placeholder));
        return Scrolled(panel, capped: true);
    }

    /// <summary>One permission list: its entries, each with Remove, and a box to add one.</summary>
    private Border RuleList(string name, string title, string note, string placeholder)
    {
        var host = Card();
        void Build(bool focusAdd)
        {
            var current = (model?["permissions"] as JsonObject)?[name] as JsonArray;
            var items = current?.Select(Show).ToList() ?? [];
            var stack = new StackPanel { Spacing = 6 };
            var heading = Ui.Text(items.Count == 0 ? title : $"{title} ({items.Count})", "DeckBodyStrongStyle");
            AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            stack.Children.Add(heading);
            stack.Children.Add(Note(note));
            if (items.Count == 0) stack.Children.Add(Ui.Text("None yet.", "DeckCaptionStyle"));
            for (var i = 0; i < items.Count; i++)
            {
                var index = i;
                var row = new Grid { ColumnSpacing = 8, MinHeight = 32, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
                var text = Ui.Text(items[i], "DeckCodeStyle");
                text.IsTextSelectionEnabled = true;
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
                var remove = new Button { Content = "Remove", MinHeight = 28, Padding = new Thickness(8, 2, 8, 2) };
                AutomationProperties.SetName(remove, $"Remove {items[i]} from {title}");
                remove.Click += (_, _) =>
                {
                    var next = (JsonArray)current!.DeepClone();
                    next.RemoveAt(index);
                    SetPermission(name, next.Count == 0 ? null : next);
                    Build(false);
                };
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);
                stack.Children.Add(row);
            }

            var box = new TextBox { PlaceholderText = placeholder, FontFamily = CodeFont, IsSpellCheckEnabled = false };
            AutomationProperties.SetName(box, $"Add to {title}");
            var error = ErrorText();
            void Add(string entry)
            {
                entry = entry.Trim();
                if (entry == "")
                {
                    box.Focus(FocusState.Programmatic);
                    return;
                }
                if (items.Contains(entry))
                {
                    error.Text = "That is in this list already.";
                    error.Visibility = Visibility.Visible;
                    return;
                }
                var next = current?.DeepClone() as JsonArray ?? [];
                next.Add(entry);
                SetPermission(name, next);
                Build(true);
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                Add(box.Text);
            };
            var add = new Button { Content = "Add" };
            AutomationProperties.SetName(add, $"Add to {title}");
            add.Click += (_, _) => Add(box.Text);
            var addRow = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { MaxWidth = 520 }, new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
            addRow.Children.Add(box);
            Grid.SetColumn(add, 1);
            addRow.Children.Add(add);
            if (name == "additionalDirectories")
            {
                var browse = new Button { Content = "Browse..." };
                AutomationProperties.SetName(browse, "Browse for a folder to add");
                browse.Click += async (_, _) =>
                {
                    if (await new FolderPicker(App.WindowId).PickSingleFolderAsync() is { } picked) Add(picked.Path);
                };
                Grid.SetColumn(browse, 2);
                addRow.Children.Add(browse);
            }
            stack.Children.Add(addRow);
            stack.Children.Add(error);
            host.Child = stack;
            if (focusAdd) box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        }
        Build(false);
        return host;
    }

    // ---- Environment -----------------------------------------------------------------------------
    private FrameworkElement EnvironmentSection()
    {
        envRows = (model?["env"] as JsonObject)?.Select(p => new EnvRow { Name = p.Key, Value = Show(p.Value), Original = p.Value?.DeepClone() }).ToList() ?? [];
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Note("Environment variables Claude Code sets for every session that uses these settings. Many options without a setting of their own are turned on this way."));
        var rows = new StackPanel { Spacing = 6 };
        var problem = ErrorText();
        var billing = new InfoBar { Severity = InfoBarSeverity.Warning, IsClosable = false, IsOpen = false, Title = "Billing" };
        var add = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "", FontSize = 12 }, new TextBlock { Text = "Add variable" } } } };
        AutomationProperties.SetName(add, "Add variable");

        // What the rows say now: a name given twice blocks saving; a billing variable is a warning.
        void Check()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? twice = null;
            foreach (var row in envRows)
            {
                var name = row.Name.Trim();
                if (name != "" && !seen.Add(name)) twice ??= name;
            }
            if (twice is not null) fieldErrors["env"] = $"{twice} is listed twice. Rename or remove one of them to save.";
            else fieldErrors.Remove("env");
            problem.Text = fieldErrors.GetValueOrDefault("env") ?? "";
            problem.Visibility = Shown(problem.Text != "");
            var risky = seen.Where(n => Billing.Vars.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
            billing.Message = risky.Count == 0 ? "" :
                $"With a value, {string.Join(", ", risky)} makes Claude Code bill an Anthropic API or cloud account in place of your Claude plan. Claude Deck then starts sessions that use these settings only when Allow API billing is on in Preferences.";
            billing.IsOpen = risky.Count > 0;
        }

        void Commit()
        {
            var env = new JsonObject();
            foreach (var row in envRows)
            {
                var name = row.Name.Trim();
                if (name == "") continue;
                // A value left as it was keeps its own JSON type.
                env[name] = row.Original is not null && row.Value == Show(row.Original) ? row.Original.DeepClone() : JsonValue.Create(row.Value);
            }
            Check();
            SetValue("env", env.Count == 0 ? null : env);
        }

        void Draw(bool focusLast)
        {
            rows.Children.Clear();
            if (envRows.Count == 0)
            {
                rows.Children.Add(Ui.Text("No variables set.", "DeckCaptionStyle"));
                return;
            }
            var headings = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(280) }, new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(88) } } };
            headings.Children.Add(Ui.Text("Name", "DeckLaneHeaderStyle"));
            var valueHeading = Ui.Text("Value", "DeckLaneHeaderStyle");
            Grid.SetColumn(valueHeading, 1);
            headings.Children.Add(valueHeading);
            rows.Children.Add(headings);
            TextBox? last = null;
            for (var i = 0; i < envRows.Count; i++)
            {
                var row = envRows[i];
                var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(280) }, new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(88) } } };
                var name = new TextBox { Text = row.Name, PlaceholderText = "NAME", FontFamily = CodeFont, IsSpellCheckEnabled = false };
                AutomationProperties.SetName(name, $"Variable {i + 1} name");
                var value = new TextBox { Text = row.Value, PlaceholderText = "value", FontFamily = CodeFont, IsSpellCheckEnabled = false };
                AutomationProperties.SetName(value, $"Variable {i + 1} value");
                name.TextChanged += (_, _) =>
                {
                    if (name.Text == row.Name) return;
                    row.Name = name.Text;
                    Commit();
                };
                value.TextChanged += (_, _) =>
                {
                    if (value.Text == row.Value) return;
                    row.Value = value.Text;
                    Commit();
                };
                var remove = new Button { Content = "Remove", HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(remove, row.Name == "" ? $"Remove variable {i + 1}" : $"Remove {row.Name}");
                remove.Click += (_, _) =>
                {
                    envRows.Remove(row);
                    Commit();
                    Draw(false);
                };
                line.Children.Add(name);
                Grid.SetColumn(value, 1);
                line.Children.Add(value);
                Grid.SetColumn(remove, 2);
                line.Children.Add(remove);
                rows.Children.Add(line);
                last = name;
            }
            if (focusLast && last is not null) last.Loaded += (_, _) => last.Focus(FocusState.Programmatic);
        }

        add.Click += (_, _) =>
        {
            envRows.Add(new EnvRow());
            Draw(true);
        };
        Draw(false);
        Check();
        var card = Card(new StackPanel { Spacing = 8, Children = { rows, problem, add } });
        panel.Children.Add(card);
        panel.Children.Add(billing);
        return Scrolled(panel, capped: true);
    }

    // ---- Raw JSON --------------------------------------------------------------------------------
    private FrameworkElement RawEditor()
    {
        if (model is not null && rawError is null) rawText = Pretty(model);
        var box = new TextBox
        {
            Text = rawText, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, IsSpellCheckEnabled = false, FontFamily = CodeFont, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(box, "Settings JSON");
        var check = new InfoBar { IsClosable = false, IsOpen = true };
        AutomationProperties.SetLiveSetting(check, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var format = new Button { Content = "Format JSON" };
        ToolTipService.SetToolTip(format, "Lay the JSON out again, two spaces to a level");
        void Check()
        {
            check.Severity = rawError is null ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            check.Title = rawError is null ? "Valid JSON" : "JSON syntax error";
            check.Message = rawError ?? "";
            format.IsEnabled = rawError is null && model is not null;
        }
        format.Click += (_, _) =>
        {
            if (model is null) return;
            rawText = Pretty(model);
            box.Text = rawText;
        };
        box.TextChanged += (_, _) =>
        {
            var text = Norm(box.Text);
            if (text == rawText) return;
            rawText = text;
            if (text.Trim() == "")
            {
                model = [];
                rawError = null;
            }
            else if (TryParseObject(text, out var parsed, out var error))
            {
                model = parsed;
                rawError = null;
            }
            else
            {
                model = null;
                rawError = error;
            }
            Check();
            Changed();
        };
        Check();

        var top = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
        top.Children.Add(format);
        var note = Note("The whole file. The other sections show your edits once the JSON is valid.");
        note.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(note, 1);
        top.Children.Add(note);
        var layout = new Grid { Padding = new Thickness(24, 12, 24, 16), RowSpacing = 8, RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto }, new RowDefinition() } };
        layout.Children.Add(top);
        Grid.SetRow(check, 1);
        layout.Children.Add(check);
        Grid.SetRow(box, 2);
        layout.Children.Add(box);
        return layout;
    }

    /// <summary>A settings file that isn't valid JSON shows its settings once Raw JSON fixes it.</summary>
    private FrameworkElement BrokenNotice()
    {
        var go = new Button { Content = "Go to Raw JSON", HorizontalAlignment = HorizontalAlignment.Center };
        go.Click += (_, _) =>
        {
            section = "raw";
            ShowChrome();
            ShowBody();
        };
        return new StackPanel
        {
            Spacing = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Message("The JSON has a syntax error. Fix it in Raw JSON to see this file's settings here."), go },
        };
    }

    // ---- CLAUDE.md -------------------------------------------------------------------------------
    private FrameworkElement MemoryEditor()
    {
        var box = new TextBox
        {
            Text = memoryText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsSpellCheckEnabled = true, VerticalAlignment = VerticalAlignment.Stretch,
            FontFamily = (FontFamily)Application.Current.Resources["DeckTextFontFamily"], FontSize = 14,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(box, "CLAUDE.md");
        var counts = Ui.Text("", "DeckCaptionStyle", wrap: false);
        counts.VerticalAlignment = VerticalAlignment.Center;
        void Count()
        {
            var lines = memoryText == "" ? 0 : memoryText.Split('\n').Length;
            var words = Regex.Count(memoryText, @"\S+");
            counts.Text = $"{lines:N0} line{(lines == 1 ? "" : "s")} · {words:N0} word{(words == 1 ? "" : "s")}";
        }
        box.TextChanged += (_, _) =>
        {
            var text = Norm(box.Text);
            if (text == memoryText) return;
            memoryText = text;
            Count();
            Changed();
        };
        Count();
        var note = Note(scope == "memory-user"
            ? "Instructions Claude reads at the start of every session, in every project."
            : "Instructions Claude reads at the start of every session in this folder. Usually committed with the project.");
        note.VerticalAlignment = VerticalAlignment.Center;
        var top = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        top.Children.Add(note);
        Grid.SetColumn(counts, 1);
        top.Children.Add(counts);
        var layout = new Grid { Padding = new Thickness(24, 12, 24, 16), RowSpacing = 8, RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() } };
        layout.Children.Add(top);
        Grid.SetRow(box, 1);
        layout.Children.Add(box);
        return layout;
    }
}

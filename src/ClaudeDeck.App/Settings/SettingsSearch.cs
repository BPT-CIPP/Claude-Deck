using Microsoft.UI.Xaml.Controls;

namespace ClaudeDeck.App.SettingsViews;

/// <summary>
/// The search box in the page header: suggests settings from the schema and the pages of this
/// view. Choosing a setting, or pressing Enter with text, opens All settings filtered by it.
/// </summary>
public sealed partial class SettingsPage
{
    private const int MaxSuggestions = 10;
    private const int MaxPageSuggestions = 4;

    // The sections of a settings file that have a page of their own to go to.
    private static readonly (string Tag, string Label)[] SearchSections = [("common", "Common"), ("permissions", "Permissions"), ("env", "Environment"), ("raw", "Raw JSON")];

    // Other words that find a page of extensions.
    private static readonly Dictionary<string, string> ScopeWords = new()
    {
        [PluginsScope] = "install enable disable extension browse",
        [MarketplacesScope] = "plugins source",
    };

    /// <summary>One suggestion: a setting (Target is its key), a scope or a section (Target is its id or tag).</summary>
    private sealed record SearchHit(string Label, string Kind, string Target)
    {
        public override string ToString() => Label;
    }

    private async void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        // While All settings is open the box is its filter: typing filters at once and the text stays.
        if (section == "all" && applyAllFilter is not null)
        {
            allQuery = sender.Text;
            applyAllFilter();
            // The cards are the answer: a suggestion list would cover them, and take a second Esc.
            sender.ItemsSource = null;
            return;
        }
        var query = sender.Text.Trim();
        if (query == "")
        {
            sender.ItemsSource = null;
            return;
        }
        try
        {
            await LoadSchema();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            schemaError = $"The settings schema couldn't be read: {ex.Message}";
        }
        // Typing went on while the schema was read: a later change answers for it.
        if (sender.Text.Trim() != query) return;
        sender.ItemsSource = Suggest(query);
    }

    private List<SearchHit> Suggest(string query)
    {
        bool Has(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
        bool Starts(string text) => text.StartsWith(query, StringComparison.OrdinalIgnoreCase);

        var hits = new List<SearchHit>();
        foreach (var item in scopeItems)
            if (Has(item.Label) || (ScopeWords.TryGetValue(item.Id, out var words) && Has(words))) hits.Add(new SearchHit($"Go to {item.Label}", "scope", item.Id));
        foreach (var (tag, label) in SearchSections)
            if (Has(label)) hits.Add(new SearchHit($"Go to {label}", "section", tag));
        if (hits.Count > MaxPageSuggestions) hits.RemoveRange(MaxPageSuggestions, hits.Count - MaxPageSuggestions);

        var titles = Common.ToDictionary(c => c.Key, c => c.Name);
        var found = (schema ?? [])
            .Select(entry =>
            {
                titles.TryGetValue(entry.Key, out var title);
                var rank = Starts(entry.Key) || (title is not null && Starts(title)) ? 0
                    : Has(entry.Key) || (title is not null && Has(title)) ? 1
                    : Has(entry.Description) ? 2
                    : 3;
                return (entry.Key, Title: title, Rank: rank);
            })
            .Where(x => x.Rank < 3)
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Take(MaxSuggestions - hits.Count);
        foreach (var (key, title, _) in found)
            hits.Add(new SearchHit(title is null ? key : $"{title}  ({key})", "setting", key));
        return hits;
    }

    /// <summary>Esc clears the typed text, as in Preferences. With the suggestion list open, Esc closes the list first.</summary>
    private void OnSearchKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape || sender is not AutoSuggestBox { Text.Length: > 0 } box || box.IsSuggestionListOpen) return;
        box.Text = "";
        box.ItemsSource = null;
        if (section == "all" && applyAllFilter is not null)
        {
            allQuery = "";
            applyAllFilter();
        }
        e.Handled = true;
    }

    private async void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var hit = args.ChosenSuggestion as SearchHit;
        var text = args.QueryText.Trim();
        if (hit is null && text == "") return;
        // A setting or plain text stays in the box as the All settings filter; pages clear it.
        sender.Text = hit is null ? text : hit.Kind == "setting" ? hit.Target : "";
        sender.ItemsSource = null;
        switch (hit?.Kind)
        {
            case "scope":
                await GoToScope(hit.Target);
                break;
            case "section":
                await ShowSettingsSection(hit.Target, "");
                break;
            case "setting":
                await ShowSettingsSection("all", hit.Target);
                break;
            default:
                await ShowSettingsSection("all", text);
                break;
        }
    }

    /// <summary>
    /// Opens a section of a settings file, the user settings when another kind of scope is open.
    /// For All settings, query filters its cards.
    /// </summary>
    private async Task ShowSettingsSection(string tag, string query)
    {
        if (FileScope?.Kind != "json" || file is null)
        {
            if (!await GoToScope("user")) return;
        }
        // A file that can't be read as JSON only has its raw text to show.
        // Raw JSON is where an unreadable file gets fixed, so it opens either way.
        if (file?.Kind != "json" || (model is null && tag != "raw"))
        {
            ShowError("This settings file can't be read as JSON. Fix it in Raw JSON first.");
            return;
        }
        section = tag;
        if (tag == "all")
        {
            HeaderSearch.Text = query;
            allQuery = query;
            allOnlySet = false;
        }
        ShowChrome();
        ShowBody();
    }
}

using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class ModelsTests
{
    public ModelsTests() => Box.Use();

    private static ModelInfo M(string value, string resolvedModel, string displayName, string description) => new(value, resolvedModel, displayName, description);

    // initialize's `models` from claude.exe 2.1.284 (effort fields left out).
    private static readonly ModelInfo[] Real =
    [
        M("default", "claude-opus-5-5", "Default (recommended)", "Opus 5.5 · Best for everyday, complex tasks"),
        M("opus", "claude-opus-5-5", "Opus", "Opus 5.5 · Best for everyday, complex tasks"),
        M("claude-fable-5-1[1m]", "claude-fable-5-1", "Fable", "Fable 5.1 · Most capable for your hardest and longest-running tasks"),
        M("sonnet", "claude-sonnet-5-5", "Sonnet", "Sonnet 5.5 · Efficient for routine tasks"),
        M("haiku", "claude-haiku-4-5-20251001", "Haiku", "Haiku 4.5 · Fastest for quick answers"),
    ];

    private static JsonNode? AsJson(IEnumerable<ModelInfo> models) =>
        new JsonArray([.. models.Select(m => (JsonNode)new JsonObject { ["value"] = m.Value, ["resolvedModel"] = m.ResolvedModel, ["displayName"] = m.DisplayName, ["description"] = m.Description })]);

    private static ModelFamily Family(ModelMenu menu, string name) => menu.Families.Single(f => f.Name == name);

    private static List<string> Values(ModelFamily family) => family.Items.Select(i => i.Value).ToList();

    [Fact]
    public void The_menu_has_a_flyout_per_model_family_named_with_its_version()
    {
        var menu = Models.Menu(Real, Launch.ModelAliases);
        Assert.Equal(["Opus 5.5", "Fable 5.1", "Sonnet 5.5", "Haiku 4.5"], menu.Families.Select(f => f.Version));
        var sonnet = Family(menu, "Sonnet");
        Assert.Equal(["sonnet", "sonnet[1m]", "claude-sonnet-5-5", "claude-sonnet-5-5[1m]"], Values(sonnet));
        // The latest first, by name; then the specific versions, by model ID.
        Assert.Equal(["Sonnet 5.5", "Sonnet 5.5 · 1M context", "claude-sonnet-5-5", "claude-sonnet-5-5[1m]"], sonnet.Items.Select(i => i.Label));
        Assert.Equal([false, false, true, true], sonnet.Items.Select(i => i.Pinned));
        Assert.StartsWith("Sonnet 5.5; stays on this version", sonnet.Items[2].Hint);
        Assert.Equal(["opus", "opus[1m]", "opusplan", "claude-opus-5-5", "claude-opus-5-5[1m]"], Values(Family(menu, "Opus"))); // opusplan follows the latest too
        // Claude Code's own value for Fable is the pinned 1M one; it's listed once.
        Assert.Equal(["fable", "fable[1m]", "claude-fable-5-1", "claude-fable-5-1[1m]"], Values(Family(menu, "Fable")));
        Assert.Equal(["haiku", "claude-haiku-4-5-20251001"], Values(Family(menu, "Haiku")));
        Assert.Equal(["best"], menu.Extras.Select(x => x.Value));
        // Every alias the CLI accepts is still somewhere in the menu.
        var all = menu.Families.SelectMany(Values).Concat(menu.Extras.Select(x => x.Value)).ToList();
        foreach (var alias in Launch.ModelAliases) Assert.Contains(alias, all);
    }

    [Fact]
    public void Without_a_list_from_Claude_Code_the_families_come_from_the_aliases_without_versions()
    {
        var menu = Models.Menu([], Launch.ModelAliases);
        Assert.Equal(["Opus", "Sonnet", "Haiku", "Fable"], menu.Families.Select(f => f.Name));
        Assert.Equal(["sonnet", "sonnet[1m]"], Values(Family(menu, "Sonnet")));
        Assert.Equal(["Sonnet", "Sonnet · 1M context"], Family(menu, "Sonnet").Items.Select(i => i.Label));
        Assert.Equal(["opusplan", "best"], menu.Extras.Select(x => x.Value));
    }

    // The same Claude Code signed in with an API key (the sandbox): 1M variants listed on their own,
    // with different display names, and prices in the descriptions.
    private static readonly ModelInfo[] WithApiKey =
    [
        M("default", "claude-opus-5-5[1m]", "Default (recommended)", "Use the default model (currently Opus 5.5 (1M context)) · $4/$20 per Mtok"),
        M("opus[1m]", "claude-opus-5-5[1m]", "Opus (1M context)", "Opus 5.5 with 1M context · Best for everyday, complex tasks · $4/$20 per Mtok"),
        M("claude-fable-5-1", "claude-fable-5-1", "Fable", "Fable 5.1 · Most capable for your hardest and longest-running tasks · $10/$50 per Mtok"),
        M("sonnet", "claude-sonnet-5-5", "Sonnet", "Sonnet 5.5 · Efficient for routine tasks · $2/$10 per Mtok"),
        M("sonnet[1m]", "claude-sonnet-5-5[1m]", "Sonnet 5.5 (1M context)", "Sonnet 5.5 for long sessions · $2/$10 per Mtok"),
        M("haiku", "claude-haiku-4-5-20251001", "Haiku", "Haiku 4.5 · Fastest for quick answers · $1/$5 per Mtok"),
    ];

    [Fact]
    public void A_family_listed_more_than_once_under_other_names_is_still_one_flyout()
    {
        var menu = Models.Menu(WithApiKey, Launch.ModelAliases);
        Assert.Equal(["Opus 5.5", "Fable 5.1", "Sonnet 5.5", "Haiku 4.5"], menu.Families.Select(f => f.Version));
        Assert.Equal(["opus", "opus[1m]", "opusplan", "claude-opus-5-5", "claude-opus-5-5[1m]"], Values(Family(menu, "Opus")));
        Assert.Equal(["sonnet", "sonnet[1m]", "claude-sonnet-5-5", "claude-sonnet-5-5[1m]"], Values(Family(menu, "Sonnet")));
    }

    // A chat's initialize on a Claude plan (2.1.284, from Claude Deck's models.json): versioned display
    // names, and earlier versions still offered, listed by model ID.
    private static readonly ModelInfo[] WithOlder =
    [
        M("default", "claude-opus-5-5", "Default (recommended)", "Opus 5.5 · Best for everyday, complex tasks"),
        M("opus", "claude-opus-5-5", "Opus 5.5", "For complex work and everyday tasks"),
        M("sonnet", "claude-sonnet-5-5", "Sonnet 5.5", "Most efficient for simpler tasks"),
        M("claude-fable-5-1", "claude-fable-5-1", "Fable 5.1", "For your toughest challenges"),
        M("haiku", "claude-haiku-4-5-20251001", "Haiku 4.5", "Fastest for quick answers"),
        M("claude-sonnet-5", "claude-sonnet-5", "Sonnet 5", "Efficient for routine tasks"),
        M("claude-opus-5", "claude-opus-5", "Opus 5", "Best for everyday, complex tasks"),
        M("claude-fable-5", "claude-fable-5", "Fable 5", "Most capable for your hardest and longest-running tasks"),
        M("claude-opus-4-8", "claude-opus-4-8", "Opus 4.8", "Best for everyday, complex tasks"),
        M("claude-opus-4-7", "claude-opus-4-7", "Opus 4.7", "Best for everyday, complex tasks"),
        M("claude-opus-4-6", "claude-opus-4-6", "Opus 4.6", "Best for everyday, complex tasks"),
        M("claude-sonnet-4-6", "claude-sonnet-4-6", "Sonnet 4.6", "Efficient for routine tasks"),
    ];

    [Fact]
    public void Earlier_versions_are_specific_versions_too_named_by_model_ID_after_the_newest()
    {
        var menu = Models.Menu(WithOlder, Launch.ModelAliases);
        Assert.Equal(["Opus 5.5", "Sonnet 5.5", "Fable 5.1", "Haiku 4.5"], menu.Families.Select(f => f.Version));
        var opus = Family(menu, "Opus");
        Assert.Equal(["Opus 5.5", "Opus 5.5 · 1M context", "Opus 5.5 for planning",
            "claude-opus-5-5", "claude-opus-5-5[1m]", "claude-opus-5", "claude-opus-4-8", "claude-opus-4-7", "claude-opus-4-6"], opus.Items.Select(i => i.Label));
        Assert.Equal(["opus", "opus[1m]", "opusplan"], opus.Items.Where(i => !i.Pinned).Select(i => i.Value));
        Assert.Equal("Opus 4.8: Best for everyday, complex tasks", opus.Items.Single(i => i.Value == "claude-opus-4-8").Hint);
        Assert.Equal(["sonnet", "sonnet[1m]", "claude-sonnet-5-5", "claude-sonnet-5-5[1m]", "claude-sonnet-5", "claude-sonnet-4-6"], Values(Family(menu, "Sonnet")));
        Assert.Equal(["fable", "fable[1m]", "claude-fable-5-1", "claude-fable-5-1[1m]", "claude-fable-5"], Values(Family(menu, "Fable")));
    }

    [Fact]
    public void A_model_is_named_with_its_version_where_its_name_or_description_gives_one()
    {
        Assert.Equal("Sonnet", Models.VersionName(M("", "", "Sonnet", "Efficient for routine tasks"), "Sonnet"));
        Assert.Equal("Sonnet 5.5", Models.VersionName(M("", "", "Sonnet", "Sonnet 5.5 · Efficient"), "Sonnet"));
        Assert.Equal("Sonnet 5.5", Models.VersionName(M("", "", "Sonnet 5.5 (1M context)", ""), "Sonnet"));
        Assert.Equal("fable", Models.FamilyOf(M("claude-fable-5-1[1m]", "claude-fable-5-1", "", "")));
        Assert.Equal("opus", Models.FamilyOf(M("opus[1m]", "", "", "")));
        Assert.Null(Models.FamilyOf(M("something-else", "", "", "")));
    }

    [Fact]
    public void The_cached_list_follows_the_file_and_is_reused_while_it_is_unchanged()
    {
        var file = Path.Combine(Box.DataDir, "models.json");
        File.Delete(file);
        try
        {
            Assert.Empty(Models.LoadCached().Models);
            Assert.True(Models.Remember(AsJson(Real), "2.1.284 (Claude Code)"));
            var first = Models.LoadCached();
            Assert.Equal("2.1.284 (Claude Code)", first.ClaudeVersion);
            Assert.Same(first, Models.LoadCached()); // not read again
            Assert.True(Models.Remember(AsJson(Real), "2.1.285 (Claude Code)"));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1)); // a clock that has not ticked yet must not hide the change
            Assert.Equal("2.1.285 (Claude Code)", Models.LoadCached().ClaudeVersion);
            File.Delete(file);
            Assert.Empty(Models.LoadCached().Models);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void The_list_is_kept_with_the_Claude_Code_version_it_came_from()
    {
        var file = Path.Combine(Box.DataDir, "models.json");
        File.Delete(file);
        try
        {
            Assert.Null(Models.Load().ClaudeVersion);
            Assert.Empty(Models.Load().Models);
            Assert.True(Models.Remember(AsJson(Real), "2.1.284 (Claude Code)"));
            Assert.False(Models.Remember(AsJson(Real), "2.1.284 (Claude Code)")); // unchanged
            var saved = Models.Load();
            Assert.Equal("2.1.284 (Claude Code)", saved.ClaudeVersion);
            Assert.Equal(M("sonnet", "claude-sonnet-5-5", "Sonnet", "Sonnet 5.5 · Efficient for routine tasks"), saved.Models[3]);
            Assert.False(Models.Remember(new JsonArray(), "2.1.285")); // an empty list never replaces one
            Assert.False(Models.Remember(JsonNode.Parse("""[{"nope":1}]"""), "2.1.285"));
            // The same file shape the Node app writes, so either app reads the other's.
            var json = JsonFiles.ReadNode(file)!.AsObject();
            Assert.Equal(["claudeVersion", "models", "savedAt"], json.Select(p => p.Key));
            Assert.Equal("""{"value":"opus","resolvedModel":"claude-opus-5-5","displayName":"Opus","description":"Opus 5.5 · Best for everyday, complex tasks"}""",
                json["models"]![1]!.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Assert.True(Models.Remember(AsJson(Real), "2.1.285 (Claude Code)")); // a new Claude Code version
            Assert.Equal(4, Models.Menu().Families.Count);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Sanitize_keeps_only_what_the_menus_show_and_clips_it()
    {
        var list = Models.Sanitize(JsonNode.Parse($$"""
            [
              { "value": "opus", "resolvedModel": 5, "displayName": "", "description": null, "supportsEffort": true },
              { "value": "" }, { "value": 7 }, null, "sonnet",
              { "value": "haiku", "displayName": "{{new string('x', 80)}}" }
            ]
            """));
        Assert.Equal([M("opus", "", "opus", ""), M("haiku", "", new string('x', 59) + "…", "")], list);
        Assert.Empty(Models.Sanitize(JsonNode.Parse("""{"models":[]}""")));
    }

    [Fact]
    public void Claude_Code_is_asked_for_its_models_without_sending_a_prompt()
    {
        var projects = Path.Combine(Box.ClaudeDir, "projects");
        var before = Directory.GetFileSystemEntries(projects).Order().ToList();
        var started = 0;
        var list = Models.Probe(Box.FakeClaude, pid => started = pid);
        Assert.Equal(["default", "opus", "sonnet", "haiku"], Models.Sanitize(list).Select(m => m.Value));
        Assert.NotEqual(0, started);
        // Nothing was said to Claude, so no conversation was written.
        Assert.Equal(before, Directory.GetFileSystemEntries(projects).Order().ToList());
    }

    [Fact]
    public void A_Claude_Code_that_cannot_start_gives_no_list() =>
        Assert.Null(Models.Probe(Path.Combine(Box.Root, "missing.exe")));
}

using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class PrefsTests
{
    public PrefsTests() => Box.Use();

    private static string Refusal(JsonObject patch) => Assert.Throws<UserError>(() => Prefs.Save(patch)).Message;

    [Fact]
    public void Values_are_checked_by_type_name_and_range()
    {
        Assert.False(Prefs.Load().Flag("showToolIcons"));
        Assert.True(Prefs.Save(new() { ["showToolIcons"] = true }).Flag("showToolIcons"));
        Assert.Contains("wrong type", Refusal(new() { ["showToolIcons"] = "yes" }));
        Assert.Contains("Unknown preference", Refusal(new() { ["nope"] = 1 }));
        Prefs.Save(new() { ["showToolIcons"] = false });
    }

    [Fact]
    public void Only_known_fonts_are_accepted_and_the_code_font_is_fixed_width()
    {
        Assert.Equal("aptos", Prefs.Save(new() { ["fontText"] = "aptos", ["fontLabels"] = "segoe" }).Text("fontText"));
        Assert.Equal("segoe", Prefs.Load().Text("fontLabels"));
        Assert.Contains("must be one of", Refusal(new() { ["fontText"] = "Comic Sans MS" }));
        Assert.Equal("consolas", Prefs.Save(new() { ["fontCode"] = "consolas" }).FontCode);
        Assert.Contains("must be one of", Refusal(new() { ["fontCode"] = "aptos" }));
        Assert.All(Prefs.CodeFonts, id => Assert.Contains(id, Prefs.Fonts));
        Prefs.Save(new() { ["fontText"] = "default", ["fontLabels"] = "default", ["fontCode"] = "default" });
    }

    [Fact]
    public void Pinned_folders_are_paths_and_presets_have_a_name_and_options()
    {
        Assert.Contains("must be paths", Refusal(new() { ["favorites"] = new JsonArray(@"C:\ok", 42) }));
        Assert.Contains("name and its options", Refusal(new() { ["presets"] = new JsonArray(new JsonObject { ["name"] = "x" }) }));
        Assert.Contains("name and its options", Refusal(new() { ["presets"] = new JsonArray(new JsonObject { ["name"] = "", ["options"] = new JsonObject() }) }));
        var preset = new JsonObject { ["name"] = "Mine", ["options"] = new JsonObject { ["model"] = "opus" } };
        Prefs.Save(new() { ["favorites"] = new JsonArray(@"C:\ok"), ["presets"] = new JsonArray(preset.DeepClone()) });
        // A prefs.json edited by hand: an entry of the wrong shape is left out.
        var file = Path.Combine(Box.DataDir, "prefs.json");
        var stored = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        stored["favorites"] = new JsonArray(@"C:\ok", null, "");
        stored["presets"] = new JsonArray(preset.DeepClone(), "nope");
        File.WriteAllText(file, stored.ToJsonString());
        Assert.Equal([@"C:\ok"], Prefs.Load().Values["favorites"]!.AsArray().Select(f => f!.GetValue<string>()));
        Assert.Single(Prefs.Load().Values["presets"]!.AsArray());
        Prefs.Save(new() { ["favorites"] = new JsonArray(), ["presets"] = new JsonArray() });
    }

    [Fact]
    public void The_mascot_animates_by_default_and_can_be_held_still()
    {
        Assert.True(Prefs.Load().Flag("animateMascot"));
        Assert.False(Prefs.Save(new() { ["animateMascot"] = false }).Flag("animateMascot"));
        Assert.Contains("wrong type", Refusal(new() { ["animateMascot"] = "on" }));
        Prefs.Save(new() { ["animateMascot"] = true });
    }

    [Fact]
    public void Clearing_ended_sessions_is_on_after_14_days_within_1_to_365()
    {
        Assert.Equal((true, 14), (Prefs.Load().Flag("clearEnded"), Prefs.Load().Number("clearEndedDays")));
        Assert.Equal(30, Prefs.Save(new() { ["clearEndedDays"] = 30 }).Number("clearEndedDays"));
        Assert.Contains("whole number from 1 to 365", Refusal(new() { ["clearEndedDays"] = 0 }));
        Assert.Contains("whole number from 1 to 365", Refusal(new() { ["clearEndedDays"] = 2.5 }));
        Prefs.Save(new() { ["clearEndedDays"] = 14 });
    }
}

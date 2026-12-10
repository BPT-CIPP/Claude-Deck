using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class SettingsSchemaTests
{
    public SettingsSchemaTests() => Box.Use();

    // Shaped like SchemaStore's claude-code-settings.json: each kind of property it has, a $defs
    // section, and a few made-up ones that only reach their type through $ref, anyOf or oneOf.
    private const string Fixture = """
    {
      "$schema": "https://json-schema.org/draft-07/schema#",
      "$defs": {
        "mode": { "type": "string", "enum": ["plan", "auto"], "description": "From the definition." },
        "alias": { "$ref": "#/$defs/mode" },
        "loop": { "$ref": "#/$defs/loop" },
        "rule": { "type": "string", "minLength": 1 }
      },
      "type": "object",
      "properties": {
        "includeCoAuthoredBy": { "type": "boolean", "default": true, "description": "Add a co-author line." },
        "model": { "type": "string", "description": "The model." },
        "cleanupPeriodDays": { "type": "integer", "minimum": 0, "default": 30 },
        "feedbackSurveyRate": { "type": "number", "minimum": 0, "maximum": 1 },
        "effortLevel": { "type": "string", "enum": ["low", "medium", "high"], "default": "medium" },
        "availableModels": { "type": "array", "items": { "type": "string" } },
        "env": { "type": "object", "additionalProperties": { "type": "string" } },
        "teammateDefaultModel": { "type": ["string", "null"] },
        "theme": {
          "anyOf": [
            { "type": "string", "enum": ["auto", "dark", "light"] },
            { "type": "string", "pattern": "^custom:.+" }
          ],
          "default": "auto"
        },
        "strictPluginOnlyCustomization": { "anyOf": [{ "type": "boolean" }, { "type": "array", "items": { "type": "string" } }] },
        "forceLoginOrgUUID": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }] },
        "defaultMode": { "$ref": "#/$defs/alias", "description": "Its own words." },
        "nullableMode": { "oneOf": [{ "$ref": "#/$defs/mode" }, { "type": "null" }] },
        "rules": { "oneOf": [{ "$ref": "#/$defs/rule" }, { "type": "string", "maxLength": 9 }] },
        "pinned": { "const": 2 },
        "circular": { "$ref": "#/$defs/loop" },
        "elsewhere": { "$ref": "other.json#/x" },
        "whatever": {}
      }
    }
    """;

    private static Dictionary<string, SettingsSchemaEntry> Load()
    {
        var file = Path.Combine(Box.Root, $"schema-{Guid.NewGuid().ToString()[..8]}.json");
        File.WriteAllText(file, Fixture);
        return SettingsSchema.Load(file).ToDictionary(e => e.Key);
    }

    private static string[] Texts(SettingsSchemaEntry e) => e.Enum.Select(v => v!.GetValue<string>()).ToArray();

    [Fact]
    public void Lists_the_top_level_settings_in_the_files_order()
    {
        var file = Path.Combine(Box.Root, $"schema-{Guid.NewGuid().ToString()[..8]}.json");
        File.WriteAllText(file, Fixture);
        var keys = SettingsSchema.Load(file).Select(e => e.Key).ToList();
        Assert.Equal(18, keys.Count);
        Assert.Equal(["includeCoAuthoredBy", "model", "cleanupPeriodDays"], keys.Take(3));
        Assert.Equal("whatever", keys[^1]);
    }

    [Fact]
    public void Plain_types_with_descriptions_and_defaults()
    {
        var all = Load();
        Assert.Equal(("boolean", "Add a co-author line.", "true"), (all["includeCoAuthoredBy"].Type, all["includeCoAuthoredBy"].Description, all["includeCoAuthoredBy"].Default?.ToJsonString()));
        Assert.Equal(("string", "The model.", (JsonNode?)null), (all["model"].Type, all["model"].Description, all["model"].Default));
        Assert.Equal(("integer", 30), (all["cleanupPeriodDays"].Type, all["cleanupPeriodDays"].Default!.GetValue<int>()));
        Assert.Equal("", all["cleanupPeriodDays"].Description);
        Assert.Equal("number", all["feedbackSurveyRate"].Type);
        Assert.Equal("array", all["availableModels"].Type);
        Assert.Equal("object", all["env"].Type);
        Assert.Equal("string", all["teammateDefaultModel"].Type); // "null" only means it can be unset
        Assert.Equal("other", all["whatever"].Type);
        Assert.Empty(all["model"].Enum);
    }

    [Fact]
    public void Enums_with_their_values_including_a_free_text_alternative()
    {
        var all = Load();
        Assert.Equal("enum", all["effortLevel"].Type);
        Assert.Equal(["low", "medium", "high"], Texts(all["effortLevel"]));
        Assert.Equal("medium", all["effortLevel"].Default!.GetValue<string>());
        Assert.False(all["effortLevel"].AllowCustom);

        var theme = all["theme"];
        Assert.Equal(("enum", true, "auto"), (theme.Type, theme.AllowCustom, theme.Default!.GetValue<string>()));
        Assert.Equal(["auto", "dark", "light"], Texts(theme));

        Assert.Equal("enum", all["pinned"].Type);
        Assert.Equal(2, all["pinned"].Enum.Single()!.GetValue<int>());
    }

    [Fact]
    public void Refs_and_alternatives_are_followed_as_far_as_the_type_needs()
    {
        var all = Load();
        // Through two $refs to the definition's enum; the setting's own description wins.
        Assert.Equal(("enum", "Its own words."), (all["defaultMode"].Type, all["defaultMode"].Description));
        Assert.Equal(["plan", "auto"], Texts(all["defaultMode"]));
        // An alternative that is a $ref, beside one that is only null.
        Assert.Equal(("enum", false), (all["nullableMode"].Type, all["nullableMode"].AllowCustom));
        Assert.Equal(["plan", "auto"], Texts(all["nullableMode"]));
        // Alternatives of one type are that type; a mix is edited as JSON.
        Assert.Equal("string", all["rules"].Type);
        Assert.Equal("other", all["strictPluginOnlyCustomization"].Type);
        Assert.Equal("other", all["forceLoginOrgUUID"].Type);
        // A loop, or a reference to another file, ends without a type.
        Assert.Equal("other", all["circular"].Type);
        Assert.Equal("other", all["elsewhere"].Type);
    }

    [Fact]
    public void A_missing_or_broken_schema_is_reported()
    {
        Assert.StartsWith("The settings schema couldn't be read", Assert.Throws<UserError>(() => SettingsSchema.Load(Path.Combine(Box.Root, "no-schema.json"))).Message);
        var broken = Path.Combine(Box.Root, $"broken-{Guid.NewGuid().ToString()[..8]}.json");
        File.WriteAllText(broken, "{\"properties\": ");
        Assert.Throws<UserError>(() => SettingsSchema.Load(broken));
    }
}

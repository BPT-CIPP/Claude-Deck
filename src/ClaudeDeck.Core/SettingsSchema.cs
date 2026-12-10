using System.Text.Json.Nodes;

namespace ClaudeDeck;

/// <summary>
/// One top-level setting from the settings schema. Type is boolean, string, number, integer, enum,
/// array, object or other (several types, or nothing the editor can offer a control for; edited as
/// JSON). Enum holds the choices of an enum setting; AllowCustom is set when the schema also allows
/// a value outside them (the theme's "custom:&lt;slug&gt;"). Default is the schema's default, or null.
/// </summary>
public sealed record SettingsSchemaEntry(string Key, string Type, string Description, IReadOnlyList<JsonNode?> Enum, JsonNode? Default, bool AllowCustom = false);

/// <summary>
/// Reads Claude Code's settings schema (SchemaStore's claude-code-settings.json, which Claude Deck
/// ships as a snapshot) into the flat list the settings editor's "All settings" view shows. $ref,
/// anyOf and oneOf are followed only as far as needed to tell a setting's type and its choices.
/// </summary>
public static class SettingsSchema
{
    private static readonly string[] PlainTypes = ["boolean", "string", "number", "integer", "array", "object"];
    // A $ref that leads to another $ref is followed this many times at most, so a loop ends.
    private const int MaxRefs = 32;

    /// <summary>The top-level settings in the schema file, in the file's order.</summary>
    public static IReadOnlyList<SettingsSchemaEntry> Load(string file)
    {
        if (JsonFiles.ReadNode(file) is not JsonObject schema || schema["properties"] is not JsonObject)
            throw new UserError($"The settings schema couldn't be read: {file}");
        return Parse(schema);
    }

    /// <summary>The top-level settings in an already parsed schema, in its order.</summary>
    public static IReadOnlyList<SettingsSchemaEntry> Parse(JsonObject schema)
    {
        var properties = schema["properties"] as JsonObject ?? [];
        return properties.Select(p => Describe(p.Key, p.Value, schema)).ToList();
    }

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// The node a local "$ref" ("#/$defs/name") points to, followed until it isn't one. A reference
    /// that can't be followed leaves the node as it is.
    /// </summary>
    private static JsonObject Resolve(JsonNode? node, JsonObject root)
    {
        var current = node as JsonObject ?? [];
        for (var hops = 0; hops < MaxRefs && Str(current["$ref"]) is { } reference; hops++)
        {
            if (Pointer(reference, root) is not JsonObject target) break;
            current = target;
        }
        return current;
    }

    /// <summary>A JSON pointer inside this schema ("#/a/b"), with ~1 for "/" and ~0 for "~".</summary>
    private static JsonNode? Pointer(string reference, JsonObject root)
    {
        if (reference == "#") return root;
        if (!reference.StartsWith("#/", StringComparison.Ordinal)) return null; // another file: not followed
        JsonNode? node = root;
        foreach (var raw in reference[2..].Split('/'))
        {
            var part = Uri.UnescapeDataString(raw).Replace("~1", "/").Replace("~0", "~");
            node = node switch
            {
                JsonObject o => o[part],
                JsonArray a when int.TryParse(part, out var i) && i >= 0 && i < a.Count => a[i],
                _ => null,
            };
            if (node is null) return null;
        }
        return node;
    }

    /// <summary>The node's "type", as a list, without "null" (a setting can always be left unset).</summary>
    private static List<string> TypesOf(JsonObject node) => node["type"] switch
    {
        JsonArray list => list.Select(Str).OfType<string>().Where(t => t != "null").Distinct().ToList(),
        JsonNode one when Str(one) is { } t && t != "null" => [t],
        _ => [],
    };

    /// <summary>The fixed values a node allows: its enum, or its const.</summary>
    private static List<JsonNode?>? Choices(JsonObject node)
    {
        if (node["enum"] is JsonArray values) return values.Select(v => v?.DeepClone()).ToList();
        if (node.TryGetPropertyValue("const", out var single)) return [single?.DeepClone()];
        return null;
    }

    private static bool IsNullOnly(JsonObject node) => node["type"] is { } t && Str(t) == "null";

    /// <summary>A single plain type, or "other". Without a type, properties or items still say object or array.</summary>
    private static string PlainType(JsonObject node)
    {
        var types = TypesOf(node);
        if (types.Count == 1) return PlainTypes.Contains(types[0]) ? types[0] : "other";
        if (types.Count > 1) return "other";
        if (node["properties"] is JsonObject || node["additionalProperties"] is JsonObject) return "object";
        if (node["items"] is not null) return "array";
        return "other";
    }

    private static SettingsSchemaEntry Describe(string key, JsonNode? declared, JsonObject root)
    {
        var p = Resolve(declared, root);
        // What the setting itself says wins over what its $ref target says.
        var own = declared as JsonObject ?? [];
        var description = Str(own["description"]) ?? Str(p["description"]) ?? "";
        var fallback = (own["default"] ?? p["default"])?.DeepClone();

        if (Choices(p) is { } choices) return new SettingsSchemaEntry(key, "enum", description, choices, fallback);

        if ((p["anyOf"] ?? p["oneOf"]) is JsonArray alternatives)
        {
            // "null" alternatives only mean the setting can be unset.
            var alts = alternatives.Select(a => Resolve(a, root)).Where(a => !IsNullOnly(a)).ToList();
            var options = alts.SelectMany(a => Choices(a) ?? []).ToList();
            // Choices among strings, possibly with a free-text alternative beside them (a pattern).
            if (options.Count > 0 && alts.All(a => TypesOf(a) is ["string"] || (Choices(a) is { } c && c.All(v => Str(v) is not null))))
                return new SettingsSchemaEntry(key, "enum", description, options, fallback, AllowCustom: alts.Any(a => Choices(a) is null));
            // Alternatives that are all the same plain type are that type; a mix is edited as JSON.
            var kinds = alts.Select(a => Choices(a) is null ? PlainType(a) : "enum").Distinct().ToList();
            return new SettingsSchemaEntry(key, kinds is [var only] && only != "enum" ? only : "other", description, [], fallback);
        }

        return new SettingsSchemaEntry(key, PlainType(p), description, [], fallback);
    }
}

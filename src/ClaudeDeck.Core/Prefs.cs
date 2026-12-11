using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeDeck;

/// <summary>Claude Deck's own preferences (not Claude Code's settings), kept in prefs.json.</summary>
public sealed class Prefs
{
    public static readonly string[] Themes =
    [
        "system", "dark", "light", "claude", "midnight", "graphite", "nord", "dracula", "forest", "ocean",
        "solarized-dark", "high-contrast", "sepia", "solarized-light", "rose",
    ];

    /// <summary>Fonts that ship with Windows, so nothing is downloaded. "default" is each role's own.</summary>
    public static readonly string[] Fonts =
        ["default", "segoe", "aptos", "calibri", "verdana", "tahoma", "trebuchet", "georgia", "bahnschrift", "cascadia", "consolas", "lucida", "courier"];

    /// <summary>Fixed-width fonts only: code, diffs and the terminal line up by it. "default" is Cascadia Code.</summary>
    public static readonly string[] CodeFonts = ["default", "cascadia", "consolas", "lucida", "courier"];

    private static readonly Dictionary<string, string[]> Enums = new()
    {
        ["windowMode"] = ["single", "perSession"],
        ["runHereAs"] = ["chat", "terminal"],
        ["theme"] = Themes,
        ["fontText"] = Fonts,
        ["fontLabels"] = Fonts,
        ["fontCode"] = CodeFonts,
    };

    /// <summary>Whole numbers, each within [least, most].</summary>
    public static readonly IReadOnlyDictionary<string, (int Least, int Most)> Ranges = new Dictionary<string, (int, int)>
    {
        ["clearEndedDays"] = (1, 365),
        ["autoEndMinutes"] = (5, 7 * 24 * 60), // 5 minutes to 7 days
    };

    public static JsonObject Defaults() => new()
    {
        ["claudePath"] = "",              // empty = detect automatically
        ["windowMode"] = "single",        // one Windows Terminal window with a tab per session, or a window each
        ["windowName"] = "ClaudeDeck",
        ["wtProfile"] = "",               // Windows Terminal profile for new tabs; empty = its default
        ["defaultFolder"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ["favorites"] = new JsonArray(),  // pinned folders shown first in the launcher
        ["presets"] = new JsonArray(),    // [{ name, options }] saved launcher configurations
        ["notifyOnWaiting"] = true,
        ["notifyOnFinished"] = true,
        ["notifySound"] = false,
        ["animateMascot"] = true,         // the mascot's drops change sides while a session works, whatever Windows' animation setting
        ["theme"] = "system",
        ["fontText"] = "default",
        ["fontLabels"] = "default",
        ["fontCode"] = "default",
        ["showToolIcons"] = false,
        ["clearChatOnClear"] = true,
        ["showExternal"] = true,          // show Claude sessions running outside Claude Deck
        ["autoEnd"] = false,              // end sessions of Claude Deck's own that have sat idle for autoEndMinutes (AutoEnd)
        ["autoEndMinutes"] = 60,
        ["autoEndCompact"] = false,       // send /compact first and end the session once Claude Code is done
        ["clearEnded"] = true,            // take ended sessions off the list once they've been ended a while
        ["clearEndedDays"] = 14,
        ["stopWhenClosed"] = true,
        ["allowApiBilling"] = false,      // start sessions that would bill an API or cloud account (Billing)
        ["runHereAs"] = "chat",
    };

    public JsonObject Values { get; }

    private Prefs(JsonObject values) => Values = values;

    public string ClaudePath => Text("claudePath");
    public bool AllowApiBilling => Flag("allowApiBilling");
    public string Theme => Text("theme");
    public string FontCode => Text("fontCode");

    public string Text(string key) => Values[key]!.GetValue<string>();
    public bool Flag(string key) => Values[key]!.GetValue<bool>();
    public int Number(string key) => (int)AsNumber(Values[key]!);

    private static string FilePath() => Path.Combine(DeckPaths.DataDir(), "prefs.json");

    public static Prefs Load()
    {
        var stored = JsonFiles.ReadNode(FilePath()) as JsonObject ?? [];
        var result = Defaults();
        foreach (var (key, fallback) in Defaults())
        {
            if (!stored.TryGetPropertyValue(key, out var value) || !SameType(fallback!, value)) continue;
            if (Ranges.ContainsKey(key) && !InRange(key, value!)) continue;
            result[key] = value is JsonArray list
                ? new JsonArray(list.Where(entry => EntryOk(key, entry)).Select(entry => entry!.DeepClone()).ToArray())
                : value!.DeepClone();
        }
        return new Prefs(result);
    }

    public static Prefs Save(JsonObject patch)
    {
        var next = Load().Values;
        var defaults = Defaults();
        foreach (var (key, value) in patch)
        {
            if (!defaults.TryGetPropertyValue(key, out var fallback)) throw new UserError($"Unknown preference: {key}");
            if (!SameType(fallback!, value)) throw new UserError($"Preference {key} has the wrong type.");
            if (Enums.TryGetValue(key, out var allowed) && !allowed.Contains(value!.GetValue<string>()))
                throw new UserError($"Preference {key} must be one of: {string.Join(", ", allowed)}");
            if (Ranges.TryGetValue(key, out var range) && !InRange(key, value!))
                throw new UserError($"Preference {key} must be a whole number from {range.Least} to {range.Most}.");
            if (value is JsonArray list && !list.All(entry => EntryOk(key, entry)))
                throw new UserError(key == "favorites" ? "Pinned folders must be paths." : "Each preset needs a name and its options.");
            next[key] = value!.DeepClone();
        }
        if (string.IsNullOrWhiteSpace(next["windowName"]!.GetValue<string>())) next["windowName"] = defaults["windowName"]!.DeepClone();
        JsonFiles.WriteTextAtomic(FilePath(), next.ToJsonString(JsonFiles.Options));
        return new Prefs(next);
    }

    private static bool SameType(JsonNode fallback, JsonNode? value)
    {
        if (value is null) return false;
        var want = fallback.GetValueKind();
        var got = value.GetValueKind();
        if (want is JsonValueKind.True or JsonValueKind.False) return got is JsonValueKind.True or JsonValueKind.False;
        return want == got;
    }

    private static bool InRange(string key, JsonNode value)
    {
        var (least, most) = Ranges[key];
        var number = AsNumber(value);
        return number == Math.Floor(number) && number >= least && number <= most;
    }

    // A JsonValue holds either a parsed token or the .NET number it was made from, and converts
    // only from the first; its JSON text reads the same either way.
    private static double AsNumber(JsonNode value) => double.Parse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The shape of each list's entries: a pinned folder is a path, a preset has a name and its
    /// options. Anything else is refused on save and left out on load.
    /// </summary>
    private static bool EntryOk(string key, JsonNode? entry) => key switch
    {
        "favorites" => entry is JsonValue v && v.TryGetValue<string>(out var path) && path.Trim() != "",
        "presets" => entry is JsonObject preset
            && preset["name"] is JsonValue name && name.TryGetValue<string>(out var text) && text.Trim() != ""
            && preset["options"] is JsonObject,
        _ => true,
    };
}

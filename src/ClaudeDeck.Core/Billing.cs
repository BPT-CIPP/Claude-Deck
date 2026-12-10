using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace ClaudeDeck;

/// <summary>
/// The billing guard: Claude Deck starts only Claude Code sessions that use the person's Claude
/// plan, unless they turn on "Allow API billing" in Claude Deck Preferences.
///
/// Claude Code bills per use when it's given an API key or bearer token (ANTHROPIC_API_KEY,
/// ANTHROPIC_AUTH_TOKEN, or an apiKeyHelper command), or is switched to a cloud provider
/// (CLAUDE_CODE_USE_BEDROCK and the like). These can come from the environment, or from the env
/// block and apiKeyHelper of its settings: managed (the file, its managed-settings.d folder and the
/// registry policy), user, the project's own, and a --settings argument. Names checked against
/// claude.exe 2.1.281 (see docs/CLAUDE-CODE-INTERNALS.md). Only names are reported, never values.
/// </summary>
public static class Billing
{
    /// <summary>Variables that make Claude Code bill something other than the Claude plan.</summary>
    public static readonly string[] Vars =
    [
        "ANTHROPIC_API_KEY",
        "ANTHROPIC_AUTH_TOKEN",
        "CLAUDE_CODE_USE_BEDROCK",
        "CLAUDE_CODE_USE_VERTEX",
        "CLAUDE_CODE_USE_FOUNDRY",
        "CLAUDE_CODE_USE_ANTHROPIC_AWS",
        "CLAUDE_CODE_USE_ANTHROPIC_GOOGLE_CLOUD",
        "CLAUDE_CODE_USE_MANTLE",
        "CLAUDE_CODE_USE_GATEWAY",
    ];

    private static string ManagedSettings =>
        Path.Combine(Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files", "ClaudeCode", "managed-settings.json");

    private const string UserEnvironment = "your Windows user environment";
    private const string MachineEnvironment = "this PC's environment";

    /// <summary>Tests only: leave this PC's registry and managed settings out, so they can't trip the guard.</summary>
    private static bool SkipSystem => Environment.GetEnvironmentVariable("CLAUDE_DECK_SKIP_SYSTEM_SETTINGS") == "1";

    public sealed class Sources
    {
        /// <summary>The folder the session starts in. Without it, only what applies everywhere.</summary>
        public string? Cwd { get; init; }
        /// <summary>The Claude arguments the session gets beyond Claude Deck's own.</summary>
        public IReadOnlyList<string> Args { get; init; } = [];
        public IReadOnlyDictionary<string, string>? Env { get; init; }
        /// <summary>Windows' stored environment: where it is, then each variable's name and value.</summary>
        public Func<Dictionary<string, Dictionary<string, string>>>? Registry { get; init; }
        /// <summary>Managed settings delivered as policy: where it is, then the JSON text.</summary>
        public Func<Dictionary<string, string>>? Policy { get; init; }
        public string? ClaudeDir { get; init; }
        public string? Managed { get; init; }
    }

    private static bool IsSet(string? value)
    {
        var text = value?.Trim();
        return !string.IsNullOrEmpty(text) && text != "0" && !text.Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSet(JsonNode? value) => value switch
    {
        null => false,
        JsonValue v when v.TryGetValue<string>(out var text) => IsSet(text),
        JsonValue v when v.GetValueKind() == JsonValueKind.False => false,
        _ => true,
    };

    private static Dictionary<string, string> RegistryValues(RegistryKey hive, string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) return values;
            foreach (var name in key.GetValueNames())
                values[name] = Convert.ToString(key.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)) ?? "";
        }
        catch { /* unreadable: treated as empty */ }
        return values;
    }

    /// <summary>
    /// Windows' stored environment, which a Windows Terminal tab gets in place of Claude Deck's own.
    /// </summary>
    public static Dictionary<string, Dictionary<string, string>> ReadRegistryEnv()
    {
        if (SkipSystem) return [];
        return new()
        {
            [UserEnvironment] = RegistryValues(Registry.CurrentUser, "Environment"),
            [MachineEnvironment] = RegistryValues(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"),
        };
    }

    /// <summary>Managed settings delivered as policy: a JSON "Settings" value (code.claude.com/docs/en/managed-settings).</summary>
    public static Dictionary<string, string> ReadRegistryPolicy()
    {
        var found = new Dictionary<string, string>();
        if (SkipSystem) return found;
        var keys = new (string Where, RegistryKey Hive)[]
        {
            ("this PC's Claude Code policy", Registry.LocalMachine),
            ("your Claude Code policy", Registry.CurrentUser),
        };
        foreach (var (where, hive) in keys)
            if (RegistryValues(hive, @"SOFTWARE\Policies\ClaudeCode").TryGetValue("Settings", out var text) && text != "") found[where] = text;
        return found;
    }

    private static List<string> FindingsIn(JsonNode? settings, string where)
    {
        var found = new List<string>();
        if (settings is not JsonObject s) return found;
        if (s["env"] is JsonObject env)
            found.AddRange(Vars.Where(name => IsSet(env[name])).Select(name => $"{name} in {where}"));
        if (s["apiKeyHelper"] is JsonValue helper && helper.TryGetValue<string>(out var command) && command.Trim() != "")
            found.Add($"apiKeyHelper in {where}");
        return found;
    }

    private static List<string> SettingsFindings(string file) => FindingsIn(JsonFiles.ReadNode(file), file);

    /// <summary>The managed-settings.d folder beside managed-settings.json: every .json file in it is merged in.</summary>
    private static IEnumerable<string> DropInFindings(string managed)
    {
        var dir = Path.Combine(Path.GetDirectoryName(managed)!, "managed-settings.d");
        string[] files;
        try { files = Directory.GetFiles(dir); } catch { return []; }
        return files.Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal).SelectMany(SettingsFindings);
    }

    /// <summary>
    /// --settings &lt;file or JSON&gt; loads more settings for that one session. One that can't be
    /// read can't be checked, so it counts against the session.
    /// </summary>
    private static List<string> SettingsArgFindings(IReadOnlyList<string> args, string? cwd)
    {
        const string argument = "the --settings argument";
        var found = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            string? value;
            if (args[i] == "--settings") value = i + 1 < args.Count ? args[i + 1] : null;
            else if (args[i].StartsWith("--settings=", StringComparison.Ordinal)) value = args[i]["--settings=".Length..];
            else continue;
            var text = value?.Trim() ?? "";
            JsonNode? settings = null;
            var where = argument;
            if (text.StartsWith('{')) settings = JsonFiles.Parse(text);
            else if (text != "")
            {
                where = Path.GetFullPath(text, cwd ?? Environment.CurrentDirectory);
                settings = JsonFiles.ReadNode(where);
            }
            if (settings is not JsonObject) found.Add($"settings Claude Deck couldn't read to check in {(where == argument ? where : $"--settings {where}")}");
            else found.AddRange(FindingsIn(settings, where));
        }
        return found;
    }

    /// <summary>
    /// Everything that would make a session started in Cwd (with these extra Claude arguments) bill
    /// an API account. Without Cwd, only what applies everywhere (for the warning banner).
    /// </summary>
    public static List<string> FindApiBilling(Sources? sources = null)
    {
        sources ??= new Sources();
        var found = new List<string>();
        foreach (var name in Vars)
        {
            var value = sources.Env is { } env ? env.GetValueOrDefault(name) : Environment.GetEnvironmentVariable(name);
            if (IsSet(value)) found.Add($"{name} in Claude Deck's environment");
        }
        foreach (var (where, names) in (sources.Registry ?? ReadRegistryEnv)())
            found.AddRange(Vars.Where(name => IsSet(names.GetValueOrDefault(name))).Select(name => $"{name} in {where}"));
        foreach (var (where, text) in (sources.Policy ?? ReadRegistryPolicy)())
            found.AddRange(FindingsIn(JsonFiles.Parse(text), where)); // unreadable policy: Claude Code refuses to start on it anyway
        var managed = sources.Managed ?? (SkipSystem ? null : ManagedSettings);
        if (managed is not null)
        {
            found.AddRange(SettingsFindings(managed));
            found.AddRange(DropInFindings(managed));
        }
        found.AddRange(SettingsFindings(Path.Combine(sources.ClaudeDir ?? DeckPaths.ClaudeDir(), "settings.json")));
        if (sources.Cwd is { } cwd)
            foreach (var name in new[] { "settings.json", "settings.local.json" })
                found.AddRange(SettingsFindings(Path.Combine(cwd, ".claude", name)));
        found.AddRange(SettingsArgFindings(sources.Args, sources.Cwd));
        return found;
    }

    /// <summary>
    /// Called before starting any Claude Code session. Refuses unless API billing is allowed.
    /// </summary>
    public static void RequirePlan(string cwd, IReadOnlyList<string>? args = null)
    {
        if (Prefs.Load().AllowApiBilling) return;
        var found = FindApiBilling(new Sources { Cwd = cwd, Args = args ?? [] });
        if (found.Count == 0) return;
        throw new UserError(
            $"Claude Deck didn't start this session, because Claude Code would bill an Anthropic API or cloud account instead of your Claude plan. Found: {string.Join("; ", found)}. Remove {(found.Count == 1 ? "it" : "them")} to use your plan, or, only if you're authorized to incur those charges, turn on Allow API billing in Claude Deck Preferences.",
            403);
    }
}

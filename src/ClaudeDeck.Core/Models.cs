using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>A model as Claude Code lists it: only what the menus show.</summary>
public sealed record ModelInfo(string Value, string ResolvedModel, string DisplayName, string Description);

/// <summary>The list kept in models.json, with the Claude Code version it came from.</summary>
public sealed record SavedModels(string? ClaudeVersion, IReadOnlyList<ModelInfo> Models);

/// <summary>One choice in a model menu. Pinned: a specific version, which stays when a newer one comes out.</summary>
public sealed record ModelMenuItem(string Value, string Label, string Hint, bool Pinned = false);

/// <summary>A model family's flyout: its name ("Sonnet"), named with its version ("Sonnet 5.5") when known, and its variants.</summary>
public sealed record ModelFamily(string Name, string Version, List<ModelMenuItem> Items);

/// <summary>The model menu: a flyout per family, then the choices that belong to none.</summary>
public sealed record ModelMenu(List<ModelFamily> Families, List<ModelMenuItem> Extras);

/// <summary>
/// The models Claude Code offers, with their versions ("Sonnet 5.5"), for the model menus.
///
/// Claude Code reports them in its initialize response (`models`, see docs/CLAUDE-CODE-INTERNALS.md),
/// and it knows about a new model as soon as it's updated. The list is kept in models.json with the
/// Claude Code version it came from. When there's none for the installed version yet, Claude Code
/// is started once just to ask (no prompt is sent, so no model request is made).
/// </summary>
public static partial class Models
{
    private const int ProbeTimeoutMs = 60000;

    /// <summary>Families whose alias also has a 1M-token context variant (the claude.exe 2.1.281 alias table).</summary>
    private static readonly string[] LongContext = ["opus", "sonnet", "fable"];

    [GeneratedRegex(@"^([a-z]+)(\[1m\])?$")]
    private static partial Regex Alias();

    [GeneratedRegex("^claude-([a-z]+)-")]
    private static partial Regex ModelId();

    private static string FilePath() => Path.Combine(DeckPaths.DataDir(), "models.json");

    /// <summary>Text as the Node app's String(value || fallback) gave it: empty, null, false and 0 count as missing.</summary>
    private static string TextOr(JsonNode? node, string fallback)
    {
        if (node is not JsonValue value) return node is null ? fallback : node.ToJsonString();
        if (value.TryGetValue<string>(out var text)) return text != "" ? text : fallback;
        return value.GetValueKind() switch
        {
            JsonValueKind.False or JsonValueKind.Null => fallback,
            JsonValueKind.Number when value.ToJsonString() == "0" => fallback,
            _ => value.ToJsonString(),
        };
    }

    /// <summary>Only what the menus show, from initialize's `models` entries.</summary>
    public static List<ModelInfo> Sanitize(JsonNode? models)
    {
        var list = new List<ModelInfo>();
        if (models is not JsonArray entries) return list;
        foreach (var entry in entries)
        {
            if (entry is not JsonObject m || m["value"] is not JsonValue v || !v.TryGetValue<string>(out var value) || value == "") continue;
            var resolved = m["resolvedModel"] is JsonValue r && r.TryGetValue<string>(out var id) ? History.Clip(id, 120) : "";
            list.Add(new ModelInfo(History.Clip(value, 120), resolved, History.Clip(TextOr(m["displayName"], value), 60), History.Clip(TextOr(m["description"], ""), 200)));
        }
        return list;
    }

    /// <summary>The list in models.json; an empty one with no version when there is none.</summary>
    public static SavedModels Load()
    {
        var saved = JsonFiles.ReadNode(FilePath()) as JsonObject;
        if (saved?["models"] is not JsonArray models) return new SavedModels(null, []);
        var version = saved["claudeVersion"] is JsonValue v && v.TryGetValue<string>(out var text) && text != "" ? text : null;
        return new SavedModels(version, Sanitize(models));
    }

    private static readonly object CacheLock = new();
    private static string? cacheStamp;
    private static SavedModels? cached;

    /// <summary>
    /// <see cref="Load"/> for callers that ask often (the facts row): the list is read again only when
    /// models.json has a new size or time (or another data folder is in use), otherwise the last one is returned.
    /// </summary>
    public static SavedModels LoadCached()
    {
        var path = FilePath();
        string stamp;
        try
        {
            var info = new FileInfo(path);
            stamp = info.Exists ? $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : $"{path}|none";
        }
        catch (IOException) { stamp = $"{path}|none"; }
        lock (CacheLock)
        {
            if (cached is not null && cacheStamp == stamp) return cached;
            cached = Load();
            cacheStamp = stamp;
            return cached;
        }
    }

    /// <summary>Keeps the list a Claude Code process reported. Returns true if it changed.</summary>
    public static bool Remember(JsonNode? models, string? claudeVersion)
    {
        var list = Sanitize(models);
        if (list.Count == 0) return false;
        var version = string.IsNullOrEmpty(claudeVersion) ? null : claudeVersion;
        var before = Load();
        if (before.ClaudeVersion == version && before.Models.SequenceEqual(list)) return false;
        JsonFiles.WriteAtomic(FilePath(), new { claudeVersion = version, models = list, savedAt = Clock.Now() });
        return true;
    }

    /// <summary>
    /// The family a model belongs to ("sonnet"), from its alias or its model ID: the display names
    /// differ between sign-ins ("Sonnet", or "Sonnet 5.5 (1M context)" with an API key).
    /// </summary>
    public static string? FamilyOf(ModelInfo m)
    {
        var alias = Alias().Match(m.Value);
        if (alias.Success) return alias.Groups[1].Value;
        var id = ModelId().Match(m.ResolvedModel != "" ? m.ResolvedModel : m.Value);
        return id.Success ? id.Groups[1].Value : null;
    }

    /// <summary>"Sonnet 5.5", where the model's name or description says it; else the family's name.</summary>
    public static string VersionName(ModelInfo m, string name)
    {
        var pattern = new Regex($@"\b{Regex.Escape(name)} ([0-9]+(?:\.[0-9]+)*)\b", RegexOptions.IgnoreCase);
        var hit = pattern.Match(m.DisplayName);
        if (!hit.Success) hit = pattern.Match(m.Description);
        return hit.Success ? $"{name} {hit.Groups[1].Value}" : name;
    }

    private static string Capitalized(string word) => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..];

    private static string Without1M(string value) => value.EndsWith("[1m]", StringComparison.Ordinal) ? value[..^4] : value;

    /// <summary>
    /// The model menu: a flyout per model family, each listing its variants: first the ones that
    /// follow the newest version (the alias, its 1M variant, opusplan), then the specific versions
    /// (Pinned), named by model ID, newest first as Claude Code lists them.
    /// aliases: the aliases the CLI accepts (Launch.ModelAliases). Without a list from Claude Code,
    /// the families come from the aliases alone, without versions.
    /// </summary>
    public static ModelMenu Menu(IEnumerable<ModelInfo> models, IReadOnlyList<string> aliases)
    {
        var families = new List<ModelFamily>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        void Add(ModelFamily family, string value, string label, string hint, bool pinned = false)
        {
            if (value == "" || !used.Add(value)) return;
            family.Items.Add(new ModelMenuItem(value, label, hint, pinned));
        }
        // Group first: a family can be listed more than once (its 1M variant separately, say).
        var order = new List<string>();
        var groups = new Dictionary<string, List<ModelInfo>>(StringComparer.Ordinal);
        foreach (var m in models)
        {
            if (m.Value == "" || m.Value == "default" || FamilyOf(m) is not { } key) continue;
            if (!groups.TryGetValue(key, out var members))
            {
                groups[key] = members = [];
                order.Add(key);
            }
            members.Add(m);
        }
        foreach (var alias in order)
        {
            var list = groups[alias];
            var name = Capitalized(alias);
            // The newest one: what the alias points at, else the first listed. Older versions follow it.
            var lead = list.FirstOrDefault(m => Without1M(m.Value) == alias) ?? list[0];
            var version = new[] { lead }.Concat(list).Select(m => VersionName(m, name)).FirstOrDefault(v => v != name) ?? name;
            var family = new ModelFamily(name, version, []);
            families.Add(family);
            var leadId = lead.ResolvedModel != "" ? lead.ResolvedModel : lead.Value;
            var pinned = leadId.StartsWith("claude-", StringComparison.Ordinal) ? Without1M(leadId) : "";
            var longContext = LongContext.Contains(alias);
            if (aliases.Contains(alias)) Add(family, alias, version, $"Always the latest {name}: moves to the next version when Claude Code does ({alias})");
            if (longContext && aliases.Contains($"{alias}[1m]")) Add(family, $"{alias}[1m]", $"{version} · 1M context", $"The latest {name} with a 1M-token context window ({alias}[1m])");
            if (alias == "opus" && aliases.Contains("opusplan")) Add(family, "opusplan", $"{version} for planning", "Opus in plan mode, Sonnet otherwise (opusplan)");
            var stays = $"stays on this version when a newer {name} comes out";
            if (pinned != "") Add(family, pinned, pinned, $"{version}; {stays}", true);
            if (pinned != "" && longContext) Add(family, $"{pinned}[1m]", $"{pinned}[1m]", $"{version} with a 1M-token context window; {stays}", true);
            foreach (var m in list)
            {
                var own = VersionName(m, name);
                var hint = string.Join(": ", new[] { own != name ? own : "", m.Description }.Where(part => part != ""));
                Add(family, m.Value, m.Value, hint, m.Value.StartsWith("claude-", StringComparison.Ordinal));
            }
        }
        // Aliases Claude Code didn't list a model for (or no list yet): their own family, no version.
        foreach (var alias in aliases)
        {
            if (used.Contains(alias)) continue;
            var root = Without1M(alias);
            if (root is "best" or "opusplan") continue;
            var name = Capitalized(root);
            var family = families.FirstOrDefault(f => f.Name.ToLowerInvariant() == root);
            if (family is null)
            {
                family = new ModelFamily(name, "", []);
                families.Add(family);
            }
            var label = family.Version != "" ? family.Version : name;
            Add(family, alias, alias.EndsWith("[1m]", StringComparison.Ordinal) ? $"{label} · 1M context" : label, alias);
        }
        var extras = new List<ModelMenuItem>();
        if (!used.Contains("opusplan") && aliases.Contains("opusplan")) extras.Add(new ModelMenuItem("opusplan", "Opus plan mode", "Opus in plan mode, Sonnet otherwise (opusplan)"));
        if (aliases.Contains("best")) extras.Add(new ModelMenuItem("best", "Best available", "Claude Code's best alias"));
        return new ModelMenu(families, extras);
    }

    /// <summary>The menu from the saved list, with the aliases the CLI accepts.</summary>
    public static ModelMenu Menu() => Menu(Load().Models, Launch.ModelAliases);

    /// <summary>
    /// Starts Claude Code just to read its model list: the initialize handshake, then it's closed.
    /// No prompt is sent, and MCP servers aren't started (--strict-mcp-config with none given).
    /// Returns once that Claude Code has exited, so nothing is left running in the data folder:
    /// initialize's `models` (for Remember or Sanitize), or null when it couldn't be asked.
    /// onStart is told the process's pid, so the live view can leave it out of outside sessions
    /// (it writes a sessions/&lt;pid&gt;.json like any Claude Code process).
    /// </summary>
    public static JsonNode? Probe(string claudePath, Action<int>? onStart = null)
    {
        Process process;
        try
        {
            Billing.RequirePlan(DeckPaths.DataDir());
            var command = ClaudeLocator.StartCommand(claudePath);
            var info = new ProcessStartInfo(command[0])
            {
                WorkingDirectory = DeckPaths.DataDir(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var arg in command.Skip(1).Concat(["--strict-mcp-config", "--output-format", "stream-json", "--verbose", "--input-format", "stream-json"]))
                info.ArgumentList.Add(arg);
            info.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
            info.Environment.Remove("CLAUDECODE");
            process = Process.Start(info) ?? throw new InvalidOperationException("Claude Code did not start.");
        }
        catch
        {
            return null;
        }
        using (process)
        {
            try { onStart?.Invoke(process.Id); } catch { /* a listener that threw */ }
            // What it says on standard error isn't wanted; read so a full pipe can't stall it.
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            var answer = Task.Run(() => ReadModels(process.StandardOutput));
            try
            {
                process.StandardInput.Write("{\"type\":\"control_request\",\"request_id\":\"models\",\"request\":{\"subtype\":\"initialize\",\"hooks\":null}}\n");
                process.StandardInput.Flush();
            }
            catch { /* it's gone already */ }
            // Its answer, its exit or the time limit, whichever comes first.
            Task.WaitAny([answer, process.WaitForExitAsync()], ProbeTimeoutMs);
            try { process.StandardInput.Close(); } catch { /* gone */ }
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* gone */ }
                process.WaitForExit(5000);
            }
            try { return answer.Wait(2000) ? answer.Result : null; } catch { return null; }
        }
    }

    /// <summary>Reads its messages, one JSON object a line, up to the answer to the "models" request.</summary>
    private static JsonNode? ReadModels(StreamReader output)
    {
        try
        {
            while (output.ReadLine() is { } line)
            {
                JsonNode? message;
                try { message = JsonNode.Parse(line.Trim()); } catch (JsonException) { continue; }
                if (message is not JsonObject m || m["response"] is not JsonObject response) continue;
                if (!IsText(m["type"], "control_response") || !IsText(response["request_id"], "models")) continue;
                return (response["response"] as JsonObject)?["models"]?.DeepClone();
            }
        }
        catch { /* the pipe closed */ }
        return null;
    }

    private static bool IsText(JsonNode? node, string text) => node is JsonValue value && value.TryGetValue<string>(out var found) && found == text;
}

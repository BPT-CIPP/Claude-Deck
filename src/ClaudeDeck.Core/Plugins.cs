using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>What one run of Claude Code's CLI gave back: its exit code and everything it printed.</summary>
public sealed record ClaudeCliResult(int Code, string Stdout, string Stderr);

public sealed record InstalledPlugin(string Id, string Name, string? Marketplace, string Description, string? Category, string? Version, string? Scope, bool Enabled);

public sealed record AvailablePlugin(string Id, string Name, string? Marketplace, string Description, string? Category, long? InstallCount);

public sealed record PluginList(IReadOnlyList<InstalledPlugin> Installed, IReadOnlyList<AvailablePlugin> Available);

/// <summary>
/// How an install went. Ok: installed, in Scope. NeedsConfirmation: Claude Code wants a person to
/// see Command first; installing again with Sha256 as acceptCommand accepts exactly that command.
/// </summary>
public sealed record PluginInstall(bool Ok, string? Scope = null, bool NeedsConfirmation = false, string? Command = null, string? Sha256 = null, string? ArchiveUrl = null);

/// <summary>A marketplace: its name, the kind of source ("github", "git", "directory"), and where that is.</summary>
public sealed record PluginMarketplace(string? Name, string? Source, string? Location);

/// <summary>
/// Claude Code plugins and plugin marketplaces, through Claude Code's own CLI (`claude plugin ...`),
/// so Claude Code does the installing, the settings writes and its own safety checks. Nothing here
/// edits Claude Code's plugin files. Output shapes: docs/CLAUDE-CODE-INTERNALS.md, "Plugins".
///
/// Changes use Claude Code's defaults: installs go to user scope, and enable/disable finds the scope
/// the plugin was installed in. They apply to every Claude Code session, not just one.
/// </summary>
public sealed class Plugins
{
    // The list is ~2s to produce and rarely changes; it's refetched after any change made here.
    private const long ListTtlMs = 60 * 1000;
    // Installs and marketplace updates clone git repositories.
    private const int RunTimeoutMs = 5 * 60 * 1000;
    // Descriptions are shown in full in the menu's hover card; the official marketplace's longest is ~700.
    private const int DescriptionMax = 2000;
    // Install refusals that mean "a person has to see this command first", not a failure.
    private static readonly HashSet<string> NeedsConfirmation = ["command_source_refused", "entry_helper_unconfirmed"];

    private readonly Func<IReadOnlyList<string>, string?, ClaudeCliResult> run;
    private readonly object gate = new();
    private readonly object state = new();
    private readonly Dictionary<string, (long At, PluginList Value)> cache = [];
    // Counts changes (install, enable, ...). A list that saw one happen while it was being made
    // may be out of date, so it's returned but not kept.
    private int changes;

    /// <param name="run">Runs Claude Code with these arguments in this folder; tests pass a stub.</param>
    public Plugins(Func<IReadOnlyList<string>, string?, ClaudeCliResult>? run = null) => this.run = run ?? RunClaude;

    private static string Clip(string text, int max) => History.Clip(text, max);

    /// <summary>A JSON string's text, or null for anything else.</summary>
    internal static string? Str(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // Values go to Claude Code as arguments (no shell), but one starting with "-" would read as a flag.
    private static string Arg(string? value, string what)
    {
        var v = value?.Trim() ?? "";
        if (v == "") throw new UserError($"Enter a {what}.");
        if (v.StartsWith('-') || v.Contains('\r') || v.Contains('\n')) throw new UserError($"That isn't a valid {what}: {Clip(v, 80)}");
        return v;
    }

    // The lists print one JSON document; the other commands print one result line, possibly after
    // progress lines.
    internal static JsonNode? LastJson(string? text)
    {
        var t = (text ?? "").Trim();
        try { return JsonNode.Parse(t); } catch (JsonException) { /* not a single document */ }
        try { return JsonNode.Parse(t[(t.LastIndexOf('\n') + 1)..]); } catch (JsonException) { return null; }
    }

    private void Changed()
    {
        lock (state)
        {
            changes++;
            cache.Clear();
        }
    }

    // One Claude Code command at a time: they read and write the same settings files.
    private ClaudeCliResult Exec(IReadOnlyList<string> args, string? cwd = null)
    {
        lock (gate) return run(args, cwd);
    }

    /// <summary>
    /// The installed plugins and what the marketplaces offer, each sorted by name. Kept for a minute;
    /// refresh asks Claude Code again. cwd is the session's folder, for plugins installed in a project.
    /// </summary>
    public PluginList List(string? cwd = null, bool refresh = false)
    {
        if (cwd == "") cwd = null;
        var key = cwd ?? "";
        int changesBefore;
        lock (state)
        {
            if (!refresh && cache.TryGetValue(key, out var hit) && Clock.Now() - hit.At < ListTtlMs) return hit.Value;
            changesBefore = changes;
        }
        var r = Exec(["plugin", "list", "--available", "--json"], cwd);
        var data = LastJson(r.Stdout) as JsonObject;
        if (data?["installed"] is not JsonArray installed) throw new UserError($"Couldn't list Claude Code's plugins: {Failure(r)}", 502);
        var categories = Categories(cwd);
        string? CategoryOf(string? name, string? marketplace) => categories.GetValueOrDefault($"{name}@{marketplace}");
        var value = new PluginList(
            installed.OfType<JsonObject>().Select(p =>
            {
                var id = Str(p["id"]) ?? "";
                var parts = id.Split('@');
                var marketplace = parts.Length > 1 ? parts[1] : null;
                var installPath = Str(p["installPath"]) ?? "";
                var meta = installPath == "" ? null : JsonFiles.ReadNode(Path.Combine(installPath, ".claude-plugin", "plugin.json")) as JsonObject;
                return new InstalledPlugin(id, NonEmpty(Str(meta?["name"])) ?? parts[0], marketplace, Clip(Str(meta?["description"]) ?? "", DescriptionMax),
                    CategoryOf(parts[0], marketplace), NonEmpty(Str(p["version"])), NonEmpty(Str(p["scope"])), IsTrue(p["enabled"]));
            }).OrderBy(p => p.Name, StringComparer.CurrentCulture).ToList(),
            (data["available"] as JsonArray ?? []).OfType<JsonObject>().Where(p => NonEmpty(Str(p["pluginId"])) is not null).Select(p =>
            {
                var name = Str(p["name"]) ?? "";
                var marketplace = Str(p["marketplaceName"]);
                return new AvailablePlugin(Str(p["pluginId"])!, name, marketplace, Clip(Str(p["description"]) ?? "", DescriptionMax), CategoryOf(name, marketplace), Count(p["installCount"]));
            }).OrderBy(p => p.Name, StringComparer.CurrentCulture).ToList());
        lock (state)
        {
            if (changes == changesBefore) cache[key] = (Clock.Now(), value);
        }
        return value;
    }

    private static string? NonEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.True;

    /// <summary>A count above zero, or null.</summary>
    private static long? Count(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<long>(out var count) && count != 0 ? count : null;

    // Each plugin's category, as its marketplace defines it: `plugins[].category` in the marketplace's
    // own .claude-plugin/marketplace.json (read only). `plugin list` doesn't pass it on. Plugins
    // without one, or a marketplace that can't be read, just have no category.
    private Dictionary<string, string> Categories(string? cwd)
    {
        var found = new Dictionary<string, string>();
        var r = Exec(["plugin", "marketplace", "list", "--json"], cwd);
        foreach (var m in (LastJson(r.Stdout) as JsonArray ?? []).OfType<JsonObject>())
        {
            var market = NonEmpty(Str(m["name"]));
            var location = NonEmpty(Str(m["installLocation"]));
            if (market is null || location is null) continue;
            var catalog = JsonFiles.ReadNode(Path.Combine(location, ".claude-plugin", "marketplace.json")) as JsonObject;
            foreach (var p in (catalog?["plugins"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (Str(p["name"]) is { } name && Str(p["category"]) is { } category && category.Trim() != "")
                    found[$"{name}@{market}"] = Clip(category.Trim(), 40);
            }
        }
        return found;
    }

    /// <summary>Turns an installed plugin on or off, in the scope it was installed in.</summary>
    public void SetEnabled(string? id, bool enabled, string? cwd = null)
    {
        var r = Exec(["plugin", enabled ? "enable" : "disable", Arg(id, "plugin"), "--json"], cwd);
        Changed();
        var res = LastJson(r.Stdout) as JsonObject;
        if (Str(res?["outcome"]) != "ok")
            throw new UserError($"Couldn't {(enabled ? "turn on" : "turn off")} {id}: {NonEmpty(Str(res?["message"])) ?? Failure(r)}");
    }

    // Some marketplaces install a plugin by running a command they declare. Claude Code refuses
    // those until a person has seen the command: the refusal carries it, and installing again with
    // its sha256 (acceptCommand) accepts exactly that command and nothing else.
    public PluginInstall Install(string? id, string? acceptCommand = null, string? cwd = null)
    {
        var args = new List<string> { "plugin", "install", Arg(id, "plugin"), "--json" };
        if (!string.IsNullOrEmpty(acceptCommand)) args.AddRange(["--accept-command", Arg(acceptCommand, "command checksum")]);
        var r = Exec(args, cwd);
        Changed();
        var res = LastJson(r.Stdout) as JsonObject;
        if (Str(res?["outcome"]) == "ok") return new PluginInstall(true, NonEmpty(Str(res?["scope"])));
        if (res is not null && NeedsConfirmation.Contains(Str(res["failureCode"]) ?? "") && res["shownCommand"] is JsonObject shown && NonEmpty(Str(shown["sha256"])) is { } sha256)
        {
            var command = Str(shown["command"]) ?? shown["command"]?.ToJsonString(Compact) ?? "";
            return new PluginInstall(false, NeedsConfirmation: true, Command: command, Sha256: sha256, ArchiveUrl: NonEmpty(Str(shown["archiveUrl"])));
        }
        throw new UserError($"Couldn't install {id}: {NonEmpty(Str(res?["message"])) ?? Failure(r)}");
    }

    internal static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public IReadOnlyList<PluginMarketplace> Marketplaces()
    {
        var r = Exec(["plugin", "marketplace", "list", "--json"]);
        if (LastJson(r.Stdout) is not JsonArray list) throw new UserError($"Couldn't list plugin marketplaces: {Failure(r)}", 502);
        return list.OfType<JsonObject>().Select(m =>
            new PluginMarketplace(Str(m["name"]), Str(m["source"]), NonEmpty(Str(m["repo"])) ?? NonEmpty(Str(m["url"])) ?? NonEmpty(Str(m["path"])))).ToList();
    }

    // `marketplace add/remove/update` have no --json; the exit code says whether it worked.
    // Each returns the line Claude Code printed about what it did.
    public string AddMarketplace(string? source) =>
        MarketplaceCommand(["add", Arg(source, "marketplace (a GitHub owner/repo, a git URL, or a folder)")], "Couldn't add the marketplace");

    public string RemoveMarketplace(string? name) =>
        MarketplaceCommand(["remove", Arg(name, "marketplace name")], "Couldn't remove the marketplace");

    /// <summary>Updates one marketplace, or all of them when no name is given.</summary>
    public string UpdateMarketplaces(string? name = null) =>
        MarketplaceCommand(string.IsNullOrEmpty(name) ? ["update"] : ["update", Arg(name, "marketplace name")], "Couldn't update the marketplaces");

    private string MarketplaceCommand(string[] args, string what)
    {
        var r = Exec(["plugin", "marketplace", .. args]);
        Changed();
        if (r.Code != 0) throw new UserError($"{what}: {Failure(r)}");
        return Clip(Outcome(r.Stdout), 300);
    }

    // Claude Code prints progress ("Cloning repository…", "Refreshing marketplace cache…") and then the
    // outcome after a √ (worked) or × (failed). Only the outcome is worth showing.
    private static string Outcome(string? text)
    {
        var t = text ?? "";
        var at = Math.Max(t.LastIndexOf('√'), t.LastIndexOf('×'));
        return Plain(at >= 0 ? t[(at + 1)..] : t);
    }

    // Claude Code's progress output has spinners (the braille block), check and cross marks, and color codes.
    private static string Plain(string text)
    {
        var noColor = Regex.Replace(text, @"\u001b\[[0-9;]*[A-Za-z]", "");
        var noMarks = Regex.Replace(noColor, @"[⠀-⣿√✔✘×]", "");
        return Regex.Replace(noMarks, @"\s+", " ").Trim();
    }

    private static string Failure(ClaudeCliResult r)
    {
        var said = Outcome(r.Stderr);
        if (said == "") said = Outcome(r.Stdout);
        return Clip(said == "" ? $"Claude Code exited with code {r.Code}" : said, 400);
    }

    /// <summary>
    /// Runs Claude Code (the one Preferences names, or the one found) with these arguments and waits
    /// for it, for up to five minutes. Arguments are passed as they are, with no shell.
    /// </summary>
    public static ClaudeCliResult RunClaude(IReadOnlyList<string> args, string? cwd) => RunClaude(args, cwd, null);

    /// <param name="env">Variables to set (or, with a null value, remove) for this run; tests use it to give each its own config folder.</param>
    internal static ClaudeCliResult RunClaude(IReadOnlyList<string> args, string? cwd, IReadOnlyDictionary<string, string?>? env)
    {
        var claude = ClaudeLocator.Require(Prefs.Load());
        var command = ClaudeLocator.StartCommand(claude.Path);
        var start = new ProcessStartInfo(command[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var part in command.Skip(1).Concat(args)) start.ArgumentList.Add(part);
        start.Environment.Remove("CLAUDECODE");
        foreach (var (name, value) in env ?? new Dictionary<string, string?>())
        {
            if (value is null) start.Environment.Remove(name);
            else start.Environment[name] = value;
        }
        if (!string.IsNullOrEmpty(cwd) && Directory.Exists(cwd)) start.WorkingDirectory = cwd;
        try
        {
            using var process = Process.Start(start)!;
            process.StandardInput.Close(); // nothing is typed to these commands
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            var finished = process.WaitForExit(RunTimeoutMs);
            if (!finished)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ended just now */ }
            }
            try { Task.WaitAll([stdout, stderr], 5000); } catch (AggregateException) { /* a pipe broke: what was read is lost */ }
            var printed = stdout.IsCompletedSuccessfully ? stdout.Result : "";
            var errors = stderr.IsCompletedSuccessfully ? stderr.Result : "";
            if (!finished) return new ClaudeCliResult(1, printed, errors != "" || printed != "" ? errors : "Claude Code didn't finish within 5 minutes, so it was stopped.");
            process.WaitForExit();
            return new ClaudeCliResult(process.ExitCode, printed, errors);
        }
        catch (Win32Exception ex)
        {
            // The program couldn't be started at all.
            return new ClaudeCliResult(1, "", ex.Message);
        }
    }
}

/// <summary>How the Plugins page narrows what the marketplaces offer: by category and by words.</summary>
public static class PluginBrowse
{
    /// <summary>The categories the plugins have, each once, sorted.</summary>
    public static List<string> Categories(IEnumerable<AvailablePlugin> available) =>
        available.Select(p => p.Category).OfType<string>().Where(c => c != "").Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The plugins in the category, when one is given, whose name, marketplace, category or description holds the text.</summary>
    public static List<AvailablePlugin> Filter(IEnumerable<AvailablePlugin> available, string? category, string? query)
    {
        var text = (query ?? "").Trim();
        return available.Where(p => (string.IsNullOrEmpty(category) || string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase))
            && (text == "" || new[] { p.Name, p.Marketplace, p.Category, p.Description }.Any(f => f is not null && f.Contains(text, StringComparison.OrdinalIgnoreCase)))).ToList();
    }
}

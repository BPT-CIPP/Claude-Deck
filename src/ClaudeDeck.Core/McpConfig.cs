using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>
/// One configured MCP server: what it runs (stdio: Command and Args) or where it connects (http,
/// sse: Url), and only the names of its environment variables and headers, never their values
/// (they are often keys and tokens).
/// </summary>
public sealed record McpServerInfo(string Name, string Scope, string Type, string? Command, IReadOnlyList<string> Args, string? Url, IReadOnlyList<string> Env, IReadOnlyList<string> Headers);

/// <summary>The configured servers by scope. Folder is the project folder asked about, or null for none.</summary>
public sealed record McpServerList(string? Folder, IReadOnlyList<McpServerInfo> User, IReadOnlyList<McpServerInfo> Local, IReadOnlyList<McpServerInfo> Project);

/// <summary>
/// The Add form's fields, as the person typed them. Scope is user, local or project; Folder is
/// needed for local and project. Type is stdio, http or sse. Args is one argument per line, Env is
/// NAME=value per line, Headers is Name: value per line.
/// </summary>
public sealed class McpServerForm
{
    public string? Name { get; init; }
    public string? Scope { get; init; }
    public string? Folder { get; init; }
    public string? Type { get; init; }
    public string? Command { get; init; }
    public string? Args { get; init; }
    public string? Env { get; init; }
    public string? Url { get; init; }
    public string? Headers { get; init; }
}

/// <summary>
/// Claude Code's MCP servers, as configured (not as running). Listing reads Claude Code's own files;
/// adding and removing go through Claude Code's own commands (`claude mcp add-json`, `claude mcp
/// remove`), so Claude Code writes its files and checks what it's given. Nothing here writes Claude
/// Code's files. Layout: docs/CLAUDE-CODE-INTERNALS.md, "MCP servers, as configured".
///
///   user     ~/.claude.json  mcpServers                      every project
///   local    ~/.claude.json  projects["C:/path"].mcpServers  one project, just you
///   project  &lt;folder&gt;/.mcp.json  mcpServers                  one project, shared (it's in the repo)
///
/// Servers that plugins bring, and claude.ai connectors, aren't configured here and aren't listed.
/// </summary>
public sealed partial class McpConfig
{
    public static readonly IReadOnlyList<string> Scopes = ["user", "local", "project"];
    public static readonly IReadOnlyList<string> Types = ["stdio", "http", "sse"];

    // Claude Code's own rule ("Names can only contain letters, numbers, hyphens, and underscores"),
    // starting with a letter or digit so a name can't read as a flag.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z")]
    private static partial Regex NameRule();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex EnvKeyRule();

    [GeneratedRegex(@"^[!#$%&'*+.^_`|~0-9A-Za-z-]+\z")]
    private static partial Regex HeaderRule();

    [GeneratedRegex(@"\u001b\[[0-9;]*[A-Za-z]")]
    private static partial Regex ColorCode();

    private readonly Func<IReadOnlyList<string>, string?, ClaudeCliResult> run;
    private readonly object gate = new();

    /// <param name="run">Runs Claude Code with these arguments in this folder; tests pass a stub.</param>
    public McpConfig(Func<IReadOnlyList<string>, string?, ClaudeCliResult>? run = null) => this.run = run ?? Plugins.RunClaude;

    // ---- listing ---------------------------------------------------------------------------------

    /// <summary>JavaScript's idea of a value that counts as set: not null, false, 0 or "".</summary>
    private static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonValue v when v.GetValueKind() is JsonValueKind.False or JsonValueKind.Null => false,
        JsonValue v when v.TryGetValue<string>(out var text) => text != "",
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.GetValue<double>() != 0,
        _ => true,
    };

    /// <summary>A server as the page sees it, with only the names of its variables and headers.</summary>
    internal static McpServerInfo Describe(string name, string scope, JsonNode? server)
    {
        var c = server as JsonObject ?? [];
        var type = Plugins.Str(c["type"]) ?? (Truthy(c["url"]) ? "http" : "stdio");
        return new McpServerInfo(
            name,
            scope,
            type,
            Plugins.Str(c["command"]),
            c["args"] is JsonArray args ? args.Select(Plugins.Str).OfType<string>().ToList() : [],
            Plugins.Str(c["url"]),
            c["env"] is JsonObject env ? env.Select(e => e.Key).ToList() : [],
            c["headers"] is JsonObject headers ? headers.Select(h => h.Key).ToList() : []);
    }

    private static List<McpServerInfo> Entries(JsonNode? servers, string scope) =>
        servers is JsonObject o ? o.Select(e => Describe(e.Key, scope, e.Value)).ToList() : [];

    /// <summary>The folder as Claude Code keys a project: forward slashes, no trailing slash; compared without case.</summary>
    private static string ProjectKey(string folder) => folder.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();

    // Claude Code keys a project by its folder with forward slashes ("C:/Users/x/app").
    private static JsonObject? ProjectEntry(JsonNode? projects, string folder)
    {
        if (projects is not JsonObject all) return null;
        var want = ProjectKey(folder);
        foreach (var (key, value) in all)
            if (ProjectKey(key) == want) return value as JsonObject;
        return null;
    }

    private static string? FolderOrNull(string? folder)
    {
        var text = folder?.Trim() ?? "";
        if (text == "") return null;
        if (!SettingsFiles.IsAbsolute(text)) throw new UserError(@"Enter a full folder path, like C:\Projects\app.");
        var full = SettingsFiles.FullFolder(text);
        if (!Directory.Exists(full)) throw new UserError($"Folder not found: {full}", 404);
        return full;
    }

    /// <summary>The configured servers: user ones always, and with a folder its local and project ones.</summary>
    public static McpServerList List(string? folder = null)
    {
        var dir = FolderOrNull(folder);
        var global = JsonFiles.ReadNode(DeckPaths.GlobalConfigFile()) as JsonObject ?? [];
        var user = Entries(global["mcpServers"], "user");
        if (dir is null) return new McpServerList(null, user, [], []);
        var local = Entries(ProjectEntry(global["projects"], dir)?["mcpServers"], "local");
        var shared = JsonFiles.ReadNode(Path.Combine(dir, ".mcp.json")) as JsonObject ?? [];
        return new McpServerList(dir, user, local, Entries(shared["mcpServers"], "project"));
    }

    // ---- adding and removing ---------------------------------------------------------------------

    private static List<string> Lines(string? value) =>
        (value ?? "").Split('\n').Select(line => line.TrimEnd('\r').Trim()).Where(line => line != "").ToList();

    /// <summary>
    /// The JSON Claude Code's add-json takes, from the Add form's fields. Checks what it can here so
    /// the message is plain; Claude Code checks the rest.
    /// </summary>
    public static JsonObject ServerJson(McpServerForm form)
    {
        var type = form.Type is { } t && Types.Contains(t) ? t : null;
        if (type is null) throw new UserError("Choose how the server runs: a command (stdio), HTTP or SSE.");
        if (type == "stdio")
        {
            var command = form.Command?.Trim() ?? "";
            if (command == "" || command.Contains('\r') || command.Contains('\n')) throw new UserError("Enter the command that starts the server, for example npx or node.");
            var env = new JsonObject();
            foreach (var line in Lines(form.Env))
            {
                var at = line.IndexOf('=');
                var key = at > 0 ? line[..at].Trim() : "";
                if (!EnvKeyRule().IsMatch(key)) throw new UserError($"Environment variables are NAME=value, one per line: {History.Clip(line, 60)}");
                env[key] = line[(at + 1)..];
            }
            var stdio = new JsonObject { ["type"] = type, ["command"] = command, ["args"] = new JsonArray(Lines(form.Args).Select(a => (JsonNode?)a).ToArray()) };
            if (env.Count > 0) stdio["env"] = env;
            return stdio;
        }
        var url = form.Url?.Trim() ?? "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
            throw new UserError("Enter the server's URL, starting with https:// (or http:// for one on this PC).");
        var headers = new JsonObject();
        foreach (var line in Lines(form.Headers))
        {
            var at = line.IndexOf(':');
            var key = at > 0 ? line[..at].Trim() : "";
            if (!HeaderRule().IsMatch(key)) throw new UserError($"Headers are Name: value, one per line: {History.Clip(line, 60)}");
            headers[key] = line[(at + 1)..].Trim();
        }
        var remote = new JsonObject { ["type"] = type, ["url"] = url };
        if (headers.Count > 0) remote["headers"] = headers;
        return remote;
    }

    private static string? Check(string name, string? scope, string? folder)
    {
        if (!NameRule().IsMatch(name)) throw new UserError("A server name is letters, numbers, hyphens and underscores (starting with a letter or number).");
        if (scope is null || !Scopes.Contains(scope)) throw new UserError("Choose where the server goes: every project (user), this project shared, or this project just for you.");
        var dir = FolderOrNull(folder);
        if (scope != "user" && dir is null) throw new UserError("Choose the project folder first.");
        return dir;
    }

    // Claude Code prints one line saying what it did, or why not.
    private static string Said(ClaudeCliResult r)
    {
        var text = r.Stderr != "" ? r.Stderr : r.Stdout;
        var first = ColorCode().Replace(text, "").Trim().Split('\n')[0].TrimEnd('\r');
        return History.Clip(first != "" ? first : $"Claude Code exited with code {r.Code}", 300);
    }

    // One Claude Code command at a time: they read and write the same files.
    private ClaudeCliResult Exec(IReadOnlyList<string> args, string? cwd)
    {
        lock (gate) return run(args, cwd);
    }

    /// <summary>
    /// Adds the server through `claude mcp add-json`, run in the project folder for a project's
    /// servers. Returns the line Claude Code printed; List shows the result.
    /// </summary>
    public string Add(McpServerForm form)
    {
        var name = form.Name?.Trim() ?? "";
        var dir = Check(name, form.Scope, form.Folder);
        var json = ServerJson(form).ToJsonString(Plugins.Compact);
        var r = Exec(["mcp", "add-json", "--scope", form.Scope!, name, json], dir);
        if (r.Code != 0) throw new UserError($"Couldn't add {name}: {Said(r)}");
        return Said(r);
    }

    /// <summary>Removes the server from that scope through `claude mcp remove`. Returns the line Claude Code printed.</summary>
    public string Remove(McpServerForm form)
    {
        var name = form.Name?.Trim() ?? "";
        var dir = Check(name, form.Scope, form.Folder);
        var r = Exec(["mcp", "remove", "--scope", form.Scope!, name], dir);
        if (r.Code != 0) throw new UserError($"Couldn't remove {name}: {Said(r)}");
        return Said(r);
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>What a session is started with. Stored with the session so it can be resumed the same way.</summary>
public sealed record LaunchOptions
{
    public string Mode { get; init; } = "new";
    public string Cwd { get; init; } = "";
    public string Name { get; init; } = "";
    public string Model { get; init; } = "";
    public string Effort { get; init; } = "";
    public string PermissionMode { get; init; } = "";
    public List<string> AddDirs { get; init; } = [];
    /// <summary>"" for none, "*" for a worktree Claude Code names, otherwise the worktree's name.</summary>
    [JsonConverter(typeof(WorktreeConverter))]
    public string Worktree { get; init; } = "";
    public string Prompt { get; init; } = "";
    public string ExtraArgs { get; init; } = "";
    public string ResumeId { get; init; } = "";
    public bool Fork { get; init; }
    public string Color { get; init; } = "slate";
}

/// <summary>The data files hold worktree as false, true or a name.</summary>
internal sealed class WorktreeConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.True => "*",
        JsonTokenType.String => reader.GetString()!.Trim() is { Length: > 0 } name ? name : "",
        _ => "",
    };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        if (value == "") writer.WriteBooleanValue(false);
        else if (value == "*") writer.WriteBooleanValue(true);
        else writer.WriteStringValue(value);
    }
}

/// <summary>Builds Claude Code command lines.</summary>
public static partial class Launch
{
    // Values accepted by the installed CLI (from `claude --help`, v2.1.280).
    public static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];
    public static readonly string[] PermissionModes = ["acceptEdits", "auto", "bypassPermissions", "manual", "dontAsk", "plan"];
    public static readonly string[] Modes = ["new", "resume", "continue"];
    public static readonly string[] Colors = ["slate", "cyan", "amber", "sage", "rose", "violet", "sand"];
    // Model aliases the CLI accepts (from the claude.exe 2.1.281 alias table). Full model IDs work too.
    public static readonly string[] ModelAliases = ["opus", "sonnet", "haiku", "fable", "best", "opus[1m]", "sonnet[1m]", "fable[1m]", "opusplan"];

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase)]
    public static partial Regex Uuid();

    private static string Clean(string? value, int max = 500)
    {
        var text = (value ?? "").Trim();
        return text.Length > max ? text[..max] : text;
    }

    /// <summary>Normalizes and validates launch options coming from the window.</summary>
    public static LaunchOptions Normalize(LaunchOptions? raw)
    {
        var o = raw ?? new LaunchOptions();
        var mode = Modes.Contains(o.Mode) ? o.Mode : "new";
        var prompt = o.Prompt ?? "";
        var result = new LaunchOptions
        {
            Mode = mode,
            Cwd = Clean(o.Cwd, 1000),
            Name = Clean(o.Name, 120),
            Model = Clean(o.Model, 120),
            Effort = Efforts.Contains(o.Effort) ? o.Effort : "",
            PermissionMode = PermissionModes.Contains(o.PermissionMode) ? o.PermissionMode : "",
            AddDirs = (o.AddDirs ?? []).Select(d => Clean(d, 1000)).Where(d => d != "").ToList(),
            Worktree = mode != "new" ? "" : o.Worktree == "*" ? "*" : Clean(o.Worktree, 100),
            Prompt = (prompt.Length > 20000 ? prompt[..20000] : prompt).Trim(),
            ExtraArgs = Clean(o.ExtraArgs, 2000),
            ResumeId = Clean(o.ResumeId, 64),
            Fork = o.Fork,
            Color = Colors.Contains(o.Color) ? o.Color : "slate",
        };
        if (result.Model.Any(char.IsWhiteSpace)) throw new UserError("Model names cannot contain spaces.");
        if (mode == "resume" && !Uuid().IsMatch(result.ResumeId)) throw new UserError("Resume needs a valid session ID.");
        return result;
    }

    /// <summary>The full argument list, plus the subset reused when a finished session is resumed.</summary>
    public static (List<string> Args, List<string> BaseArgs) BuildArgs(LaunchOptions o, string? sessionId)
    {
        var baseArgs = new List<string>();
        if (o.Model != "") baseArgs.AddRange(["--model", o.Model]);
        if (o.Effort != "") baseArgs.AddRange(["--effort", o.Effort]);
        if (o.PermissionMode != "") baseArgs.AddRange(["--permission-mode", o.PermissionMode]);
        if (o.Name != "") baseArgs.AddRange(["--name", o.Name]);
        if (o.ExtraArgs != "") baseArgs.AddRange(ClaudeDeck.Args.Parse(o.ExtraArgs));
        // --add-dir is variadic, so it must be followed by another option (never a bare prompt).
        if (o.AddDirs.Count > 0) baseArgs.AddRange(["--add-dir", .. o.AddDirs]);

        var args = new List<string>(baseArgs);
        if (o.Mode == "resume")
        {
            args.AddRange(["--resume", o.ResumeId]);
            if (o.Fork) args.Add("--fork-session");
        }
        else if (o.Mode == "continue")
        {
            args.Add("--continue");
        }
        else
        {
            args.AddRange(["--session-id", sessionId!]);
            if (o.Worktree != "")
            {
                args.Add("--worktree");
                if (o.Worktree != "*") args.Add(o.Worktree);
            }
        }
        if (o.Prompt != "") args.AddRange(["--", o.Prompt]);
        return (args, baseArgs);
    }

    /// <summary>How the command looks if typed by hand; shown in the launcher as a preview.</summary>
    public static string DisplayCommand(IEnumerable<string> args) =>
        string.Join(' ', new[] { "claude" }.Concat(args).Select(a =>
            a == "" || a.Any(c => char.IsWhiteSpace(c) || "\"&|<>^;".Contains(c)) ? $"\"{a.Replace("\"", "\\\"")}\"" : a));

    public static void RequireFolder(string cwd)
    {
        if (string.IsNullOrEmpty(cwd) || !Path.IsPathFullyQualified(cwd)) throw new UserError("Choose a full folder path to start in.");
        if (File.Exists(cwd)) throw new UserError($"Not a folder: {cwd}");
        if (!Directory.Exists(cwd)) throw new UserError($"Folder not found: {cwd}");
    }

    /// <summary>
    /// Everything that must hold before a session starts: Claude Code found, the folder there, and
    /// the plan (not an API account) paying for it. Run before ending anything a new session replaces.
    /// </summary>
    public static (LaunchOptions Options, ClaudeProgram Claude) Preflight(LaunchOptions? raw)
    {
        var o = Normalize(raw);
        var claude = ClaudeLocator.Require(Prefs.Load());
        RequireFolder(o.Cwd);
        Billing.RequirePlan(o.Cwd, ClaudeDeck.Args.Parse(o.ExtraArgs));
        return (o, claude);
    }
}

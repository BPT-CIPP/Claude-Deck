namespace ClaudeDeck;

/// <summary>
/// Where things live. Methods (not constants) so tests can point them elsewhere through the
/// environment.
/// </summary>
public static class DeckPaths
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string? Env(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>Claude Code's own config directory. CLAUDE_CONFIG_DIR is honored as Claude Code honors it.</summary>
    public static string ClaudeDir() => Env("CLAUDE_CONFIG_DIR") ?? Path.Combine(Home, ".claude");

    /// <summary>
    /// Claude Code's own state file (sign-in, per-project state, the /config global options): beside
    /// ~/.claude, or inside CLAUDE_CONFIG_DIR when that's set (seen with 2.1.301). Read only.
    /// </summary>
    public static string GlobalConfigFile() =>
        Env("CLAUDE_CONFIG_DIR") is { } dir ? Path.Combine(dir, ".claude.json") : Path.Combine(Home, ".claude.json");

    public static string ProjectsDir() => Path.Combine(ClaudeDir(), "projects");

    /// <summary>Claude Code writes one &lt;pid&gt;.json here per running process, with live status.</summary>
    public static string SessionsDir() => Path.Combine(ClaudeDir(), "sessions");

    /// <summary>Claude Deck's own state: prefs, session lists, history cache, settings backups.</summary>
    public static string DataDir() =>
        Env("CLAUDE_DECK_DATA")
        ?? Path.Combine(Env("LOCALAPPDATA") ?? Path.Combine(Home, "AppData", "Local"), "ClaudeDeck");

    public static string LogsDir() => Path.Combine(DataDir(), "logs");

    /// <summary>Files dropped on a session's terminal are copied here, one folder per session.</summary>
    public static string AttachmentsDir() => Path.Combine(DataDir(), "attachments");
}

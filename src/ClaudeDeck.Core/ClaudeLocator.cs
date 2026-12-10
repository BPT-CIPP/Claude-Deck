namespace ClaudeDeck;

public sealed record ClaudeProgram(string Path, string Source);

/// <summary>
/// Finds the Claude Code executable. The npm shim (claude.cmd) wraps a native claude.exe, and
/// starting that directly gives Claude Deck Claude's real process id.
/// </summary>
public static class ClaudeLocator
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string[] NpmPackageTargets(string shimDir)
    {
        var package = Path.Combine(shimDir, "node_modules", "@anthropic-ai", "claude-code");
        return [Path.Combine(package, "bin", "claude.exe"), Path.Combine(package, "cli.js")];
    }

    /// <summary>A shim (claude.cmd, claude.bat) needs a shell to start; the program it wraps starts directly.</summary>
    private static bool IsShim(string file) => Path.GetExtension(file).ToLowerInvariant() is ".cmd" or ".bat";

    /// <summary>A script (the test stand-in, or an npm install's cli.js) runs under Node.</summary>
    public static bool IsScript(string file) => Path.GetExtension(file).ToLowerInvariant() is ".js" or ".cjs" or ".mjs";

    /// <summary>Every "claude" on PATH, in PATH order, as where.exe lists them.</summary>
    private static IEnumerable<string> OnPath(string name)
    {
        var extensions = new[] { ".exe", ".cmd", ".bat" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var extension in extensions)
            {
                string candidate;
                try { candidate = Path.Combine(dir, name + extension); } catch { continue; }
                if (File.Exists(candidate)) yield return candidate;
            }
        }
    }

    private static List<ClaudeProgram> Candidates(string? preferred)
    {
        var list = new List<ClaudeProgram>();
        if (!string.IsNullOrEmpty(preferred) && IsShim(preferred))
            list.AddRange(NpmPackageTargets(Path.GetDirectoryName(preferred)!).Select(target => new ClaudeProgram(target, "preferences")));
        else if (!string.IsNullOrEmpty(preferred))
            list.Add(new ClaudeProgram(preferred, "preferences"));
        // The path set in Preferences is used without looking anything up.
        if (list.Any(c => File.Exists(c.Path))) return list;

        foreach (var hit in OnPath("claude"))
        {
            if (!IsShim(hit)) list.Add(new ClaudeProgram(hit, "PATH"));
            else list.AddRange(NpmPackageTargets(Path.GetDirectoryName(hit)!).Select(target => new ClaudeProgram(target, "npm global install")));
        }
        list.Add(new ClaudeProgram(Path.Combine(Home, ".local", "bin", "claude.exe"), "native installer"));
        // The other usual install places, for a Claude Code installed after Claude Deck started: its
        // PATH is the one it started with, so a newly added folder is missing from it.
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.Combine(Home, "AppData", "Local");
        var roaming = Environment.GetEnvironmentVariable("APPDATA") ?? Path.Combine(Home, "AppData", "Roaming");
        list.Add(new ClaudeProgram(Path.Combine(local, "Microsoft", "WinGet", "Links", "claude.exe"), "winget"));
        list.AddRange(NpmPackageTargets(Path.Combine(roaming, "npm")).Select(target => new ClaudeProgram(target, "npm global install")));
        return list;
    }

    public static ClaudeProgram? Locate(string? preferred) =>
        Candidates(preferred).FirstOrDefault(c => File.Exists(c.Path) && !IsShim(c.Path));

    public static ClaudeProgram Require(Prefs prefs) =>
        Locate(prefs.ClaudePath) ?? throw new UserError("Claude Code was not found. Set its path under Claude Deck Preferences.");

    /// <summary>The program and leading arguments that start Claude Code: a script runs under Node.</summary>
    public static List<string> StartCommand(string claudePath)
    {
        if (!IsScript(claudePath)) return [claudePath];
        var node = OnPath("node").FirstOrDefault(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            ?? throw new UserError($"{claudePath} is a script, and Node.js (which runs it) was not found on PATH.");
        return [node, claudePath];
    }
}

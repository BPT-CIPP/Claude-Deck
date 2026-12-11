using System.Text.Json.Nodes;
using ClaudeDeck;

// Every test shares one sandbox through the process environment, so they run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ClaudeDeck.Tests;

/// <summary>
/// Points Claude Deck at throwaway folders so tests never touch the real ~/.claude or app data.
/// </summary>
public static class Box
{
    public static readonly string Root = Directory.CreateTempSubdirectory("claude-deck-test-").FullName;
    public static readonly string ClaudeDir = Path.Combine(Root, "claude");
    public static readonly string DataDir = Path.Combine(Root, "data");

    /// <summary>The stand-in for claude.exe (a Node script that makes no network calls).</summary>
    public static readonly string FakeClaude = Path.Combine(RepoRoot(), "test", "fixtures", "fake-claude.js");
    public static readonly string RedrawClaude = Path.Combine(RepoRoot(), "test", "fixtures", "redraw-claude.js");

    static Box()
    {
        Directory.CreateDirectory(Path.Combine(ClaudeDir, "projects"));
        Directory.CreateDirectory(Path.Combine(ClaudeDir, "sessions"));
        Directory.CreateDirectory(DataDir);
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", ClaudeDir);
        Environment.SetEnvironmentVariable("CLAUDE_DECK_DATA", DataDir);
        // Tests never reach Anthropic; an API key on the developer's PC shouldn't trip the billing
        // guard, whether it's in this process's environment, Windows' stored one or managed settings.
        foreach (var name in Billing.Vars) Environment.SetEnvironmentVariable(name, null);
        Environment.SetEnvironmentVariable("CLAUDE_DECK_SKIP_SYSTEM_SETTINGS", "1");
        Environment.SetEnvironmentVariable("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", "1");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* a file still open */ }
        };
    }

    /// <summary>Touch this first in a test class, so the sandbox is in place.</summary>
    public static void Use() { }

    public static Prefs SavePrefs(JsonObject patch) => Prefs.Save(patch);

    public static string Folder(string name)
    {
        var dir = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.Combine(dir, ".claude"));
        return dir;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "ClaudeDeck.sln"))) return dir.FullName;
        throw new InvalidOperationException("ClaudeDeck.sln was not found above the test folder.");
    }

    public static async Task Until(Func<bool> condition, int ms, string what)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        Assert.Fail($"timed out waiting for {what}");
    }
}

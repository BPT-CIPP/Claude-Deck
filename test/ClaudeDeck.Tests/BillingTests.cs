using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class BillingTests
{
    private static readonly string Project = Box.Folder("project");
    // A second folder, with nothing in its own settings.
    private static readonly string Other = Box.Folder("other");
    private static readonly string Managed = Path.Combine(Box.Root, "managed-settings.json");
    private static readonly Dictionary<string, string> NoEnv = [];

    private static List<string> Find(string? cwd = null, string[]? args = null, Dictionary<string, string>? env = null,
        Dictionary<string, Dictionary<string, string>>? registry = null, Dictionary<string, string>? policy = null) =>
        Billing.FindApiBilling(new Billing.Sources
        {
            Cwd = cwd, Args = args ?? [], Env = env ?? NoEnv, Managed = Managed,
            Registry = () => registry ?? [], Policy = () => policy ?? [],
        });

    [Fact]
    public void Nothing_set_up_finds_nothing() => Assert.Empty(Find(Project));

    [Fact]
    public void Finds_keys_and_cloud_providers_in_the_environment_by_name_only()
    {
        var found = Find(env: new()
        {
            ["ANTHROPIC_API_KEY"] = "sk-ant-secret-value", ["CLAUDE_CODE_USE_BEDROCK"] = "1", ["CLAUDE_CODE_USE_VERTEX"] = "0",
            ["CLAUDE_CODE_USE_POWERSHELL_TOOL"] = "1", ["CLAUDE_CODE_OAUTH_TOKEN"] = "plan-token",
        });
        Assert.Equal(["ANTHROPIC_API_KEY in Claude Deck's environment", "CLAUDE_CODE_USE_BEDROCK in Claude Deck's environment"], found);
        Assert.DoesNotContain("secret", string.Join(' ', found));
    }

    [Fact]
    public void Reads_the_names_in_Windows_stored_environment()
    {
        // The one test that reads this PC's registry (names only; nothing is checked against them).
        Environment.SetEnvironmentVariable("CLAUDE_DECK_SKIP_SYSTEM_SETTINGS", null);
        Dictionary<string, Dictionary<string, string>> env;
        try { env = Billing.ReadRegistryEnv(); } finally { Environment.SetEnvironmentVariable("CLAUDE_DECK_SKIP_SYSTEM_SETTINGS", "1"); }
        // Every Windows account has TEMP in its user environment, and every PC has Path in its own.
        Assert.Contains("TEMP", env["your Windows user environment"].Keys, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("PATH", env["this PC's environment"].Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Finds_them_in_Windows_stored_environment_too()
    {
        var found = Find(registry: new() { ["your Windows user environment"] = new(StringComparer.OrdinalIgnoreCase) { ["ANTHROPIC_AUTH_TOKEN"] = "x" } });
        Assert.Equal(["ANTHROPIC_AUTH_TOKEN in your Windows user environment"], found);
    }

    [Fact]
    public void Finds_them_in_managed_user_and_project_settings()
    {
        var user = Path.Combine(Box.ClaudeDir, "settings.json");
        var local = Path.Combine(Project, ".claude", "settings.local.json");
        File.WriteAllText(Managed, """{"env":{"CLAUDE_CODE_USE_FOUNDRY":"1"}}""");
        File.WriteAllText(user, """{"apiKeyHelper":"get-key.cmd","env":{"SOMETHING_ELSE":"1"}}""");
        File.WriteAllText(local, """{"env":{"ANTHROPIC_API_KEY":"sk-ant-x"}}""");
        try
        {
            Assert.Equal([$"CLAUDE_CODE_USE_FOUNDRY in {Managed}", $"apiKeyHelper in {user}", $"ANTHROPIC_API_KEY in {local}"], Find(Project));
            Assert.Equal(2, Find().Count); // without a folder, only what applies everywhere
        }
        finally
        {
            File.Delete(Managed);
            File.Delete(user);
            File.Delete(local);
        }
    }

    [Fact]
    public void Finds_them_in_managed_drop_ins_and_the_registry_policy()
    {
        var dropIns = Path.Combine(Box.Root, "managed-settings.d");
        Directory.CreateDirectory(dropIns);
        File.WriteAllText(Path.Combine(dropIns, "20-keys.json"), """{"apiKeyHelper":"get-key.cmd"}""");
        File.WriteAllText(Path.Combine(dropIns, "notes.txt"), """{"apiKeyHelper":"ignored"}""");
        try
        {
            var found = Find(policy: new()
            {
                ["this PC's Claude Code policy"] = """{"env":{"CLAUDE_CODE_USE_VERTEX":"1"}}""",
                ["your Claude Code policy"] = "not json",
            });
            Assert.Equal(["CLAUDE_CODE_USE_VERTEX in this PC's Claude Code policy", $"apiKeyHelper in {Path.Combine(dropIns, "20-keys.json")}"], found);
        }
        finally
        {
            Directory.Delete(dropIns, recursive: true);
        }
    }

    [Fact]
    public void Checks_a_settings_argument_and_refuses_one_it_cannot_read()
    {
        var file = Path.Combine(Other, "extra.json");
        File.WriteAllText(file, """{"env":{"ANTHROPIC_API_KEY":"sk-ant-x"}}""");
        try
        {
            Assert.Equal([$"ANTHROPIC_API_KEY in {file}"], Find(Other, ["--settings", "extra.json"])); // relative to the folder
            Assert.Equal(["apiKeyHelper in the --settings argument"], Find(args: ["--settings={\"apiKeyHelper\":\"k.cmd\"}"]));
            Assert.Empty(Find(args: ["--settings", "{\"permissions\":{}}"])); // settings without billing are fine
            Assert.Single(Find(Other, ["--settings", "missing.json"])); // unreadable counts against it
            Assert.Single(Find(args: ["--settings"])); // nothing after it counts against it
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Starting_and_resuming_a_terminal_both_run_the_guard()
    {
        Box.SavePrefs(new JsonObject { ["claudePath"] = Box.FakeClaude });
        var terms = new TerminalManager(Path.Combine(Box.Root, "terminals-guard.json"));
        static bool Refused(UserError e) => e.Status == 403 && e.Message.Contains("Claude Deck didn't start this session");
        var key = Path.Combine(Other, "k.json");
        var local = Path.Combine(Other, ".claude", "settings.local.json");
        try
        {
            // Extra arguments included, refused before anything starts.
            File.WriteAllText(key, """{"apiKeyHelper":"k.cmd"}""");
            Assert.True(Refused(Assert.Throws<UserError>(() => terms.Create(new() { Cwd = Other, ExtraArgs = "--settings k.json" }))));
            Assert.Empty(terms.List());
            File.Delete(key);
            // Resuming one that was fine when it started, after a key was added.
            var term = terms.Create(new() { Cwd = Other });
            await terms.End(term.Id);
            File.WriteAllText(local, """{"env":{"ANTHROPIC_API_KEY":"x"}}""");
            var refusal = Assert.Throws<UserError>(() => terms.Resume(term.Id));
            Assert.True(Refused(refusal));
            Assert.Contains("settings.local.json", refusal.Message);
            Assert.Contains("Allow API billing", refusal.Message);
            // Allowed in Preferences, it starts.
            Box.SavePrefs(new JsonObject { ["allowApiBilling"] = true });
            Assert.Equal("running", terms.Resume(term.Id).State);
        }
        finally
        {
            Box.SavePrefs(new JsonObject { ["allowApiBilling"] = false });
            File.Delete(key);
            File.Delete(local);
            await terms.EndAll();
        }
    }
}

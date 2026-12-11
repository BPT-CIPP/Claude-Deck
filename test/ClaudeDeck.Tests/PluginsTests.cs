using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class PluginsTests
{
    private readonly string cwd;

    public PluginsTests()
    {
        Box.Use();
        Box.SavePrefs(new JsonObject { ["claudePath"] = Box.FakeClaude });
        cwd = Path.Combine(Box.Root, $"plugins-project-{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(cwd);
    }

    /// <summary>
    /// The fake claude.exe keeps its plugins and marketplaces in its CLAUDE_CONFIG_DIR, so each test
    /// gives it a config folder of its own and starts from the same catalog.
    /// </summary>
    private static Plugins Fake()
    {
        var config = Path.Combine(Box.Root, $"plugins-claude-{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(config);
        var env = new Dictionary<string, string?> { ["CLAUDE_CONFIG_DIR"] = config };
        return new Plugins((args, dir) => Plugins.RunClaude(args, dir, env));
    }

    private static ClaudeCliResult Ok(string stdout) => new(0, stdout, "");

    [Fact]
    public void Lists_installed_plugins_and_what_the_marketplaces_offer_and_caches_the_list()
    {
        var pm = Fake();
        var list = pm.List(cwd);
        Assert.Empty(list.Installed);
        Assert.Equal(
            [("hello@fake-market", "hello", "fake-market"), ("scripted@fake-market", "scripted", "fake-market"), ("tools@fake-market", "tools", "fake-market")],
            list.Available.Select(p => (p.Id, p.Name, p.Marketplace)));
        Assert.Equal("Adds a /hello command.", list.Available[0].Description);
        Assert.Equal(42, list.Available[0].InstallCount);
        Assert.Same(list, pm.List(cwd)); // the second call is served from the cache
        Assert.NotSame(list, pm.List(cwd, refresh: true));
    }

    [Fact]
    public void Each_plugin_carries_the_category_its_marketplace_gives_it_or_none()
    {
        var list = Fake().List(cwd, refresh: true);
        Assert.Equal(
            [("hello@fake-market", (string?)"productivity"), ("scripted@fake-market", null), ("tools@fake-market", "development")],
            list.Available.Select(p => (p.Id, p.Category)));
    }

    [Fact]
    public void Descriptions_come_through_whole_for_the_hover_card()
    {
        // Some official ones are ~700 characters.
        var text = string.Concat(Enumerable.Repeat("A plugin description that goes on. ", 20)) + "The end.";
        var available = new JsonArray(new JsonObject { ["pluginId"] = "long@m", ["name"] = "long", ["description"] = text, ["marketplaceName"] = "m" });
        var stub = new Plugins((args, _) => Ok(args[1] == "marketplace" ? "[]" : new JsonObject { ["installed"] = new JsonArray(), ["available"] = available }.ToJsonString()));
        Assert.True(text.Length > 700);
        Assert.Equal(text, stub.List(cwd).Available[0].Description);
    }

    [Fact]
    public void Installing_moves_a_plugin_to_installed_with_its_description_from_its_own_plugin_json()
    {
        var pm = Fake();
        Assert.Equal(new PluginInstall(true, "user"), pm.Install("hello@fake-market", cwd: cwd));
        var list = pm.List(cwd);
        Assert.Equal(
            [("hello@fake-market", true, (string?)"user", "Adds a /hello command.", (string?)"productivity", (string?)"1.0.0")],
            list.Installed.Select(p => (p.Id, p.Enabled, p.Scope, p.Description, p.Category, p.Version)));
        Assert.DoesNotContain(list.Available, p => p.Id == "hello@fake-market");
    }

    [Fact]
    public void A_plugin_installed_by_a_declared_command_waits_for_a_person_to_accept_that_exact_command()
    {
        var pm = Fake();
        var first = pm.Install("scripted@fake-market", cwd: cwd);
        Assert.Equal(new PluginInstall(false, NeedsConfirmation: true, Command: "npx fake-plugin-installer", Sha256: "f00dfeed", ArchiveUrl: null), first);
        Assert.True(pm.Install("scripted@fake-market", acceptCommand: "deadbeef", cwd: cwd).NeedsConfirmation, "another checksum accepts nothing");
        Assert.True(pm.Install("scripted@fake-market", acceptCommand: "f00dfeed", cwd: cwd).Ok);
    }

    [Fact]
    public void Turning_plugins_off_and_on_and_the_errors_a_person_sees()
    {
        var pm = Fake();
        pm.Install("scripted@fake-market", acceptCommand: "f00dfeed", cwd: cwd);
        pm.SetEnabled("scripted@fake-market", false, cwd);
        Assert.False(pm.List(cwd).Installed.Single(p => p.Id == "scripted@fake-market").Enabled);
        pm.SetEnabled("scripted@fake-market", true, cwd);
        Assert.True(pm.List(cwd).Installed.Single(p => p.Id == "scripted@fake-market").Enabled);
        Assert.StartsWith("Couldn't turn on tools@fake-market: Plugin \"tools@fake-market\" is not installed",
            Assert.Throws<UserError>(() => pm.SetEnabled("tools@fake-market", true, cwd)).Message);
        Assert.StartsWith("Couldn't install missing@fake-market: Plugin \"missing\" not found",
            Assert.Throws<UserError>(() => pm.Install("missing@fake-market", cwd: cwd)).Message);
        // Passed to Claude Code as an argument, this would read as a flag (disable --all).
        Assert.Contains("isn't a valid plugin", Assert.Throws<UserError>(() => pm.SetEnabled("--all", false, cwd)).Message);
        Assert.Contains("Enter a plugin", Assert.Throws<UserError>(() => pm.Install("", cwd: cwd)).Message);
        Assert.Contains("isn't a valid command checksum", Assert.Throws<UserError>(() => pm.Install("scripted@fake-market", acceptCommand: "-x", cwd: cwd)).Message);
    }

    [Fact]
    public void Marketplaces_can_be_listed_added_updated_and_removed()
    {
        var pm = Fake();
        Assert.Equal([new PluginMarketplace("fake-market", "github", "example/fake-market")], pm.Marketplaces());
        Assert.Equal("Successfully added marketplace: more-plugins (declared in user settings)", pm.AddMarketplace("example/more-plugins"));
        Assert.Equal(["fake-market", "more-plugins"], pm.Marketplaces().Select(m => m.Name));
        Assert.StartsWith(@"Couldn't add the marketplace: Path does not exist: C:\does-not-exist",
            Assert.Throws<UserError>(() => pm.AddMarketplace(@"C:\does-not-exist")).Message);
        Assert.Equal("Successfully updated 2 marketplaces", pm.UpdateMarketplaces());
        Assert.Equal("Successfully updated 1 marketplace", pm.UpdateMarketplaces("fake-market"));
        pm.RemoveMarketplace("more-plugins");
        Assert.Equal(["fake-market"], pm.Marketplaces().Select(m => m.Name));
        Assert.StartsWith("Couldn't remove the marketplace: Marketplace 'more-plugins' not found",
            Assert.Throws<UserError>(() => pm.RemoveMarketplace("more-plugins")).Message);
    }

    [Fact]
    public void A_list_made_while_a_plugin_was_being_installed_is_not_kept_as_the_current_one()
    {
        var installed = false;
        Plugins? p = null;
        ClaudeCliResult Run(IReadOnlyList<string> args, string? _)
        {
            if (args[1] == "install") installed = true;
            if (args[1] == "list")
                return Ok(new JsonObject { ["installed"] = installed ? new JsonArray(new JsonObject { ["id"] = "a@m", ["enabled"] = true }) : new JsonArray(), ["available"] = new JsonArray() }.ToJsonString());
            if (args[1] == "marketplace")
            {
                // The install lands between the list's two commands. (The same thread holds the
                // one-at-a-time lock already, so it runs here and now.)
                if (!installed) p!.Install("a@m", cwd: "x");
                return Ok("[]");
            }
            return Ok("""{"outcome":"ok"}""");
        }
        p = new Plugins(Run);
        Assert.Empty(p.List("x").Installed); // made before the install finished
        Assert.Single(p.List("x").Installed); // the next list asks again
    }

    [Fact]
    public void Reads_the_last_JSON_line_after_progress_lines()
    {
        Assert.Equal("ok", Plugins.LastJson("Installing…\n{\"outcome\":\"ok\"}\n")?["outcome"]?.GetValue<string>());
        Assert.Equal(2, (Plugins.LastJson("[\n  1,\n  2\n]\n") as JsonArray)?.Count);
        Assert.Null(Plugins.LastJson("nothing useful"));
        Assert.Null(Plugins.LastJson(""));
    }

    [Fact]
    public void A_failed_run_says_what_Claude_Code_printed_or_its_exit_code()
    {
        var pm = new Plugins((_, _) => new ClaudeCliResult(3, "", ""));
        Assert.Equal("Couldn't list Claude Code's plugins: Claude Code exited with code 3", Assert.Throws<UserError>(() => pm.List()).Message);
        Assert.Equal(502, Assert.Throws<UserError>(() => pm.Marketplaces()).Status);
        var colored = new Plugins((_, _) => new ClaudeCliResult(1, "Cloning…\n", "\u001b[31m× Repository not found\u001b[39m\n"));
        Assert.Equal("Couldn't update the marketplaces: Repository not found", Assert.Throws<UserError>(() => colored.UpdateMarketplaces()).Message);
    }

    [Fact]
    public void Arguments_are_passed_to_Claude_Code_as_they_are()
    {
        var calls = new List<(string[] Args, string? Cwd)>();
        var pm = new Plugins((args, dir) =>
        {
            calls.Add((args.ToArray(), dir));
            return Ok("""{"outcome":"ok","scope":"user"}""");
        });
        pm.Install(" hello@m ", acceptCommand: "abc", cwd: cwd);
        pm.SetEnabled("hello@m", false);
        Assert.Equal(["plugin", "install", "hello@m", "--json", "--accept-command", "abc"], calls[0].Args);
        Assert.Equal(cwd, calls[0].Cwd);
        Assert.Equal(["plugin", "disable", "hello@m", "--json"], calls[1].Args);
        Assert.Null(calls[1].Cwd);
    }
}

public class PluginBrowseTests
{
    private static readonly AvailablePlugin[] Offered =
    [
        new("a@m1", "alpha", "m1", "Lints PowerShell", "development", null),
        new("b@m1", "beta", "m1", "Backs up databases", "database", 12),
        new("c@m2", "gamma", "m2", "Another linter", "Development", null),
        new("d@m2", "delta", "m2", "No category here", null, null),
    ];

    [Fact]
    public void Lists_each_category_once_sorted_and_ignores_plugins_without_one()
    {
        Assert.Equal(["database", "development"], PluginBrowse.Categories(Offered));
    }

    [Fact]
    public void Filters_by_category_ignoring_case()
    {
        Assert.Equal(["alpha", "gamma"], PluginBrowse.Filter(Offered, "development", null).Select(p => p.Name));
        Assert.Equal(4, PluginBrowse.Filter(Offered, null, null).Count);
        Assert.Equal(4, PluginBrowse.Filter(Offered, "", "  ").Count);
    }

    [Fact]
    public void Filters_by_words_in_the_name_marketplace_category_or_description()
    {
        Assert.Equal(["alpha", "gamma"], PluginBrowse.Filter(Offered, null, "LINT").Select(p => p.Name));
        Assert.Equal(["gamma", "delta"], PluginBrowse.Filter(Offered, null, "m2").Select(p => p.Name));
        Assert.Equal(["beta"], PluginBrowse.Filter(Offered, null, "database").Select(p => p.Name));
        Assert.Equal(["beta"], PluginBrowse.Filter(Offered, "database", "back").Select(p => p.Name));
        Assert.Empty(PluginBrowse.Filter(Offered, "database", "lint"));
    }
}

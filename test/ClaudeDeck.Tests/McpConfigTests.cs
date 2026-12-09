using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

/// <summary>
/// MCP servers as configured, read from Claude Code's files, and added or removed through Claude
/// Code's own commands (a stub stands in for claude.exe here).
/// </summary>
public class McpConfigTests
{
    private readonly string project;

    public McpConfigTests()
    {
        Box.Use();
        project = Path.Combine(Box.Root, $"mcp-project-{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(project);
    }

    private static ClaudeCliResult Done(IReadOnlyList<string> args) => new(0, $"Done {args[1]}\n", "");

    [Fact]
    public void Lists_every_scope_from_where_Claude_Code_keeps_it_values_of_env_and_headers_left_out()
    {
        // A Claude Code config folder of this test's own, so its .claude.json is the one below.
        var config = Path.Combine(Box.Root, $"mcp-claude-{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(config);
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", config);
        try
        {
            // As Claude Code 2.1.325 writes them: user and local in .claude.json (a project keyed by
            // its folder with forward slashes), project in the folder's .mcp.json.
            var global = new JsonObject
            {
                ["mcpServers"] = new JsonObject
                {
                    ["github"] = new JsonObject { ["type"] = "stdio", ["command"] = "npx", ["args"] = new JsonArray("-y", "server-github"), ["env"] = new JsonObject { ["GITHUB_TOKEN"] = "secret-token" } },
                },
                ["projects"] = new JsonObject
                {
                    [project.Replace('\\', '/').ToUpperInvariant() + "/"] = new JsonObject
                    {
                        ["mcpServers"] = new JsonObject { ["mine"] = new JsonObject { ["type"] = "http", ["url"] = "https://example.com/mcp", ["headers"] = new JsonObject { ["Authorization"] = "Bearer secret" } } },
                    },
                },
            };
            File.WriteAllText(Path.Combine(config, ".claude.json"), global.ToJsonString());
            File.WriteAllText(Path.Combine(project, ".mcp.json"), """{"mcpServers":{"shared":{"type":"sse","url":"https://example.com/sse"},"old":{"url":"https://example.com/old"},"bare":{"command":"node"}}}""");

            var none = McpConfig.List("");
            Assert.Equal(["github"], none.User.Select(s => s.Name));
            // Without a folder, only every-project servers.
            Assert.Empty(none.Local);
            Assert.Empty(none.Project);
            Assert.Null(none.Folder);

            var all = McpConfig.List(project);
            Assert.Equal(project, all.Folder);
            var github = all.User[0];
            Assert.Equal(("github", "user", "stdio", (string?)"npx", (string?)null), (github.Name, github.Scope, github.Type, github.Command, github.Url));
            Assert.Equal(["-y", "server-github"], github.Args);
            Assert.Equal(["GITHUB_TOKEN"], github.Env);
            Assert.Empty(github.Headers);
            // The project key matched whatever its case and slashes.
            var mine = Assert.Single(all.Local);
            Assert.Equal(("mine", "local", "http", (string?)"https://example.com/mcp"), (mine.Name, mine.Scope, mine.Type, mine.Url));
            Assert.Equal(["Authorization"], mine.Headers);
            // A server without a type is http when it has a URL, stdio otherwise.
            Assert.Equal([("shared", "sse"), ("old", "http"), ("bare", "stdio")], all.Project.Select(s => (s.Name, s.Type)));
            // No env or header value is handed out.
            Assert.DoesNotContain("secret", System.Text.Json.JsonSerializer.Serialize(all));
            Assert.StartsWith("Folder not found", Assert.Throws<UserError>(() => McpConfig.List(Path.Combine(project, "nope"))).Message);
            Assert.StartsWith("Enter a full folder path", Assert.Throws<UserError>(() => McpConfig.List(@"relative\dir")).Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Box.ClaudeDir);
        }
    }

    [Fact]
    public void Lists_nothing_when_Claude_Code_has_no_files_yet()
    {
        var config = Path.Combine(Box.Root, $"mcp-empty-{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(config);
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", config);
        try
        {
            var all = McpConfig.List(project);
            Assert.Empty(all.User);
            Assert.Empty(all.Local);
            Assert.Empty(all.Project);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Box.ClaudeDir);
        }
    }

    [Fact]
    public void The_Add_form_becomes_the_JSON_Claude_Codes_add_json_takes()
    {
        Assert.Equal("""{"type":"stdio","command":"npx","args":["-y","server-github"],"env":{"A":"1","B_TWO":"x=y"}}""",
            McpConfig.ServerJson(new McpServerForm { Type = "stdio", Command = " npx ", Args = "-y\n server-github \n\n", Env = "A=1\r\nB_TWO=x=y" }).ToJsonString());
        Assert.Equal("""{"type":"http","url":"https://example.com/mcp","headers":{"Authorization":"Bearer abc","X-Key":"1"}}""",
            McpConfig.ServerJson(new McpServerForm { Type = "http", Url = "https://example.com/mcp", Headers = "Authorization: Bearer abc\nX-Key:1" }).ToJsonString());
        Assert.Equal("""{"type":"sse","url":"http://localhost:3000/sse"}""", McpConfig.ServerJson(new McpServerForm { Type = "sse", Url = "http://localhost:3000/sse" }).ToJsonString());
        Assert.Contains("command", Assert.Throws<UserError>(() => McpConfig.ServerJson(new McpServerForm { Type = "stdio", Command = "" })).Message);
        Assert.Contains("NAME=value", Assert.Throws<UserError>(() => McpConfig.ServerJson(new McpServerForm { Type = "stdio", Command = "x", Env = "not a pair" })).Message);
        Assert.Contains("URL", Assert.Throws<UserError>(() => McpConfig.ServerJson(new McpServerForm { Type = "http", Url = "ftp://example.com" })).Message);
        Assert.Contains("Name: value", Assert.Throws<UserError>(() => McpConfig.ServerJson(new McpServerForm { Type = "http", Url = "https://x", Headers = "Bad Header: v" })).Message);
        Assert.Contains("how the server runs", Assert.Throws<UserError>(() => McpConfig.ServerJson(new McpServerForm { Type = "websocket" })).Message);
    }

    [Fact]
    public void Adding_and_removing_run_Claude_Codes_own_commands_in_the_project_folder_for_a_projects_servers()
    {
        var calls = new List<(string[] Args, string? Cwd)>();
        var m = new McpConfig((args, cwd) =>
        {
            calls.Add((args.ToArray(), cwd));
            return Done(args);
        });
        Assert.Equal("Done add-json", m.Add(new McpServerForm { Name = "github", Scope = "user", Type = "stdio", Command = "npx", Args = "-y\nserver-github" }));
        m.Add(new McpServerForm { Name = "shared", Scope = "project", Folder = project, Type = "http", Url = "https://example.com/mcp" });
        Assert.Equal("Done remove", m.Remove(new McpServerForm { Name = " mine ", Scope = "local", Folder = project }));
        Assert.Equal(3, calls.Count);
        Assert.Equal(["mcp", "add-json", "--scope", "user", "github", """{"type":"stdio","command":"npx","args":["-y","server-github"]}"""], calls[0].Args);
        Assert.Null(calls[0].Cwd);
        Assert.Equal(["mcp", "add-json", "--scope", "project", "shared", """{"type":"http","url":"https://example.com/mcp"}"""], calls[1].Args);
        Assert.Equal(project, calls[1].Cwd);
        Assert.Equal(["mcp", "remove", "--scope", "local", "mine"], calls[2].Args);
        Assert.Equal(project, calls[2].Cwd);
    }

    [Fact]
    public void The_JSON_keeps_characters_as_they_are()
    {
        var calls = new List<string[]>();
        var m = new McpConfig((args, _) =>
        {
            calls.Add(args.ToArray());
            return Done(args);
        });
        m.Add(new McpServerForm { Name = "q", Scope = "user", Type = "stdio", Command = @"C:\Tools\run & go.cmd", Args = "--flag=<x>\n'quoted'\ncafé" });
        Assert.Equal("""{"type":"stdio","command":"C:\\Tools\\run & go.cmd","args":["--flag=<x>","'quoted'","café"]}""", calls[0][^1]);
    }

    [Fact]
    public void Refused_before_Claude_Code_is_asked_and_Claude_Codes_own_refusal_is_passed_on()
    {
        var calls = new List<IReadOnlyList<string>>();
        var m = new McpConfig((args, _) =>
        {
            calls.Add(args);
            return new ClaudeCliResult(1, "", "MCP server github already exists in user config\n");
        });
        Assert.Contains("letters, numbers", Assert.Throws<UserError>(() => m.Add(new McpServerForm { Name = "-x", Scope = "user", Type = "stdio", Command = "a" })).Message);
        Assert.Contains("letters, numbers", Assert.Throws<UserError>(() => m.Add(new McpServerForm { Name = "has space", Scope = "user", Type = "stdio", Command = "a" })).Message);
        Assert.Contains("Choose where", Assert.Throws<UserError>(() => m.Add(new McpServerForm { Name = "ok", Scope = "everywhere", Type = "stdio", Command = "a" })).Message);
        Assert.Contains("project folder first", Assert.Throws<UserError>(() => m.Add(new McpServerForm { Name = "ok", Scope = "project", Type = "stdio", Command = "a" })).Message);
        Assert.Contains("full folder path", Assert.Throws<UserError>(() => m.Remove(new McpServerForm { Name = "ok", Scope = "local", Folder = @"relative\dir" })).Message);
        Assert.Contains("how the server runs", Assert.Throws<UserError>(() => m.Add(new McpServerForm { Name = "ok", Scope = "user" })).Message);
        Assert.Empty(calls); // Claude Code was never run for those
        Assert.Equal("Couldn't add github: MCP server github already exists in user config",
            Assert.Throws<UserError>(() => m.Add(new McpServerForm { Name = "github", Scope = "user", Type = "stdio", Command = "npx" })).Message);
        var silent = new McpConfig((_, _) => new ClaudeCliResult(2, "", ""));
        Assert.Equal("Couldn't remove github: Claude Code exited with code 2", Assert.Throws<UserError>(() => silent.Remove(new McpServerForm { Name = "github", Scope = "user" })).Message);
    }
}

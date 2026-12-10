using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class LaunchTests
{
    private const string Sid = "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee";

    [Fact]
    public void New_session_has_flags_then_session_id_and_the_prompt_after_dashes()
    {
        var o = Launch.Normalize(new LaunchOptions
        {
            Cwd = @"C:\x", Model = "opus", Effort = "high", PermissionMode = "plan", Name = "Demo",
            AddDirs = [@"C:\a", @"C:\b"], Prompt = "-starts with a dash",
        });
        var (args, baseArgs) = Launch.BuildArgs(o, Sid);
        Assert.Equal(
        [
            "--model", "opus", "--effort", "high", "--permission-mode", "plan", "--name", "Demo",
            "--add-dir", @"C:\a", @"C:\b",
            "--session-id", Sid,
            "--", "-starts with a dash",
        ], args);
        Assert.Equal(args.Take(11), baseArgs); // resume reuses the flags but not the session or prompt
    }

    [Theory]
    [InlineData("new")]
    [InlineData("resume")]
    [InlineData("continue")]
    public void Add_dir_is_always_followed_by_an_option(string mode)
    {
        var o = Launch.Normalize(new LaunchOptions { Mode = mode, Cwd = @"C:\x", AddDirs = [@"C:\a"], ResumeId = Sid });
        var (args, _) = Launch.BuildArgs(o, Sid);
        Assert.StartsWith("--", args[args.IndexOf("--add-dir") + 2]);
    }

    [Fact]
    public void Resume_fork_and_continue()
    {
        Assert.Equal(["--resume", Sid], Launch.BuildArgs(Launch.Normalize(new() { Mode = "resume", ResumeId = Sid }), null).Args);
        Assert.Equal(["--resume", Sid, "--fork-session"], Launch.BuildArgs(Launch.Normalize(new() { Mode = "resume", ResumeId = Sid, Fork = true }), null).Args);
        Assert.Equal(["--continue"], Launch.BuildArgs(Launch.Normalize(new() { Mode = "continue" }), null).Args);
    }

    [Fact]
    public void Worktree_only_applies_to_new_sessions()
    {
        Assert.Equal(["--session-id", Sid, "--worktree", "feat-x"], Launch.BuildArgs(Launch.Normalize(new() { Worktree = "feat-x" }), Sid).Args);
        Assert.Equal(["--session-id", Sid, "--worktree"], Launch.BuildArgs(Launch.Normalize(new() { Worktree = "*" }), Sid).Args);
        Assert.Equal(["--resume", Sid], Launch.BuildArgs(Launch.Normalize(new() { Mode = "resume", ResumeId = Sid, Worktree = "x" }), null).Args);
    }

    [Fact]
    public void Worktree_is_stored_as_false_true_or_a_name()
    {
        string Stored(string worktree) => System.Text.Json.JsonSerializer.SerializeToNode(new LaunchOptions { Worktree = worktree }, JsonFiles.Options)!["worktree"]!.ToJsonString();
        Assert.Equal(["false", "true", "\"feat-x\""], new[] { Stored(""), Stored("*"), Stored("feat-x") });
        LaunchOptions Read(string json) => System.Text.Json.JsonSerializer.Deserialize<LaunchOptions>(json, JsonFiles.Options)!;
        Assert.Equal(["", "*", "feat-x"], new[] { Read("{\"worktree\":false}").Worktree, Read("{\"worktree\":true}").Worktree, Read("{\"worktree\":\"feat-x\"}").Worktree });
    }

    [Fact]
    public void Normalize_rejects_bad_input_and_drops_unknown_enum_values()
    {
        Assert.Contains("valid session ID", Assert.Throws<UserError>(() => Launch.Normalize(new() { Mode = "resume", ResumeId = "nope" })).Message);
        Assert.Contains("spaces", Assert.Throws<UserError>(() => Launch.Normalize(new() { Model = "two words" })).Message);
        var o = Launch.Normalize(new() { Effort = "extreme", PermissionMode = "yolo", Color = "plaid" });
        Assert.Equal(("", "", ""), (o.Effort, o.PermissionMode, o.Color)); // a tag that does not exist is no tag
    }

    [Fact]
    public void Extra_arguments_are_split_like_a_command_line()
    {
        Assert.Equal(["--verbose", "--append-system-prompt", "Be brief", "x"], Args.Parse("--verbose --append-system-prompt \"Be brief\" x"));
        Assert.Equal(["say", "\"hi\""], Args.Parse("say \\\"hi\\\""));
        Assert.Equal([""], Args.Parse("\"\""));
        Assert.Contains("unclosed", Assert.Throws<UserError>(() => Args.Parse("\"open")).Message);
    }

    [Fact]
    public void Display_command_quotes_what_needs_quoting()
    {
        Assert.Equal("claude --name \"My session\" -- \"a;b\"", Launch.DisplayCommand(["--name", "My session", "--", "a;b"]));
    }

    [Fact]
    public void Arguments_are_quoted_as_CreateProcess_reads_them_back()
    {
        Assert.Equal("plain", Args.Quote("plain"));
        Assert.Equal("\"has space\"", Args.Quote("has space"));
        Assert.Equal("\"\"", Args.Quote(""));
        Assert.Equal("\"say \\\"hi\\\"\"", Args.Quote("say \"hi\""));
        // Backslashes are only special before a quote: a trailing one is doubled, a middle one stays single.
        Assert.Equal("\"C:\\my dir\\\\\"", Args.Quote("C:\\my dir\\"));
        Assert.Equal("\"a\\\\\\\"b\"", Args.Quote("a\\\"b"));
    }
}

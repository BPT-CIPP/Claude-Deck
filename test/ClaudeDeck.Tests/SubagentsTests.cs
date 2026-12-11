using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class SubagentsTests
{
    private const long Now = 1_800_000_000_000;

    private static string Iso(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("o");

    /// <summary>A session transcript with a subagents folder of its own for one test.</summary>
    private sealed class Session
    {
        public string Sid { get; } = Guid.NewGuid().ToString();
        public string Main { get; }
        public string Folder { get; }

        public Session()
        {
            var dir = Path.Combine(Box.Root, "subagents-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            Main = Path.Combine(dir, $"{Sid}.jsonl");
            Folder = Path.Combine(dir, Sid, "subagents");
            Directory.CreateDirectory(Folder);
        }

        public string Agent(string id, string? meta, params JsonObject[] records)
        {
            var file = Path.Combine(Folder, $"agent-{id}.jsonl");
            File.WriteAllText(file, string.Concat(records.Select(r => r.ToJsonString() + "\n")));
            if (meta is not null) File.WriteAllText(Path.Combine(Folder, $"agent-{id}.meta.json"), meta);
            return file;
        }

        public void WriteMain(params JsonObject[] records) => File.WriteAllText(Main, string.Concat(records.Select(r => r.ToJsonString() + "\n")));
        public void AppendMain(JsonObject record) => File.AppendAllText(Main, record.ToJsonString() + "\n");
    }

    private static JsonObject Prompt(string text, long at) => JsonNode.Parse(JsonSerializer.Serialize(new
    {
        type = "user", isSidechain = true, timestamp = Iso(at), message = new { role = "user", content = text },
    }))!.AsObject();

    private static JsonObject Reply(string messageId, long at, string? stop, int input, int output, object[]? content = null, bool error = false) =>
        JsonNode.Parse(JsonSerializer.Serialize(new
        {
            type = "assistant", isSidechain = true, timestamp = Iso(at), isApiErrorMessage = error ? true : (bool?)null,
            message = new
            {
                id = messageId, model = "claude-haiku-5-5", role = "assistant", stop_reason = stop,
                content = content ?? [new { type = "text", text = "ok" }],
                usage = new { input_tokens = input, output_tokens = output, cache_read_input_tokens = 0, cache_creation_input_tokens = 0 },
            },
        }))!.AsObject();

    private static JsonObject Call(string id) => JsonNode.Parse(JsonSerializer.Serialize(new { type = "tool_use", id, name = "Read", input = new { file_path = "a.cs" } }))!.AsObject();

    private static string Meta(string description, string? toolUseId = null, bool finished = false, string shape = "foreground") =>
        JsonSerializer.Serialize(new { agentType = "general-purpose", description, toolUseId, requestShape = shape, model = "sonnet", finished = finished ? true : (bool?)null });

    // ---- the status decision --------------------------------------------------------------------
    [Fact]
    public void Status_prefers_what_the_session_recorded_then_the_transcripts_own_end_then_how_recently_it_was_written()
    {
        SubagentFacts Facts(string? outcome = null, bool meta = false, string? stop = null, bool error = false, bool output = false, long age = 1000) =>
            new(meta, outcome, stop, error, output, Now - age);
        string Decide(SubagentFacts f) => SubagentStatus.Decide(f, Now);

        Assert.Equal("failed", Decide(Facts(outcome: "failed", meta: true)));
        Assert.Equal("stopped", Decide(Facts(outcome: "stopped", stop: "end_turn")));
        Assert.Equal("failed", Decide(Facts(error: true)));
        Assert.Equal("finished", Decide(Facts(outcome: "finished", age: 10_000_000)));
        Assert.Equal("finished", Decide(Facts(meta: true, age: 10_000_000)));
        Assert.Equal("finished", Decide(Facts(stop: "end_turn")));
        Assert.Equal("finished", Decide(Facts(output: true)));
        Assert.Equal("running", Decide(Facts(stop: "tool_use", age: 5000)));
        Assert.Equal("running", Decide(Facts(age: SubagentStatus.RunningWindowMs)));
        Assert.Equal("stopped", Decide(Facts(stop: "tool_use", age: SubagentStatus.RunningWindowMs + 1)));
    }

    [Fact]
    public void Lamps_and_labels_follow_the_lamp_rules()
    {
        Assert.Equal("working", SubagentStatus.Lamp("running"));
        Assert.Equal("ended", SubagentStatus.Lamp("finished"));
        Assert.Equal("ended", SubagentStatus.Lamp("stopped"));
        Assert.Equal("failed", SubagentStatus.Lamp("failed"));
        Assert.Equal(["Running", "Finished", "Failed", "Stopped"], new[] { "running", "finished", "failed", "stopped" }.Select(SubagentStatus.Label));
    }

    [Fact]
    public void Counts_and_durations_read_plainly()
    {
        Assert.Equal("1 subagent", SubagentStatus.Count(1));
        Assert.Equal("3 subagents", SubagentStatus.Count(3));
        Assert.Equal(["0s", "45s", "1m", "2m 10s", "1h", "1h 5m"], new long[] { 0, 45_000, 60_000, 130_000, 3_600_000, 3_900_000 }.Select(SubagentStatus.Duration));
    }

    // ---- reading the files ----------------------------------------------------------------------
    [Fact]
    public void Lists_each_subagent_with_its_meta_tokens_tool_calls_and_times()
    {
        var s = new Session();
        s.Agent("a1", Meta("Audit the GPOs", "toolu_1"),
            Prompt("Look at the GPOs", Now - 120_000),
            Reply("m1", Now - 100_000, "tool_use", 10, 5, [Call("t1")]),
            Reply("m1", Now - 99_000, "tool_use", 10, 5, [Call("t2")]), // the same message again (one block per record)
            Reply("m2", Now - 60_000, "end_turn", 20, 30));
        var list = new SubagentReader().Read(s.Main, Now);

        var a = Assert.Single(list);
        Assert.Equal("a1", a.AgentId);
        Assert.Equal("Audit the GPOs", a.Description);
        Assert.Equal("general-purpose", a.AgentType);
        Assert.Equal("claude-haiku-5-5", a.Model);
        Assert.Equal("finished", a.Status);
        Assert.Equal(10 + 5 + 20 + 30, a.Tokens); // m1 once, m2 once
        Assert.Equal(2, a.ToolCalls);
        Assert.False(a.Background);
        Assert.Equal(Now - 120_000, a.StartedAt);
        Assert.Equal(Now - 60_000, a.EndedAt);
        Assert.Equal(60_000, a.DurationMs(Now));
    }

    [Fact]
    public void A_recently_written_transcript_with_no_end_is_running_and_a_quiet_one_is_stopped()
    {
        var s = new Session();
        var live = s.Agent("live", Meta("Still going"), Prompt("go", Now - 30_000), Reply("m1", Now - 10_000, "tool_use", 5, 5, [Call("t1")]));
        var quiet = s.Agent("quiet", Meta("Went quiet"), Prompt("go", Now - 900_000), Reply("m1", Now - 800_000, "tool_use", 5, 5, [Call("t1")]));
        File.SetLastWriteTimeUtc(live, DateTimeOffset.FromUnixTimeMilliseconds(Now - 10_000).UtcDateTime);
        File.SetLastWriteTimeUtc(quiet, DateTimeOffset.FromUnixTimeMilliseconds(Now - 800_000).UtcDateTime);
        var list = new SubagentReader().Read(s.Main, Now);

        Assert.Equal(["live", "quiet"], list.Select(a => a.AgentId)); // running first
        Assert.Equal(["running", "stopped"], list.Select(a => a.Status));
        Assert.Equal(30_000, list[0].DurationMs(Now)); // a running subagent's time runs to now
        Assert.Equal(100_000, list[1].DurationMs(Now)); // a stopped one's ends with its last record
    }

    [Fact]
    public void A_failed_one_and_an_empty_one_are_listed_too()
    {
        var s = new Session();
        s.Agent("bad", Meta("Hit an error"), Prompt("go", Now - 50_000), Reply("m1", Now - 40_000, "stop_sequence", 1, 1, error: true));
        var empty = s.Agent("new", Meta("Just launched"));
        File.SetLastWriteTimeUtc(empty, DateTimeOffset.FromUnixTimeMilliseconds(Now - 1000).UtcDateTime);
        var list = new SubagentReader().Read(s.Main, Now);

        var bad = list.Single(a => a.AgentId == "bad");
        Assert.Equal("failed", bad.Status);
        var launched = list.Single(a => a.AgentId == "new");
        Assert.Equal("running", launched.Status);
        Assert.Equal(0, launched.Tokens);
        Assert.Null(launched.StartedAt);
        Assert.Null(launched.DurationMs(Now));
        Assert.Equal("Just launched", launched.Description);
    }

    [Fact]
    public void Without_a_meta_file_the_description_is_the_first_prompt()
    {
        var s = new Session();
        s.Agent("nometa", null, Prompt("Find the\nlargest   log file", Now - 5000));
        var a = Assert.Single(new SubagentReader().Read(s.Main, Now));
        Assert.Equal("Find the largest log file", a.Description);
        Assert.Equal("agent", a.AgentType);
    }

    [Fact]
    public void The_sessions_own_transcript_says_how_foreground_and_background_calls_ended()
    {
        var s = new Session();
        // Three subagents that stopped writing long ago, with nothing in their own files to say how they ended.
        foreach (var id in new[] { "fg", "fgerr", "bg", "bgfail", "bgkilled", "launch" })
            s.Agent(id, Meta(id, $"toolu_{id}"), Prompt("go", Now - 900_000), Reply("m1", Now - 800_000, "tool_use", 1, 1, [Call("t")]));
        foreach (var f in Directory.GetFiles(s.Folder, "*.jsonl")) File.SetLastWriteTimeUtc(f, DateTimeOffset.FromUnixTimeMilliseconds(Now - 800_000).UtcDateTime);

        JsonObject Use(string id) => JsonNode.Parse(JsonSerializer.Serialize(new { type = "assistant", message = new { content = new object[] { new { type = "tool_use", id = $"toolu_{id}", name = "Agent", input = new { } } } } }))!.AsObject();
        JsonObject Result(string id, string text, bool error = false) => JsonNode.Parse(JsonSerializer.Serialize(new { type = "user", message = new { content = new object[] { new { type = "tool_result", tool_use_id = $"toolu_{id}", is_error = error ? true : (bool?)null, content = new object[] { new { type = "text", text } } } } } }))!.AsObject();
        JsonObject Notice(string id, string status) => JsonNode.Parse(JsonSerializer.Serialize(new { type = "user", message = new { role = "user", content = $"<task-notification>\n<task-id>{id}</task-id>\n<tool-use-id>toolu_{id}</tool-use-id>\n<status>{status}</status>\n</task-notification>" } }))!.AsObject();
        const string launched = "Async agent launched successfully.\nagentId: x";
        s.WriteMain(
            Use("fg"), Result("fg", "The report"),
            Use("fgerr"), Result("fgerr", "boom", error: true),
            Use("bg"), Result("bg", launched), Notice("bg", "completed"),
            Use("bgfail"), Result("bgfail", launched), Notice("bgfail", "failed"),
            Use("bgkilled"), Result("bgkilled", launched), Notice("bgkilled", "killed"),
            Use("launch"), Result("launch", launched));

        var by = new SubagentReader().Read(s.Main, Now).ToDictionary(a => a.AgentId, a => a.Status);
        Assert.Equal("finished", by["fg"]);
        Assert.Equal("failed", by["fgerr"]);
        Assert.Equal("finished", by["bg"]);
        Assert.Equal("failed", by["bgfail"]);
        Assert.Equal("stopped", by["bgkilled"]);
        Assert.Equal("running", by["launch"]); // only the launch notice so far: the call is still open and the session runs
        // The same files in a session whose Claude Code has exited: nothing runs.
        var ended = new SubagentReader().Read(s.Main, Now, sessionRunning: false).ToDictionary(a => a.AgentId, a => a.Status);
        Assert.Equal("stopped", ended["launch"]);
        Assert.Equal("finished", ended["fg"]);
    }

    [Fact]
    public void A_quiet_subagent_with_an_open_call_is_running_and_nothing_runs_in_an_ended_session()
    {
        SubagentFacts Facts(bool open, long age, string? stop = "tool_use", string? outcome = null) =>
            new(false, outcome, stop, false, false, Now - age, open);
        // A long test run: nothing written for ten minutes, the call still open.
        // A call cut off by a crash never gets its answer: after half an hour of quiet it is stopped.
        Assert.Equal("stopped", SubagentStatus.Decide(Facts(open: true, age: 71L * 3_600_000), Now, sessionRunning: true));
        Assert.Equal("running", SubagentStatus.Decide(Facts(open: true, age: 600_000), Now, sessionRunning: true));
        // No call to go by: the quiet window decides.
        Assert.Equal("stopped", SubagentStatus.Decide(Facts(open: false, age: 600_000), Now, sessionRunning: true));
        Assert.Equal("running", SubagentStatus.Decide(Facts(open: false, age: 5000), Now, sessionRunning: true));
        // Claude Code has exited: even a fresh write or an open call shows stopped.
        Assert.Equal("stopped", SubagentStatus.Decide(Facts(open: false, age: 5000), Now, sessionRunning: false));
        Assert.Equal("stopped", SubagentStatus.Decide(Facts(open: true, age: 5000), Now, sessionRunning: false));
        // Its own end and the session's record still win.
        Assert.Equal("finished", SubagentStatus.Decide(Facts(open: true, age: 600_000, stop: "end_turn"), Now, sessionRunning: true));
        Assert.Equal("failed", SubagentStatus.Decide(Facts(open: true, age: 5000, outcome: "failed"), Now, sessionRunning: true));
    }

    [Fact]
    public void The_reader_marks_a_quiet_subagent_with_an_open_agent_call_as_running_only_while_the_session_runs()
    {
        var s = new Session();
        var file = s.Agent("slow", Meta("Run the tests", "toolu_slow"), Prompt("go", Now - 900_000), Reply("m1", Now - 800_000, "tool_use", 1, 1, [Call("t")]));
        File.SetLastWriteTimeUtc(file, DateTimeOffset.FromUnixTimeMilliseconds(Now - 800_000).UtcDateTime);
        s.WriteMain(JsonNode.Parse(JsonSerializer.Serialize(new { type = "assistant", message = new { content = new object[] { new { type = "tool_use", id = "toolu_slow", name = "Agent", input = new { } } } } }))!.AsObject());

        Assert.Equal("running", Assert.Single(new SubagentReader().Read(s.Main, Now, sessionRunning: true)).Status);
        Assert.Equal("stopped", Assert.Single(new SubagentReader().Read(s.Main, Now, sessionRunning: false)).Status);
    }

    [Fact]
    public void A_later_read_picks_up_what_was_appended()
    {
        var s = new Session();
        var file = s.Agent("a1", Meta("Grow", "toolu_a1", shape: "background"), Prompt("go", Now - 50_000), Reply("m1", Now - 40_000, "tool_use", 10, 10, [Call("t1")]));
        var reader = new SubagentReader();
        var first = Assert.Single(reader.Read(s.Main, Now));
        Assert.Equal(20, first.Tokens);
        Assert.True(first.Background);

        File.AppendAllText(file, Reply("m2", Now - 10_000, "end_turn", 30, 30).ToJsonString() + "\n");
        File.SetLastWriteTimeUtc(file, DateTimeOffset.FromUnixTimeMilliseconds(Now - 10_000).UtcDateTime);
        var second = Assert.Single(reader.Read(s.Main, Now));
        Assert.Equal(80, second.Tokens);
        Assert.Equal("finished", second.Status);
        Assert.Equal(Now - 10_000, second.EndedAt);
    }

    [Fact]
    public void A_line_still_being_written_is_read_once_it_is_complete()
    {
        var s = new Session();
        var file = s.Agent("a1", Meta("Partial"), Prompt("go", Now - 50_000));
        var reply = Reply("m1", Now - 10_000, "end_turn", 7, 3).ToJsonString();
        File.AppendAllText(file, reply[..40]); // half a line
        var reader = new SubagentReader();
        Assert.Equal(0, Assert.Single(reader.Read(s.Main, Now)).Tokens);

        File.AppendAllText(file, reply[40..] + "\n");
        Assert.Equal(10, Assert.Single(reader.Read(s.Main, Now)).Tokens);
    }

    [Fact]
    public void A_session_with_no_subagents_gives_an_empty_list_and_other_files_are_ignored()
    {
        var s = new Session();
        Assert.Empty(new SubagentReader().Read(s.Main, Now));
        File.WriteAllText(Path.Combine(s.Folder, "notes.jsonl"), "{}\n");
        File.WriteAllText(Path.Combine(s.Folder, "agent-x.meta.json"), "{}");
        Directory.CreateDirectory(Path.Combine(s.Folder, "workflows", "wf_1"));
        File.WriteAllText(Path.Combine(s.Folder, "workflows", "wf_1", "agent-w1.jsonl"), Prompt("go", Now).ToJsonString() + "\n");
        Assert.Empty(new SubagentReader().Read(s.Main, Now));
        Assert.Empty(new SubagentReader().Read(Path.Combine(Box.Root, "nowhere", "x.jsonl"), Now));
    }

    [Fact]
    public void The_index_splits_a_conversations_tokens_into_the_main_part_and_the_subagents_part()
    {
        Box.Use();
        var s = new Session();
        // The index lists transcripts that sit in a project folder under the Claude config folder.
        var project = Path.Combine(Box.ClaudeDir, "projects", "split-" + s.Sid[..8]);
        Directory.CreateDirectory(project);
        var main = Path.Combine(project, $"{s.Sid}.jsonl");
        var record = new JsonObject
        {
            ["type"] = "assistant", ["sessionId"] = s.Sid, ["timestamp"] = Iso(Now),
            ["message"] = JsonNode.Parse("""{"id":"m1","model":"claude-opus-5-5","usage":{"input_tokens":100,"output_tokens":50,"cache_read_input_tokens":0,"cache_creation_input_tokens":0}}"""),
        };
        File.WriteAllText(main, record.ToJsonString() + "\n");
        var sub = Path.Combine(project, s.Sid, "subagents");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "agent-a1.jsonl"), Reply("s1", Now, "end_turn", 7, 3).ToJsonString() + "\n");

        var index = new HistoryIndex(Path.Combine(Box.Root, $"split-{s.Sid[..8]}.json"));
        index.Refresh();
        index.RefreshSubagents([s.Sid]);

        Assert.Equal(160, index.TokensFor(s.Sid)!.Total);
        Assert.Equal(10, index.SubagentTokensFor(s.Sid)!.Total);
        Assert.Null(index.SubagentTokensFor("no-such-session"));
    }

    [Fact]
    public void A_subagents_own_transcript_reads_as_a_conversation()
    {
        var s = new Session();
        var file = s.Agent("a1", Meta("Read"), Prompt("Check the log", Now - 5000), Reply("m1", Now - 4000, "tool_use", 1, 1, [new { type = "text", text = "Looking." }, Call("t1")]));
        var items = History.ReadSubagentTranscript(file);
        Assert.Equal(["user", "assistant", "tool"], items.Select(i => i.Kind));
        Assert.Equal("Check the log", items[0].Text);
        Assert.Equal("Read", items[2].Name);
        Assert.Single(History.ReadSubagentTranscript(file, 1));
        // The main reader leaves sidechain records out, as before.
        Assert.Empty(History.ReadTranscript(file));
    }
}

using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class HistoryTests
{
    /// <summary>A transcript of its own for one test, so tests don't depend on each other's order.</summary>
    private sealed class Transcript
    {
        public string Sid { get; } = Guid.NewGuid().ToString();
        public string Dir { get; }
        public string File { get; }
        public string Cache { get; }

        public Transcript(string project)
        {
            Dir = Path.Combine(Box.ClaudeDir, "projects", $"{project}-{Sid[..8]}");
            Directory.CreateDirectory(Dir);
            File = Path.Combine(Dir, $"{Sid}.jsonl");
            Cache = Path.Combine(Box.Root, $"history-{Sid[..8]}.json");
        }

        public JsonObject Record(string type, object? message = null, string? timestamp = null, object? extra = null)
        {
            var record = new JsonObject { ["sessionId"] = Sid, ["cwd"] = @"C:\work\demo", ["gitBranch"] = "main", ["version"] = "2.1.280", ["type"] = type };
            if (message is not null) record["message"] = JsonSerializer.SerializeToNode(message);
            if (timestamp is not null) record["timestamp"] = timestamp;
            if (extra is not null) foreach (var (key, value) in JsonSerializer.SerializeToNode(extra)!.AsObject()) record[key] = value?.DeepClone();
            return record;
        }

        public void Write(params JsonObject[] records) => System.IO.File.WriteAllText(File, string.Concat(records.Select(r => r.ToJsonString() + "\n")));
        public void Append(string text) => System.IO.File.AppendAllText(File, text);
        public HistoryIndex Index() => new(Cache);
    }

    private static string? Prompt(string json) => History.PromptText(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void PromptText_skips_tool_results_wrappers_and_interruptions()
    {
        Assert.Equal("hello", Prompt("""{"content":"hello"}"""));
        Assert.Equal("hi", Prompt("""{"content":[{"type":"text","text":" hi "}]}"""));
        Assert.Null(Prompt("""{"content":[{"type":"tool_result","content":"x"}]}"""));
        Assert.Null(Prompt("""{"content":"<command-name>/clear</command-name>"}"""));
        Assert.Null(Prompt("""{"content":"[Request interrupted by user]"}"""));
        Assert.Null(Prompt("""{"content":"<local-command-stdout>done</local-command-stdout>"}"""));
        Assert.Null(Prompt("""{"content":"<task-notification>\n<task-id>x</task-id>"}"""));
    }

    [Fact]
    public void PromptText_keeps_the_persons_own_prompts_that_start_with_an_angle_bracket()
    {
        Assert.Equal("<Button> doesn't render", Prompt("""{"content":"<Button> doesn't render"}"""));
        Assert.Equal("<div class=\"x\">fix this</div>", Prompt("""{"content":"<div class=\"x\">fix this</div>"}"""));
        // Pasted text, without its wrapper.
        Assert.Equal("the log\nwhat broke?", Prompt("""{"content":"<pasted_content id=\"1\">the log</pasted_content>\nwhat broke?"}"""));
    }

    [Fact]
    public void PromptText_keeps_prompts_that_are_only_images()
    {
        Assert.Equal("[1 image]", Prompt("""{"content":[{"type":"image","source":{}}]}"""));
        Assert.Equal("[2 images]", Prompt("""{"content":[{"type":"image"},{"type":"image"}]}"""));
        Assert.Equal("what is this", Prompt("""{"content":[{"type":"image"},{"type":"text","text":"what is this"}]}"""));
    }

    private static Transcript LoginBug()
    {
        var t = new Transcript("C--work-demo");
        t.Write(
            t.Record("user", new { role = "user", content = "<local-command-caveat>ignore</local-command-caveat>" }, "2026-09-20T10:00:00.000Z", new { isMeta = true }),
            t.Record("user", new { role = "user", content = "Fix the login bug" }, "2026-09-20T10:00:01.000Z"),
            t.Record("assistant", new { id = "msg_1", model = "claude-opus-5", content = new object[] { new { type = "thinking", thinking = "" } } }, "2026-09-20T10:00:02.000Z"),
            t.Record("assistant", new { id = "msg_1", model = "claude-opus-5", content = new object[] { new { type = "text", text = "Looking at `auth.js` now." }, new { type = "tool_use", name = "Read", input = new { file_path = @"C:\work\demo\auth.js" } } } }, "2026-09-20T10:00:03.000Z"),
            t.Record("user", new { role = "user", content = new object[] { new { type = "tool_result", content = "file text" } } }, "2026-09-20T10:00:04.000Z"),
            t.Record("user", new { role = "user", content = "subagent prompt" }, "2026-09-20T10:00:05.000Z", new { isSidechain = true }),
            new JsonObject { ["type"] = "ai-title", ["aiTitle"] = "Login bug fix", ["sessionId"] = t.Sid },
            new JsonObject { ["type"] = "cost-state", ["sessionId"] = t.Sid, ["totalCostUSD"] = 1.25 });
        return t;
    }

    [Fact]
    public void Indexes_a_transcript_into_a_summary()
    {
        var t = LoginBug();
        var index = t.Index();
        index.Refresh();
        var m = index.Get(t.Sid)!;
        Assert.Equal((@"C:\work\demo", "main"), (m.Cwd, m.GitBranch));
        Assert.Equal(1, m.UserTurns); // only the real prompt counts
        Assert.Equal(1, m.AssistantTurns); // lines sharing a message id count once
        Assert.Equal(("Fix the login bug", "Login bug fix", 1.25, "claude-opus-5"), (m.FirstPrompt, m.Title, m.CostUSD, m.Model));
        Assert.Equal(DateTimeOffset.Parse("2026-09-20T10:00:00.000Z").ToUnixTimeMilliseconds(), m.StartedAt);
        Assert.Contains(index.List(), c => c.SessionId == t.Sid);
    }

    [Fact]
    public void Picks_up_appended_lines_and_leaves_a_half_written_line_for_later()
    {
        var t = LoginBug();
        var index = t.Index();
        index.Refresh();
        t.Append(t.Record("user", new { role = "user", content = "Now add a test" }, "2026-09-20T11:00:00.000Z").ToJsonString() + "\n");
        t.Append("{\"type\":\"custom-title\",\"customTitle\":\"Renamed\",\"sessionId\"");
        index.Refresh();
        var m = index.Get(t.Sid)!;
        Assert.Equal((2, "Now add a test", "Login bug fix"), (m.UserTurns, m.LastPrompt, m.Title)); // the partial line isn't applied yet

        t.Append($":\"{t.Sid}\"}}\n");
        index.Refresh();
        m = index.Get(t.Sid)!;
        Assert.Equal(("Renamed", 2), (m.Title, m.UserTurns)); // the custom title wins; earlier lines aren't counted twice
    }

    [Fact]
    public void Rescans_from_the_start_when_a_file_shrinks()
    {
        var t = LoginBug();
        var index = t.Index();
        index.Refresh();
        t.Write(t.Record("user", new { role = "user", content = "Only prompt" }, "2026-09-21T09:00:00.000Z"));
        index.Refresh();
        var m = index.Get(t.Sid)!;
        Assert.Equal((1, "Only prompt", null), (m.UserTurns, m.FirstPrompt, m.AiTitle));
    }

    [Fact]
    public void The_cache_survives_a_new_index()
    {
        var t = LoginBug();
        var first = t.Index();
        first.Refresh();
        first.SaveNow();
        Assert.NotNull(t.Index().Get(t.Sid)); // loaded from the cache, before any refresh
    }

    [Fact]
    public void Counts_tokens_per_conversation_and_per_hour_with_subagents_and_the_context_size()
    {
        var t = new Transcript("C--work-usage");
        Directory.CreateDirectory(Path.Combine(t.Dir, t.Sid, "subagents"));
        static string At(double hoursAgo) => DateTimeOffset.UtcNow.AddHours(-hoursAgo).ToString("o");
        static object U(int input, int output, int cacheRead) => new { input_tokens = input, output_tokens = output, cache_read_input_tokens = cacheRead, cache_creation_input_tokens = 0 };
        t.Write(
            t.Record("user", new { role = "user", content = "Count my tokens" }, At(30 * 24)),
            // A month ago: counts toward the total, and stays out of this week.
            t.Record("assistant", new { id = "old", model = "claude-opus-5", usage = U(1000, 0, 0), content = Array.Empty<object>() }, At(30 * 24)),
            // One API message split over two records: counted once, the latest record winning.
            t.Record("assistant", new { id = "m1", model = "claude-opus-5", usage = U(10, 5, 100), content = new object[] { new { type = "thinking", thinking = "" } } }, At(2)),
            t.Record("assistant", new { id = "m1", model = "claude-opus-5", usage = U(10, 50, 100), content = new object[] { new { type = "text", text = "Done." } } }, At(2)),
            // Claude Code's own synthetic messages are its own output, with no API usage.
            t.Record("assistant", new { id = "s1", model = "<synthetic>", usage = U(0, 0, 0), content = Array.Empty<object>() }, At(1)),
            new JsonObject
            {
                ["type"] = "cost-state", ["sessionId"] = t.Sid, ["totalCostUSD"] = 0.5,
                ["modelUsage"] = new JsonObject { ["claude-opus-5"] = new JsonObject { ["inputTokens"] = 1010, ["outputTokens"] = 50, ["cacheReadInputTokens"] = 100, ["cacheCreationInputTokens"] = 0 } },
            });
        var sub = new JsonObject { ["isSidechain"] = true, ["sessionId"] = t.Sid, ["type"] = "assistant", ["timestamp"] = At(1),
            ["message"] = JsonSerializer.SerializeToNode(new { id = "sub1", model = "claude-haiku", usage = U(200, 20, 0), content = Array.Empty<object>() }) };
        File.WriteAllText(Path.Combine(t.Dir, t.Sid, "subagents", "agent-a1.jsonl"), sub.ToJsonString() + "\n");

        static (long, long, long, long) Parts(Tokens k) => (k.Input, k.Output, k.CacheRead, k.CacheWrite);
        var index = t.Index();
        index.Refresh();
        var m = index.Get(t.Sid)!;
        Assert.Equal((1010, 50, 100, 0), Parts(m.Tokens));
        Assert.Equal(160, m.ContextTokens); // the latest reply: input + cache + output
        Assert.Equal((0.5, (1010L, 50L, 100L, 0L)), (m.CostState!.CostUSD, Parts(m.CostState.Tokens)));
        Assert.Equal(Parts(m.Tokens), Parts(index.TokensFor(t.Sid)!)); // subagents are read only when asked for

        index.RefreshSubagents([t.Sid]);
        Assert.Equal((1210, 70, 100, 0), Parts(index.TokensFor(t.Sid)!));
        var week = index.UsageSince(Clock.Now() - 7L * 24 * 3600000).Where(r => r.Meta.SessionId == t.Sid).ToList();
        Assert.Equal([160L + 220], week.Select(r => r.Tokens)); // this week only, subagents included
        Assert.Equal("Count my tokens", week[0].Meta.Title);

        t.Append(t.Record("system", null, At(0), new { subtype = "compact_boundary", compactMetadata = new { trigger = "manual", preTokens = 160, postTokens = 40 } }).ToJsonString() + "\n");
        index.Refresh();
        Assert.Equal(40, index.Get(t.Sid)!.ContextTokens); // the size after compacting

        index.SaveNow();
        Assert.Equal(Parts(index.TokensFor(t.Sid)!), Parts(t.Index().TokensFor(t.Sid)!)); // subagent counts are cached too
    }

    [Fact]
    public void ReadTranscript_returns_prompts_Claudes_text_and_tool_calls()
    {
        var t = new Transcript("C--work-read");
        t.Write(
            t.Record("user", new { role = "user", content = "Hi" }, "2026-09-20T10:00:01.000Z"),
            t.Record("assistant", new { id = "m", content = new object[] { new { type = "thinking", thinking = "secret" }, new { type = "text", text = "Hello" }, new { type = "tool_use", name = "Bash", input = new { command = "git status" } } } }));
        var items = History.ReadTranscript(t.File, 50);
        Assert.Equal(["user", "assistant", "tool"], items.Select(i => i.Kind));
        Assert.Equal("git status", items[2].Detail);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(items)); // thinking stays out
    }

    [Fact]
    public void ReadTranscript_reads_only_what_was_added_to_a_transcript_that_grew()
    {
        var t = new Transcript("C--work-grow");
        t.Write(t.Record("user", new { role = "user", content = "One" }));
        Assert.Equal(["One"], History.ReadTranscript(t.File, 50).Select(i => i.Text));
        t.Append(t.Record("user", new { role = "user", content = "Two" }).ToJsonString() + "\n");
        Assert.Equal(["One", "Two"], History.ReadTranscript(t.File, 50).Select(i => i.Text));
        // Rewritten (shorter): read again from the start.
        t.Write(t.Record("user", new { role = "user", content = "Z" }));
        Assert.Equal(["Z"], History.ReadTranscript(t.File, 50).Select(i => i.Text));
    }

    [Fact]
    public void ReadTranscriptWhole_keeps_long_messages_and_tool_inputs_uncut()
    {
        var t = new Transcript("C--work-whole");
        var longReply = "```powershell\n" + string.Join("\n", Enumerable.Range(0, 1500).Select(n => $"Write-Output {n}")) + "\n```";
        var longPrompt = new string('p', 7000);
        var script = "cat <<'EOF' > fix.ps1\n" + new string('x', 300) + "\nEOF";
        t.Write(
            t.Record("user", new { role = "user", content = longPrompt }),
            t.Record("assistant", new { id = "m", content = new object[] { new { type = "text", text = longReply }, new { type = "tool_use", name = "Bash", input = new { command = script } } } }));
        var cut = History.ReadTranscript(t.File, 50);
        Assert.EndsWith("…", cut[0].Text);
        Assert.EndsWith("…", cut[1].Text);
        Assert.Contains("\n", cut[2].Body); // the expanded body keeps its line breaks
        var whole = History.ReadTranscriptWhole(t.File);
        Assert.Equal(longPrompt, whole[0].Text);
        Assert.Equal(longReply, whole[1].Text);
        Assert.Equal(Regex.Replace(script, @"\s+", " "), whole[2].Detail);
        Assert.Equal(script, whole[2].Body);
    }

    [Fact]
    public void A_short_one_line_tool_input_has_no_separate_body()
    {
        var t = new Transcript("C--work-body");
        t.Write(t.Record("assistant", new { id = "m", content = new object[] { new { type = "tool_use", name = "Bash", input = new { command = "git status" } } } }));
        var item = History.ReadTranscript(t.File, 50)[0];
        Assert.Equal("git status", item.Detail);
        Assert.Null(item.Body);
    }
}

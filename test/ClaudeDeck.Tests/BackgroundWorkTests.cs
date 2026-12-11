using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class BackgroundWorkTests
{
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static string Iso(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("o");

    /// <summary>A session transcript of its own for one test, with the folder its subagents would be in.</summary>
    private sealed class Session
    {
        public string Main { get; }
        public string Folder { get; }

        public Session()
        {
            var dir = Path.Combine(Box.Root, "background-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            var sid = Guid.NewGuid().ToString();
            Main = Path.Combine(dir, $"{sid}.jsonl");
            Folder = Path.Combine(dir, sid, "subagents");
            Directory.CreateDirectory(Folder);
        }

        public void Append(params JsonObject[] records) => File.AppendAllText(Main, string.Concat(records.Select(r => r.ToJsonString() + "\n")));
    }

    private static JsonObject Json(object o) => JsonNode.Parse(JsonSerializer.Serialize(o))!.AsObject();

    private static JsonObject Call(string id, long at, bool background, string tool = "Bash") => Json(new
    {
        type = "assistant", timestamp = Iso(at),
        message = new { role = "assistant", content = new object[] { new { type = "tool_use", id, name = tool, input = new { command = "sleep 600", run_in_background = background } } } },
    });

    private static string NoticeText(string id, string status) =>
        $"<task-notification>\n<task-id>b1</task-id>\n<tool-use-id>{id}</tool-use-id>\n<output-file>x.output</output-file>\n<status>{status}</status>\n<summary>done</summary>\n</task-notification>";

    private static JsonObject Queued(string id, string status) => Json(new { type = "queue-operation", operation = "enqueue", content = NoticeText(id, status) });
    private static JsonObject Attached(string id, string status) => Json(new { type = "attachment", attachment = new { type = "queued_command", prompt = NoticeText(id, status) } });
    private static JsonObject Said(string id, string status) => Json(new { type = "user", message = new { role = "user", content = NoticeText(id, status) } });
    private static JsonObject SaidInBlocks(string id, string status) => Json(new { type = "user", message = new { role = "user", content = new object[] { new { type = "text", text = NoticeText(id, status) } } } });

    [Fact]
    public void A_session_with_no_transcript_or_no_background_call_has_no_background_work()
    {
        var work = new BackgroundWork();
        Assert.False(work.Any(Path.Combine(Box.Root, "missing.jsonl"), Now, 0));
        var s = new Session();
        Assert.False(work.Any(s.Main, Now, 0)); // no file yet
        s.Append(Call("t1", Now - 5000, background: false), Call("t2", Now - 4000, background: false, tool: "Read"));
        Assert.False(work.Any(s.Main, Now, 0));
    }

    [Fact]
    public void A_shell_command_started_in_the_background_is_work_until_its_end_notice_arrives()
    {
        var work = new BackgroundWork();
        var s = new Session();
        s.Append(Call("t1", Now - 60_000, background: true));
        Assert.True(work.Any(s.Main, Now, 0));
        Assert.True(work.Any(s.Main, Now, 0)); // read again from where it stopped
        s.Append(Queued("t1", "completed"));
        Assert.False(work.Any(s.Main, Now, 0));
    }

    [Theory]
    [InlineData("queue", "completed")]
    [InlineData("queue", "killed")]
    [InlineData("queue", "failed")]
    [InlineData("queue", "stopped")]
    [InlineData("attachment", "completed")]
    [InlineData("text", "completed")]
    [InlineData("blocks", "killed")]
    public void Each_way_the_end_notice_is_written_ends_the_work(string form, string status)
    {
        var work = new BackgroundWork();
        var s = new Session();
        s.Append(Call("t1", Now - 60_000, background: true), Call("t2", Now - 50_000, background: true));
        s.Append(form switch { "queue" => Queued("t1", status), "attachment" => Attached("t1", status), "text" => Said("t1", status), _ => SaidInBlocks("t1", status) });
        Assert.True(work.Any(s.Main, Now, 0)); // t2 is still going
        s.Append(Queued("t2", "completed"));
        Assert.False(work.Any(s.Main, Now, 0));
    }

    [Fact]
    public void A_notice_that_does_not_end_the_task_or_names_another_call_leaves_it_open()
    {
        var work = new BackgroundWork();
        var s = new Session();
        s.Append(Call("t1", Now - 60_000, background: true), Queued("t1", "running"), Queued("other", "completed"));
        Assert.True(work.Any(s.Main, Now, 0));
    }

    [Fact]
    public void A_command_from_before_the_process_started_was_lost_with_it()
    {
        var work = new BackgroundWork();
        var s = new Session();
        var called = Now - 3_600_000;
        s.Append(Call("t1", called, background: true));
        Assert.True(work.Any(s.Main, Now, called - 1000));
        // The session was resumed in a new process a minute ago: that command is gone.
        Assert.False(work.Any(s.Main, Now, Now - 60_000));
    }

    [Fact]
    public void A_running_subagent_is_work_and_a_finished_one_is_not()
    {
        var work = new BackgroundWork();
        var s = new Session();
        File.WriteAllText(Path.Combine(s.Folder, "agent-a1.jsonl"), Json(new
        {
            type = "user", isSidechain = true, timestamp = Iso(Now - 2000), message = new { role = "user", content = "look around" },
        }).ToJsonString() + "\n");
        Assert.True(work.Any(s.Main, Now, 0)); // written seconds ago, nothing says it ended

        File.AppendAllText(Path.Combine(s.Folder, "agent-a1.jsonl"), Json(new
        {
            type = "assistant", isSidechain = true, timestamp = Iso(Now - 1000),
            message = new { id = "m1", model = "claude-haiku-5-5", role = "assistant", stop_reason = "end_turn", content = new object[] { new { type = "text", text = "done" } }, usage = new { input_tokens = 1, output_tokens = 1 } },
        }).ToJsonString() + "\n");
        Assert.False(work.Any(s.Main, Now, 0));
    }
}

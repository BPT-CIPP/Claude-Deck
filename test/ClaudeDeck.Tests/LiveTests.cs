using System.Diagnostics;
using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class LiveTests
{
    private static string RecordFile(int pid) => Path.Combine(Box.ClaudeDir, "sessions", $"{pid}.json");

    /// <summary>A status record as Claude Code 2.1.337 writes it, for a process that is running: this one.</summary>
    private static JsonObject Record(string status, string? waitingFor = null)
    {
        using var me = Process.GetCurrentProcess();
        var record = new JsonObject
        {
            ["pid"] = me.Id, ["sessionId"] = Guid.NewGuid().ToString(), ["cwd"] = @"C:\work\outside", ["kind"] = "interactive",
            ["startedAt"] = Clock.Now(),
            // Text, where the other times are numbers.
            ["procStart"] = me.StartTime.ToFileTimeUtc().ToString(),
            ["name"] = "outside", ["nameSource"] = "derived", ["status"] = status, ["updatedAt"] = Clock.Now(), ["statusUpdatedAt"] = Clock.Now(),
        };
        if (waitingFor is not null) record["waitingFor"] = waitingFor;
        return record;
    }

    [Fact]
    public void A_Claude_started_elsewhere_is_listed_from_its_own_record_with_its_status()
    {
        Box.Use();
        var pid = Environment.ProcessId;
        File.WriteAllText(RecordFile(pid), Record("waiting", "permission to run Bash").ToJsonString());
        try
        {
            var records = Live.ReadSessionRecords();
            Assert.True(records.ContainsKey(pid), "a record whose procStart is text is read");
            Assert.True(Live.IsSameProcess(pid, records[pid].ProcStart), "and names this process by its creation time");
            Assert.False(Live.IsSameProcess(pid, records[pid].ProcStart + 50_000_000), "a pid given to another program since has another creation time");

            using var live = new Live(new TerminalManager(Path.Combine(Box.Root, "terminals-live.json")), new HistoryIndex(Path.Combine(Box.Root, "history-live.json")));
            live.Tick();
            var outside = Assert.Single(live.Sessions, s => s.ClaudePid == pid);
            Assert.Equal(("external", "needs-you", "permission to run Bash", ""), (outside.Kind, outside.Lane, outside.WaitingFor, outside.Name));

            // Hidden when Preferences says so.
            Box.SavePrefs(new JsonObject { ["showExternal"] = false });
            File.WriteAllText(RecordFile(pid), Record("idle").ToJsonString());
            live.Tick();
            Assert.DoesNotContain(live.Sessions, s => s.ClaudePid == pid);
        }
        finally
        {
            Box.SavePrefs(new JsonObject { ["showExternal"] = true });
            File.Delete(RecordFile(pid));
        }
    }

    [Fact]
    public void A_record_left_by_a_process_that_is_gone_is_passed_over()
    {
        Box.Use();
        var gone = 0x3FFFFFFC; // a multiple of four far above any pid Windows hands out
        var record = Record("idle");
        record["pid"] = gone;
        File.WriteAllText(RecordFile(gone), record.ToJsonString());
        try { Assert.False(Live.ReadSessionRecords().ContainsKey(gone)); }
        finally { File.Delete(RecordFile(gone)); }
    }
}

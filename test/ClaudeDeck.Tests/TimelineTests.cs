using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class TimelineTests
{
    /// <summary>
    /// A session of its own for one test: a project folder, a transcript, a backup folder and a
    /// history index, so tests don't depend on each other's order.
    /// </summary>
    private sealed class Session
    {
        public string Sid { get; } = Guid.NewGuid().ToString();
        public string Proj { get; }
        public string Backups { get; }
        public Timeline Timeline { get; }
        private readonly string transcript;
        private readonly HistoryIndex index;

        public Session()
        {
            Box.Use();
            Proj = Path.Combine(Box.Root, $"proj-{Sid[..8]}");
            Directory.CreateDirectory(Proj);
            Backups = Path.Combine(Box.ClaudeDir, "file-history", Sid);
            Directory.CreateDirectory(Backups);
            var dir = Path.Combine(Box.ClaudeDir, "projects", $"C--proj-{Sid[..8]}");
            Directory.CreateDirectory(dir);
            transcript = Path.Combine(dir, $"{Sid}.jsonl");
            index = new HistoryIndex(Path.Combine(Box.Root, $"history-{Sid[..8]}.json"));
            Timeline = new Timeline(index);
        }

        public string File(string name) => Path.Combine(Proj, name);
        public void Backup(string name, string text) => System.IO.File.WriteAllText(Path.Combine(Backups, name), text);
        public void Disk(string name, string text) => System.IO.File.WriteAllText(File(name), text);
        public string Read(string name) => System.IO.File.ReadAllText(File(name));

        public JsonObject Prompt(string uuid, string text, string? timestamp = null)
        {
            var record = new JsonObject { ["type"] = "user", ["uuid"] = uuid, ["sessionId"] = Sid, ["cwd"] = Proj, ["message"] = new JsonObject { ["role"] = "user", ["content"] = text } };
            if (timestamp is not null) record["timestamp"] = timestamp;
            return record;
        }

        public JsonObject Rel(string? backupFileName, int version) => new() { ["backupFileName"] = backupFileName, ["version"] = version, ["realParentDir"] = Proj };

        public JsonObject Snapshot(string messageId, params (string Key, JsonObject Backup)[] files)
        {
            var tracked = new JsonObject();
            foreach (var (key, backup) in files) tracked[key] = backup;
            return new JsonObject { ["type"] = "file-history-snapshot", ["messageId"] = messageId, ["snapshot"] = new JsonObject { ["messageId"] = messageId, ["trackedFileBackups"] = tracked } };
        }

        public JsonObject Delta(string messageId, string trackingPath, JsonObject backup) =>
            new() { ["type"] = "file-history-delta", ["messageId"] = Guid.NewGuid().ToString(), ["snapshotMessageId"] = messageId, ["trackingPath"] = trackingPath, ["backup"] = backup };

        public JsonObject Edit(string tool, string file) => new()
        {
            ["type"] = "assistant", ["cwd"] = Proj,
            ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = $"t-{tool}-{file}", ["name"] = tool, ["input"] = new JsonObject { ["file_path"] = File(file) } }) },
        };

        public void Write(params JsonObject[] records) => WriteText(string.Concat(records.Select(r => r.ToJsonString() + "\n")));

        public void WriteText(string text)
        {
            System.IO.File.WriteAllText(transcript, text);
            index.Refresh();
        }
    }

    private const string A = "aaaaaaaa-0000-4000-8000-000000000001";
    private const string B = "bbbbbbbb-0000-4000-8000-000000000002";

    // A session in the on-disk shape Claude Code writes (claude.exe 2.1.281):
    //   turn A: creates notes.txt, edits app.js ("line2" -> "line2 changed")
    //   turn B: edits app.js again (adds "line3"); notes.txt untouched
    private static Session TwoTurns()
    {
        var s = new Session();
        s.Backup("aaaa@v1", "line1\nline2\n"); // app.js before turn A
        s.Backup("aaaa@v2", "line1\nline2 changed\n"); // app.js before turn B
        s.Backup("bbbb@v2", "hello\n"); // notes.txt before turn B
        s.Disk("app.js", "line1\nline2 changed\nline3\n"); // now
        s.Disk("notes.txt", "hello\n");
        s.Write(
            s.Prompt(A, "Make the notes file", "2026-09-24T10:00:00Z"),
            s.Snapshot(A),
            s.Edit("Write", "notes.txt"),
            s.Delta(A, "notes.txt", s.Rel(null, 1)),
            s.Edit("Edit", "app.js"),
            s.Delta(A, "app.js", s.Rel("aaaa@v1", 1)),
            s.Prompt(B, "Add line3", "2026-09-24T10:05:00Z"),
            s.Snapshot(B, ("notes.txt", s.Rel("bbbb@v2", 2)), ("app.js", s.Rel("aaaa@v2", 2))),
            s.Edit("Edit", "app.js"));
        return s;
    }

    private static List<(string, string)> Preview(Session s, string messageId) =>
        s.Timeline.Restore(s.Sid, messageId, running: false, preview: true).Files.Select(f => (Path.GetFileName(f.Path), f.Action)).ToList();

    [Fact]
    public void Lists_each_turn_with_the_files_it_changed_newest_first()
    {
        var s = TwoTurns();
        var t = s.Timeline.List(s.Sid);
        Assert.True(t.Checkpoints);
        Assert.Equal(s.Proj, t.Cwd);
        Assert.Equal(["Add line3", "Make the notes file"], t.Turns.Select(x => x.Prompt));
        var (b, a) = (t.Turns[0], t.Turns[1]);
        Assert.Equal([("app.js", "edited", 1, 0)], b.Files.Select(f => (f.Rel, f.Change, f.Added, f.Removed))); // turn B only touched app.js
        Assert.Equal([("app.js", "edited", 1, 1), ("notes.txt", "created", 1, 0)], a.Files.Select(f => (f.Rel, f.Change, f.Added, f.Removed)));
        Assert.True(b.Latest);
        Assert.False(a.Latest);
        Assert.Equal((1, 0, 2, 1), (b.Added, b.Removed, a.Added, a.Removed));
        Assert.Equal(DateTimeOffset.Parse("2026-09-24T10:00:00Z").ToUnixTimeMilliseconds(), a.Ts);
        Assert.Equal(s.File("app.js"), b.Files[0].Path); // relative keys resolve to the real file
        Assert.False(t.Running);
        Assert.True(s.Timeline.List(s.Sid, running: true).Running);
    }

    [Fact]
    public void Diffs_show_the_lines_a_turn_changed()
    {
        var s = TwoTurns();
        var d = s.Timeline.Diff(s.Sid, A, "app.js");
        Assert.Equal([" line1", "-line2", "+line2 changed"], d.Hunks[0].Lines.Select(l => l.ToString()));
        Assert.Equal(" line1\n-line2\n+line2 changed", d.Hunks[0].Text);
        // Structured, for a viewer with two line-number gutters.
        Assert.Equal(
            [(DiffKind.Context, 1, 1, "line1"), (DiffKind.Delete, 2, null, "line2"), (DiffKind.Add, null, 2, "line2 changed")],
            d.Hunks[0].Lines.Select(l => (l.Kind, l.OldNumber, l.NewNumber, l.Text)));
        Assert.Equal((1, 1), (d.Added, d.Removed));
        var created = s.Timeline.Diff(s.Sid, A, "notes.txt");
        Assert.Equal(["hello"], created.Hunks[0].Lines.Where(l => l.Kind == DiffKind.Add).Select(l => l.Text));

        Assert.Equal(404, Assert.Throws<UserError>(() => s.Timeline.Diff(s.Sid, A, "other.txt")).Status);
        Assert.Equal(404, Assert.Throws<UserError>(() => s.Timeline.Diff(s.Sid, "", "app.js")).Status);
    }

    [Fact]
    public void Diffs_flag_binary_files_and_missing_checkpoints_instead_of_showing_lines()
    {
        var s = new Session();
        System.IO.File.WriteAllBytes(Path.Combine(s.Backups, "img@v1"), [1, 0, 2]);
        System.IO.File.WriteAllBytes(s.File("img.bin"), [1, 0, 3]);
        s.Disk("lost.txt", "now\n");
        s.Write(
            s.Prompt(A, "Change both"),
            s.Snapshot(A),
            s.Edit("Write", "img.bin"),
            s.Delta(A, "img.bin", s.Rel("img@v1", 1)),
            s.Edit("Write", "lost.txt"),
            s.Delta(A, "lost.txt", s.Rel("gone@v1", 1))); // no such backup file
        var files = s.Timeline.List(s.Sid).Turns[0].Files;
        Assert.Equal([("img.bin", true, false, null), ("lost.txt", false, true, null)], files.Select(f => (f.Rel, f.Binary, f.Unknown, f.Added)));
        Assert.True(s.Timeline.Diff(s.Sid, A, "img.bin") is { Binary: true, Hunks.Count: 0 });
        Assert.True(s.Timeline.Diff(s.Sid, A, "lost.txt") is { Unknown: true, Hunks.Count: 0 });
        // A file whose checkpoint is missing is left alone by a restore.
        Assert.Equal([("img.bin", "restore")], Preview(s, A));
    }

    [Fact]
    public void Restoring_to_before_a_turn_undoes_it_and_everything_after_and_can_be_undone()
    {
        var s = TwoTurns();
        Assert.Equal([("app.js", "restore")], Preview(s, B));
        Assert.Equal([("app.js", "restore"), ("notes.txt", "delete")], Preview(s, A));
        Assert.Equal("line1\nline2 changed\nline3\n", s.Read("app.js")); // a preview touches nothing

        var r = s.Timeline.Restore(s.Sid, A, running: false);
        Assert.Equal(2, r.Restored);
        Assert.Equal([("app.js", "restore"), ("notes.txt", "delete")], r.Files.Select(f => (Path.GetFileName(f.Path), f.Action)));
        Assert.Equal("line1\nline2\n", s.Read("app.js"));
        Assert.False(System.IO.File.Exists(s.File("notes.txt"))); // the file created in turn A is gone
        Assert.Empty(Preview(s, A)); // nothing left to restore
        Assert.Equal((0, null), (s.Timeline.Restore(s.Sid, A, running: false) is var again ? again.Restored : -1, again.UndoId));

        var undone = s.Timeline.Undo(r.UndoId);
        Assert.Equal((2, s.Sid), (undone.Restored, undone.SessionId));
        Assert.Equal("line1\nline2 changed\nline3\n", s.Read("app.js"));
        Assert.Equal("hello\n", s.Read("notes.txt"));
        Assert.Contains("no longer be undone", Assert.Throws<UserError>(() => s.Timeline.Undo(r.UndoId)).Message);
    }

    [Fact]
    public void What_a_restore_overwrites_is_saved_under_rewinds_in_the_shape_the_Node_app_writes()
    {
        var s = TwoTurns();
        var r = s.Timeline.Restore(s.Sid, A, running: false);
        var dir = Path.Combine(Box.DataDir, "rewinds", r.UndoId!);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d-\d\d-\d\d-\d{3}Z-[0-9a-f]{6}$", r.UndoId);
        var manifest = JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(dir, "manifest.json")))!.AsObject();
        Assert.Equal(["id", "sessionId", "messageId", "at", "files"], manifest.Select(p => p.Key));
        Assert.Equal((r.UndoId, s.Sid, A), ((string?)manifest["id"], (string?)manifest["sessionId"], (string?)manifest["messageId"]));
        var files = manifest["files"]!.AsArray().Select(f => f!.AsObject()).ToList();
        Assert.Equal([s.File("app.js"), s.File("notes.txt")], files.Select(f => (string?)f["path"]));
        Assert.Equal(["path", "existed", "blob", "restored"], files[0].Select(p => p.Key));
        Assert.Equal((true, "0.bin"), ((bool)files[0]["existed"]!, (string?)files[0]["blob"]));
        Assert.Equal("line1\nline2 changed\nline3\n", System.IO.File.ReadAllText(Path.Combine(dir, "0.bin")));
        // sha256 of what the restore left, in lower-case hex; null for a file it deleted.
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("line1\nline2\n"u8)).ToLowerInvariant(), (string?)files[0]["restored"]);
        Assert.True(files[1].ContainsKey("restored"));
        Assert.Null(files[1]["restored"]);
        s.Timeline.Undo(r.UndoId);
        Assert.False(Directory.Exists(dir)); // an undone restore's saved copy is forgotten
    }

    [Fact]
    public void A_restore_that_fails_partway_puts_back_the_files_it_already_restored()
    {
        var s = TwoTurns();
        var before = (s.Read("app.js"), s.Read("notes.txt"));
        UserError error;
        // app.js is restored first (sorted by path); deleting notes.txt then fails, because another
        // program has it open (readable, but not to be deleted).
        using (new FileStream(s.File("notes.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            error = Assert.Throws<UserError>(() => s.Timeline.Restore(s.Sid, A, running: false));
        }
        Assert.Equal(409, error.Status);
        Assert.Contains("nothing was restored", error.Message);
        Assert.Contains("Couldn't restore", error.Message);
        Assert.Equal(before, (s.Read("app.js"), s.Read("notes.txt"))); // both files as they were
    }

    [Fact]
    public void Undo_refuses_to_overwrite_a_file_that_changed_after_the_restore()
    {
        var s = TwoTurns();
        var r = s.Timeline.Restore(s.Sid, B, running: false);
        s.Disk("app.js", "kept working on this\n");
        var error = Assert.Throws<UserError>(() => s.Timeline.Undo(r.UndoId));
        Assert.Equal(409, error.Status);
        Assert.Equal($"Undo wasn't done, because {s.File("app.js")} has changed since the restore, and undoing would overwrite that.", error.Message);
        Assert.Equal("kept working on this\n", s.Read("app.js")); // the newer work is untouched
        // Once it's back to what the restore left, Undo works.
        s.Disk("app.js", "line1\nline2 changed\n");
        s.Timeline.Undo(r.UndoId);
        Assert.Equal("line1\nline2 changed\nline3\n", s.Read("app.js"));
    }

    [Fact]
    public void A_file_that_cannot_be_read_stops_the_restore_before_anything_changes()
    {
        var s = TwoTurns();
        // A folder where the file should be: reading it fails with something other than "not found".
        System.IO.File.Delete(s.File("notes.txt"));
        Directory.CreateDirectory(s.File("notes.txt"));
        foreach (var preview in new[] { true, false })
        {
            var error = Assert.Throws<UserError>(() => s.Timeline.Restore(s.Sid, A, running: false, preview));
            Assert.Equal(409, error.Status);
            Assert.Contains("can't read", error.Message);
        }
        Assert.Equal("line1\nline2 changed\nline3\n", s.Read("app.js")); // nothing was written
    }

    [Fact]
    public void Changes_made_outside_Claude_are_marked_and_never_blamed_on_the_latest_turn()
    {
        // x.txt also changes outside Claude's edit tools:
        //   turn 1: Claude creates x.txt ("claude")   then, by hand: "hand"
        //   turn 2: no edits                          then, by hand: "hand 2"
        //   turn 3: no edits                          then, by hand: "hand 3" (on disk now)
        var s = new Session();
        s.Backup("xxxx@v2", "hand\n");
        s.Backup("xxxx@v3", "hand 2\n");
        s.Disk("x.txt", "hand 3\n");
        var (t1, t2, t3) = ("11111111-0000-4000-8000-000000000001", "11111111-0000-4000-8000-000000000002", "11111111-0000-4000-8000-000000000003");
        s.Write(
            s.Prompt(t1, "Make x"),
            s.Snapshot(t1),
            s.Edit("Write", "x.txt"),
            s.Delta(t1, "x.txt", s.Rel(null, 1)),
            s.Prompt(t2, "Just talk"),
            s.Snapshot(t2, ("x.txt", s.Rel("xxxx@v2", 2))),
            s.Prompt(t3, "Talk more"),
            s.Snapshot(t3, ("x.txt", s.Rel("xxxx@v3", 3))));
        var byPrompt = s.Timeline.List(s.Sid).Turns.ToDictionary(x => x.Prompt, x => x.Files.Select(f => (f.Rel, f.Change, f.Outside)).ToList());
        Assert.Equal([("x.txt", "created", false)], byPrompt["Make x"]); // Claude wrote it: its own change
        Assert.Equal([("x.txt", "edited", true)], byPrompt["Just talk"]); // changed between snapshots without an edit tool
        Assert.Empty(byPrompt["Talk more"]); // the latest turn is compared with the disk, so a hand edit is left out
        Assert.Equal(["restore"], s.Timeline.Restore(s.Sid, t3, running: false, preview: true).Files.Select(f => f.Action)); // restoring still puts the file back
    }

    [Fact]
    public void Line_diff_handles_edits_in_the_middle_and_far_apart_changes()
    {
        var a = Enumerable.Range(0, 20).Select(i => $"l{i}").ToList();
        var b = a.ToList();
        b[2] = "X";
        b[17] = "Y";
        var hunks = Timeline.ToHunks(Timeline.DiffLines(a, b));
        Assert.Equal(2, hunks.Count); // far-apart changes get separate hunks
        Assert.Equal([1, 2, 3, null, 4, 5, 6], hunks[0].Lines.Select(l => l.OldNumber));
        Assert.Equal([1, 2, null, 3, 4, 5, 6], hunks[0].Lines.Select(l => l.NewNumber));
        Assert.Equal(['='], Timeline.DiffLines(["a"], ["a"]).Select(o => o.Op));
        Assert.Empty(Timeline.ToHunks(Timeline.DiffLines(["a"], ["a"])));
    }

    [Fact]
    public void The_last_transcript_line_counts_even_without_a_newline_after_it()
    {
        var s = new Session();
        s.Disk("a.txt", "new\n");
        var records = new[] { s.Prompt(A, "Make a"), s.Snapshot(A), s.Edit("Write", "a.txt"), s.Delta(A, "a.txt", s.Rel(null, 1)) };
        s.WriteText(string.Join("\n", records.Select(r => r.ToJsonString()))); // no newline after the delta
        Assert.Equal([("a.txt", "created")], s.Timeline.List(s.Sid).Turns[0].Files.Select(f => (f.Rel, f.Change)));
    }

    [Fact]
    public void A_conversation_running_in_a_terminal_can_be_previewed_but_not_restored()
    {
        var s = TwoTurns();
        var preview = s.Timeline.Restore(s.Sid, A, running: true, preview: true);
        Assert.Equal((true, true, 0, null, 2), (preview.Preview, preview.Running, preview.Restored, preview.UndoId, preview.Files.Count));
        var error = Assert.Throws<UserError>(() => s.Timeline.Restore(s.Sid, A, running: true));
        Assert.Equal((409, "This conversation is open in a terminal. Use /rewind there, or end that session and try again."), (error.Status, error.Message));
        Assert.Equal("line1\nline2 changed\nline3\n", s.Read("app.js")); // nothing was written
        Assert.True(System.IO.File.Exists(s.File("notes.txt")));
    }

    [Fact]
    public void Bad_ids_and_unknown_sessions_and_turns_are_refused()
    {
        var s = TwoTurns();
        Assert.Equal("Invalid session ID.", Assert.Throws<UserError>(() => s.Timeline.List("nope")).Message);
        Assert.Equal("Invalid session ID.", Assert.Throws<UserError>(() => s.Timeline.Diff(@"..\x", A, "app.js")).Message);
        Assert.Equal("Invalid session or turn ID.", Assert.Throws<UserError>(() => s.Timeline.Restore(s.Sid, "nope", running: false)).Message);
        Assert.Equal("Invalid session or turn ID.", Assert.Throws<UserError>(() => s.Timeline.Restore("nope", A, running: false, preview: true)).Message);
        Assert.Equal("Invalid undo id.", Assert.Throws<UserError>(() => s.Timeline.Undo(@"..\..\x")).Message);
        Assert.Equal("Invalid undo id.", Assert.Throws<UserError>(() => s.Timeline.Undo(null)).Message);
        var missing = Assert.Throws<UserError>(() => s.Timeline.List(Guid.NewGuid().ToString()));
        Assert.Equal((404, "No transcript found for that session yet."), (missing.Status, missing.Message));
        var turn = Assert.Throws<UserError>(() => s.Timeline.Restore(s.Sid, Guid.NewGuid().ToString(), running: false));
        Assert.Equal((404, "That turn was not found."), (turn.Status, turn.Message));
    }
}

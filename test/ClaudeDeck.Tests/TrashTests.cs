using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class TrashTests
{
    private static readonly string TrashRoot = Path.Combine(Box.DataDir, "trash");

    /// <summary>A conversation of its own for one test, with everything Claude Code keeps for it.</summary>
    private sealed class Convo
    {
        public string Sid { get; } = Guid.NewGuid().ToString();
        public string Proj { get; }
        public string Transcript { get; }
        public string SideDir { get; }
        public string FileHistory { get; }
        public string SessionEnv { get; }
        public string Text { get; }

        public Convo()
        {
            Box.Use();
            Proj = Path.Combine(Box.ClaudeDir, "projects", $"C--work-{Sid[..8]}");
            Directory.CreateDirectory(Proj);
            Transcript = Path.Combine(Proj, $"{Sid}.jsonl");
            Text = new JsonObject
            {
                ["type"] = "user", ["uuid"] = $"u-{Sid}", ["sessionId"] = Sid, ["cwd"] = @"C:\work", ["timestamp"] = "2026-09-25T10:00:00Z",
                ["message"] = new JsonObject { ["role"] = "user", ["content"] = "Fix the build" },
            }.ToJsonString() + "\n";
            File.WriteAllText(Transcript, Text);
            // The other things Claude Code keeps per conversation.
            SideDir = Path.Combine(Proj, Sid, "tool-results");
            Directory.CreateDirectory(SideDir);
            File.WriteAllText(Path.Combine(SideDir, "r1.txt"), "output");
            FileHistory = Path.Combine(Box.ClaudeDir, "file-history", Sid);
            Directory.CreateDirectory(FileHistory);
            File.WriteAllText(Path.Combine(FileHistory, "abc@v1"), "backup");
            SessionEnv = Path.Combine(Box.ClaudeDir, "session-env", Sid);
            Directory.CreateDirectory(SessionEnv);
        }

        public string[] Items => [Transcript, Path.Combine(Proj, Sid), FileHistory, SessionEnv];

        /// <summary>Every file of the conversation, with its content, to check nothing was lost.</summary>
        public string Snapshot() => string.Join(" | ", new[] { Transcript, Path.Combine(SideDir, "r1.txt"), Path.Combine(FileHistory, "abc@v1") }
            .Select(f => File.Exists(f) ? File.ReadAllText(f) : "(missing)")
            .Append(Directory.Exists(SessionEnv) ? "session-env" : "(missing)"));

        public HistoryIndex Index()
        {
            var index = new HistoryIndex(Path.Combine(Box.Root, $"history-{Sid[..8]}.json"));
            index.Refresh();
            return index;
        }
    }

    private static readonly Trash.FileOps Real = new();

    private static IOException Busy(string path) => new($"The process cannot access the file '{path}' because it is being used by another process.", unchecked((int)0x80070020));

    /// <summary>Runs with the file operations replaced, and puts the real ones back whatever happens.</summary>
    private static void With(Trash.FileOps ops, Action act)
    {
        Trash.Files = ops;
        try { act(); } finally { Trash.Files = Real; }
    }

    // As if the data folder were on another drive: every move is a copy, then removing the original.
    private static void OtherDrive(string from, string to) => throw new Trash.OtherDriveException();

    private static JsonObject ManifestOf(string trashId) => JsonNode.Parse(File.ReadAllText(Path.Combine(TrashRoot, trashId, "manifest.json")))!.AsObject();

    [Fact]
    public void Deleting_moves_everything_kept_for_that_conversation_to_the_trash_and_Undo_puts_it_back()
    {
        var c = new Convo();
        var other = new Convo();
        var history = c.Index();
        Assert.NotNull(history.Get(c.Sid));
        Assert.NotNull(history.Get(other.Sid));

        var (trashId, moved) = Trash.Delete(history, c.Sid, _ => false);
        Assert.Equal(4, moved);
        foreach (var p in c.Items) Assert.False(File.Exists(p) || Directory.Exists(p), $"{p} is gone");
        Assert.True(File.Exists(other.Transcript)); // other conversations are untouched
        Assert.Null(history.Get(c.Sid)); // gone from History
        Assert.NotNull(history.Get(other.Sid));
        Assert.Contains(c.Sid, Trash.TrashedSessionIds());
        // The manifest is the shape the Node app writes, so either app can undo the other's delete.
        var manifest = ManifestOf(trashId);
        Assert.Equal((c.Sid, "Fix the build", @"C:\work"), ((string?)manifest["sessionId"], (string?)manifest["title"], (string?)manifest["cwd"]));
        Assert.InRange((long)manifest["at"]!, Clock.Now() - 60000, Clock.Now());
        Assert.Equal(c.Items.Select((from, i) => $"{from}={i}"), manifest["items"]!.AsArray().Select(it => $"{it!["from"]}={it["name"]}"));
        Assert.DoesNotContain("partial", manifest.ToJsonString());

        var r = Trash.Restore(trashId, history);
        Assert.Equal(new TrashRestoreResult(c.Sid, 4), r);
        Assert.Equal(c.Text, File.ReadAllText(c.Transcript));
        Assert.Equal("output", File.ReadAllText(Path.Combine(c.SideDir, "r1.txt")));
        Assert.Equal("backup", File.ReadAllText(Path.Combine(c.FileHistory, "abc@v1")));
        Assert.True(Directory.Exists(c.SessionEnv));
        Assert.NotNull(history.Get(c.Sid)); // back in History
        Assert.DoesNotContain(c.Sid, Trash.TrashedSessionIds());
        Assert.Contains("no longer in the trash", Assert.Throws<UserError>(() => Trash.Restore(trashId)).Message);
    }

    [Fact]
    public void A_conversation_that_is_open_or_not_in_History_is_not_deleted()
    {
        var c = new Convo();
        var history = c.Index();
        var open = Assert.Throws<UserError>(() => Trash.Delete(history, c.Sid, id => id == c.Sid));
        Assert.Equal(409, open.Status);
        Assert.Contains("open right now", open.Message);
        Assert.Equal(404, Assert.Throws<UserError>(() => Trash.Delete(history, Guid.NewGuid().ToString(), _ => false)).Status);
        Assert.Contains("Invalid session ID", Assert.Throws<UserError>(() => Trash.Delete(history, "nope", _ => false)).Message);
        Assert.All(c.Items, p => Assert.True(File.Exists(p) || Directory.Exists(p)));
        Assert.DoesNotContain(c.Sid, Trash.TrashedSessionIds());
    }

    [Fact]
    public void Undo_will_not_overwrite_something_that_has_appeared_in_the_conversations_place()
    {
        var c = new Convo();
        var (trashId, _) = Trash.TrashSession(c.Sid, c.Transcript);
        File.WriteAllText(c.Transcript, "new");
        var clash = Assert.Throws<UserError>(() => Trash.Restore(trashId));
        Assert.Equal(409, clash.Status);
        Assert.Contains("already exists", clash.Message);
        Assert.Equal("new", File.ReadAllText(c.Transcript));
        Assert.False(Directory.Exists(c.FileHistory)); // nothing was put back
    }

    [Fact]
    public void Only_transcripts_where_Claude_Code_keeps_them_can_be_deleted()
    {
        var c = new Convo();
        var other = new Convo();
        var stray = Path.Combine(Box.Root, $"{c.Sid}.jsonl");
        File.WriteAllText(stray, "x");
        Assert.Contains("not where Claude Code keeps", Assert.Throws<UserError>(() => Trash.TrashSession(c.Sid, stray)).Message);
        Assert.Contains("Invalid session ID", Assert.Throws<UserError>(() => Trash.TrashSession("../../etc", c.Transcript)).Message);
        // The file must be named after the session.
        Assert.Contains("not where Claude Code keeps", Assert.Throws<UserError>(() => Trash.TrashSession(other.Sid, c.Transcript)).Message);
        Assert.True(File.Exists(stray) && File.Exists(c.Transcript));
        // A conversation whose files are all gone already.
        File.Delete(other.Transcript);
        Directory.Delete(Path.Combine(other.Proj, other.Sid), true);
        Directory.Delete(other.FileHistory, true);
        Directory.Delete(other.SessionEnv, true);
        Assert.Equal(404, Assert.Throws<UserError>(() => Trash.TrashSession(other.Sid, other.Transcript)).Status);
    }

    [Fact]
    public void Across_drives_a_delete_copies_everything_then_removes_the_originals()
    {
        var c = new Convo();
        var before = c.Snapshot();
        TrashResult? result = null;
        With(new Trash.FileOps { Rename = OtherDrive }, () => result = Trash.TrashSession(c.Sid, c.Transcript));
        Assert.Equal(4, result!.Moved);
        Assert.All(c.Items, p => Assert.False(File.Exists(p) || Directory.Exists(p)));
        With(new Trash.FileOps { Rename = OtherDrive }, () => Trash.Restore(result.TrashId));
        Assert.Equal(before, c.Snapshot());
    }

    [Fact]
    public void Across_drives_an_original_that_cannot_be_removed_is_put_back_whole_and_nothing_is_lost()
    {
        var c = new Convo();
        var before = c.Snapshot();
        var trashed = Directory.Exists(TrashRoot) ? Directory.GetFileSystemEntries(TrashRoot).Length : 0;
        UserError? error = null;
        With(new Trash.FileOps
        {
            Rename = OtherDrive,
            // Removing the original gets partway (one file gone) before a locked file stops it.
            Remove = p =>
            {
                if (p == c.FileHistory)
                {
                    File.Delete(Path.Combine(c.FileHistory, "abc@v1"));
                    throw Busy(p);
                }
                Real.Remove(p);
            },
        }, () => error = Assert.Throws<UserError>(() => Trash.TrashSession(c.Sid, c.Transcript)));
        Assert.Equal(409, error!.Status);
        Assert.Contains("in use", error.Message);
        Assert.Equal(before, c.Snapshot());
        Assert.Equal(trashed, Directory.GetFileSystemEntries(TrashRoot).Length); // nothing of it is left in the trash
    }

    [Fact]
    public void What_cannot_be_put_back_after_a_failed_delete_stays_in_the_trash_and_Undo_restores_it()
    {
        var c = new Convo();
        var before = c.Snapshot();
        UserError? error = null;
        With(new Trash.FileOps
        {
            Rename = OtherDrive,
            Remove = p =>
            {
                if (p == c.SessionEnv) throw Busy(p);
                Real.Remove(p);
            },
            Copy = (from, to) =>
            {
                if (to == c.Transcript) throw Busy(to);
                Real.Copy(from, to);
            },
        }, () => error = Assert.Throws<UserError>(() => Trash.TrashSession(c.Sid, c.Transcript)));
        Assert.Equal(409, error!.Status);
        Assert.Contains("Nothing is lost", error.Message);
        Assert.False(File.Exists(c.Transcript)); // the transcript could not be put back
        // Kept in the trash with a manifest.
        var kept = Directory.GetDirectories(TrashRoot).Select(Path.GetFileName).Single(name => name!.EndsWith(c.Sid, StringComparison.Ordinal))!;
        Assert.Equal([c.Transcript], ManifestOf(kept)["items"]!.AsArray().Select(it => (string?)it!["from"]));
        Assert.Contains(kept, error.Message);
        Trash.Restore(kept);
        Assert.Equal(before, c.Snapshot());
    }

    [Fact]
    public void An_original_only_partly_removed_is_noted_and_Undo_copies_over_what_is_left()
    {
        var c = new Convo();
        var before = c.Snapshot();
        // The file-history folder loses one file, then can't be removed; and its copy can't be put
        // back over what's left of it. The items before it go back whole.
        With(new Trash.FileOps
        {
            Rename = OtherDrive,
            Remove = p =>
            {
                if (p == c.FileHistory)
                {
                    File.Delete(Path.Combine(c.FileHistory, "abc@v1"));
                    throw Busy(p);
                }
                Real.Remove(p);
            },
            Copy = (from, to) =>
            {
                if (to == c.FileHistory) throw Busy(to);
                Real.Copy(from, to);
            },
        }, () => Assert.Contains("Nothing is lost", Assert.Throws<UserError>(() => Trash.TrashSession(c.Sid, c.Transcript)).Message));
        Assert.True(File.Exists(c.Transcript)); // put back
        Assert.True(Directory.Exists(c.FileHistory) && !File.Exists(Path.Combine(c.FileHistory, "abc@v1"))); // what's left of it
        var kept = Directory.GetDirectories(TrashRoot).Select(Path.GetFileName).Single(name => name!.EndsWith(c.Sid, StringComparison.Ordinal))!;
        var items = ManifestOf(kept)["items"]!.AsArray();
        Assert.Equal([(c.FileHistory, true)], items.Select(it => ((string)it!["from"]!, (bool?)it["partial"] == true)));
        // What's left of the original is in the way, and Undo still finishes.
        Trash.Restore(kept);
        Assert.Equal(before, c.Snapshot());
        Assert.False(Directory.Exists(Path.Combine(TrashRoot, kept)));
    }

    [Fact]
    public void An_Undo_that_fails_partway_can_be_tried_again_and_finishes()
    {
        var c = new Convo();
        var before = c.Snapshot();
        var (trashId, _) = Trash.TrashSession(c.Sid, c.Transcript);
        var dir = Path.Combine(TrashRoot, trashId);
        UserError? error = null;
        With(new Trash.FileOps
        {
            Rename = (from, to) =>
            {
                if (from == Path.Combine(dir, "2")) throw Busy(from);
                Real.Rename(from, to);
            },
        }, () => error = Assert.Throws<UserError>(() => Trash.Restore(trashId)));
        Assert.Equal(409, error!.Status);
        Assert.Contains("try Undo again", error.Message);
        Assert.Contains("in use", error.Message);
        Assert.True(File.Exists(c.Transcript)); // the first items are back
        Assert.Equal(2, ManifestOf(trashId)["items"]!.AsArray().Count); // the manifest lists what is still to go
        Trash.Restore(trashId);
        Assert.Equal(before, c.Snapshot());
        foreach (var bad in new string?[] { "..", ".", "", null, @"a\b", "a/b", ".hidden" })
            Assert.Contains("Invalid trash ID", Assert.Throws<UserError>(() => Trash.Restore(bad)).Message);
    }

    [Fact]
    public void The_trash_is_emptied_of_conversations_deleted_more_than_30_days_ago()
    {
        var c = new Convo();
        var (trashId, _) = Trash.TrashSession(c.Sid, c.Transcript);
        var dir = Path.Combine(TrashRoot, trashId);
        // One with no manifest goes by when its folder was last written.
        var bare = Path.Combine(TrashRoot, $"bare-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bare);
        Assert.Equal(0, Trash.PurgeOld());
        Assert.Equal(0, Trash.PurgeOld(Clock.Now() + 29L * 86400000));
        Assert.True(Directory.Exists(dir) && Directory.Exists(bare));
        var inTrash = Directory.GetFileSystemEntries(TrashRoot).Length;
        Assert.True(inTrash >= 2);
        Assert.Equal(inTrash, Trash.PurgeOld(Clock.Now() + 31L * 86400000));
        Assert.False(Directory.Exists(dir) || Directory.Exists(bare));
        Assert.Empty(Trash.TrashedSessionIds());
    }
}

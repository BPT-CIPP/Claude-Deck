using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

public enum DiffKind { Context, Add, Delete }

/// <summary>
/// One line of a diff. OldNumber is the line's number in the earlier version (null for an added
/// line), NewNumber its number in the later one (null for a removed line), so a viewer can draw
/// both gutters.
/// </summary>
public sealed record DiffLine(DiffKind Kind, int? OldNumber, int? NewNumber, string Text)
{
    /// <summary>The unified-diff marker: a space, + or -.</summary>
    public char Marker => Kind switch { DiffKind.Add => '+', DiffKind.Delete => '-', _ => ' ' };

    /// <summary>The line as unified-diff text: its marker, then its text.</summary>
    public override string ToString() => $"{Marker}{Text}";
}

/// <summary>A run of changed lines with up to three unchanged lines around it.</summary>
public sealed record DiffHunk(IReadOnlyList<DiffLine> Lines)
{
    /// <summary>The hunk as unified-diff text, one line per row.</summary>
    public string Text => string.Join('\n', Lines);
}

/// <summary>
/// One file's diff for a turn. Hunks is empty, with the reason flagged, when a checkpoint is
/// missing (Unknown), the file is binary, or it is too large to diff.
/// </summary>
public sealed record FileDiff(string Path, IReadOnlyList<DiffHunk> Hunks, int? Added = null, int? Removed = null, bool Unknown = false, bool Binary = false, bool Large = false);

/// <summary>
/// A file one turn changed. Change is "created", "edited" or "deleted". Outside marks a change
/// made without Claude's edit tools; Unknown a missing checkpoint. Added and Removed are null
/// when the lines can't be counted (binary, too large, checkpoint missing).
/// </summary>
public sealed record TimelineFile(string Key, string Path, string Rel, string Change, bool Binary, bool Large, bool Outside, bool Unknown, int? Added, int? Removed);

public sealed record TimelineTurn(string MessageId, string Prompt, long? Ts, bool Latest, IReadOnlyList<TimelineFile> Files, int Added, int Removed);

/// <summary>Turns are newest first. Running is what the caller said about the conversation.</summary>
public sealed record TimelineView(string SessionId, string? Cwd, IReadOnlyList<TimelineTurn> Turns, bool Checkpoints, bool Running);

/// <summary>Action is "restore", "recreate" (the file is gone now) or "delete" (it didn't exist then).</summary>
public sealed record RestoreFile(string Path, string Action);

/// <summary>
/// What a restore did, or for a preview what it would do (Restored 0, UndoId null, nothing
/// touched).
/// </summary>
public sealed record RestoreResult(int Restored, string? UndoId, IReadOnlyList<RestoreFile> Files, bool Preview = false, bool Running = false);

public sealed record UndoResult(int Restored, string? SessionId);

/// <summary>
/// Change timeline: the files each turn of a session changed, with diffs, and restoring files to
/// how they were before a turn. Built on Claude Code's own file checkpoints (what /rewind uses):
///
///   transcript  file-history-snapshot  { messageId: prompt uuid, snapshot.trackedFileBackups:
///                                         { path: { backupFileName | null, version, realParentDir } } }
///               file-history-delta     { snapshotMessageId: prompt uuid, trackingPath, backup }
///   claudeDir/file-history/sessionId/backupFileName   file contents at that version
///
/// A prompt's snapshot holds each tracked file as it was when that prompt was sent; a delta marks a
/// file first touched during that prompt's turn (backup null = the file didn't exist yet). So a
/// turn's changes are its snapshot vs. the next prompt's snapshot, or vs. the disk for the latest
/// turn. Paths inside the session folder are stored relative; realParentDir resolves them.
/// Verified against claude.exe 2.1.281. Only changes made with Claude's edit tools are tracked.
/// </summary>
public sealed partial class Timeline(HistoryIndex history)
{
    private const int MaxDiffBytes = 4 * 1024 * 1024;
    private const long MaxLcsCells = 4_000_000;
    private const int Context = 3;
    private const int MaxUndo = 20;

    [GeneratedRegex("^[A-Za-z0-9._@-]+$")]
    private static partial Regex BackupName();

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex UndoId();

    // Tools whose file changes Claude Code checkpoints, and the input field naming the file.
    private static readonly Dictionary<string, string> EditTools = new()
    {
        ["Write"] = "file_path", ["Edit"] = "file_path", ["MultiEdit"] = "file_path", ["NotebookEdit"] = "notebook_path",
    };

    /// <summary>A file's contents: there (Bytes), not there (Missing), or not known (a backup that is missing, a file that can't be read).</summary>
    private readonly struct Blob
    {
        public byte[]? Bytes { get; private init; }
        public bool Unknown { get; private init; }
        public bool Missing => Bytes is null && !Unknown;
        public int Length => Bytes?.Length ?? 0;

        public static readonly Blob None = default;
        public static readonly Blob NotKnown = new() { Unknown = true };
        public static Blob Of(byte[] bytes) => new() { Bytes = bytes };
    }

    /// <summary>A checkpoint entry. Name null = the file didn't exist; Valid false = a name that isn't a string.</summary>
    private sealed record Backup(string? Name, bool Valid, string? RealParentDir);

    private sealed class Snapshot(string messageId)
    {
        public string MessageId { get; } = messageId;
        public List<string> Keys { get; } = []; // in the order the transcript named them
        public Dictionary<string, Backup?> Backups { get; } = [];

        public void Set(string key, Backup? backup)
        {
            if (!Backups.ContainsKey(key)) Keys.Add(key);
            Backups[key] = backup;
        }
    }

    private sealed class FirstTracked
    {
        public List<string> Keys { get; } = [];
        public Dictionary<string, Backup> Backups { get; } = [];
    }

    private sealed class Model
    {
        public string Stamp = "";
        public Dictionary<string, (string Text, long? Ts)> Prompts { get; } = [];
        public List<Snapshot> Snapshots { get; } = []; // in transcript order
        public Dictionary<string, FirstTracked> Deltas { get; } = []; // snapshotMessageId -> files first tracked in that turn
        public Dictionary<string, HashSet<string>> Touched { get; } = []; // prompt uuid -> lower-case absolute paths edit tools wrote
        public string? Cwd;
        public List<Snapshot> Turns = [];
        public Dictionary<int, TimelineTurn> Rows { get; } = [];
    }

    private sealed record TurnFile(string Key, string Path, Blob Before, Blob After, bool Outside);

    private sealed record PlanAction(string Path, string Action, byte[]? Content);

    private readonly object sync = new();
    private readonly Dictionary<string, Model> cache = []; // sessionId -> the parsed transcript
    private readonly List<string> cacheOrder = [];
    private readonly Dictionary<string, (int Added, int Removed)> counts = []; // hash of a before/after pair, so diffs aren't redone
    private readonly Queue<string> countOrder = new();

    private static string? Text(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Flag(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static Backup? ReadBackup(JsonElement b)
    {
        if (b.ValueKind != JsonValueKind.Object) return null;
        var hasName = b.TryGetProperty("backupFileName", out var name) && name.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
        return new Backup(hasName && name.ValueKind == JsonValueKind.String ? name.GetString() : null, !hasName || name.ValueKind == JsonValueKind.String, Text(b, "realParentDir"));
    }

    /// <summary>As Node's path.isAbsolute on Windows: starts with a separator, or a drive letter, a colon and a separator.</summary>
    private static bool IsAbsolute(string p)
    {
        static bool Sep(char c) => c is '\\' or '/';
        if (p.Length == 0) return false;
        if (Sep(p[0])) return true;
        return p.Length > 2 && char.IsAsciiLetter(p[0]) && p[1] == ':' && Sep(p[2]);
    }

    /// <summary>Joins and tidies two path parts ("." and ".." resolved, one kind of separator), as Node's path.join does.</summary>
    private static string Join(string first, string second)
    {
        var joined = first == "" ? second : $"{first}\\{second}";
        if (IsAbsolute(joined))
        {
            try { return Path.GetFullPath(joined); } catch { /* not a path Windows accepts; used as it is */ }
        }
        return joined.Replace('/', '\\');
    }

    private static string ResolveKey(string key, Backup? backup, string? cwd)
    {
        if (IsAbsolute(key)) return key;
        if (!string.IsNullOrEmpty(backup?.RealParentDir)) return Join(backup.RealParentDir, Path.GetFileName(key));
        return Join(cwd ?? "", key);
    }

    private static Model ParseTranscript(string file, long size)
    {
        var model = new Model();
        var byId = new Dictionary<string, Snapshot>();
        string? current = null; // the prompt whose turn the following records belong to
        var read = (Action<JsonElement> onRecord) =>
        {
            var end = History.ReadRecords(file, 0, size, onRecord);
            if (end >= size) return;
            // A last line with no newline after it is read too, as the Node app does.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Position = end;
            var tail = new byte[size - end];
            stream.ReadExactly(tail);
            try
            {
                using var doc = JsonDocument.Parse(tail);
                onRecord(doc.RootElement);
            }
            catch (JsonException) { /* a line that isn't JSON is skipped */ }
        };
        read(r =>
        {
            if (r.ValueKind != JsonValueKind.Object) return;
            var recordCwd = Text(r, "cwd");
            if (string.IsNullOrEmpty(model.Cwd) && recordCwd is not null) model.Cwd = recordCwd;
            var type = Text(r, "type");
            var hasMessage = r.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object;
            if (type == "user" && !Flag(r, "isMeta") && !Flag(r, "isSidechain") && Text(r, "uuid") is { Length: > 0 } uuid)
            {
                if (hasMessage && History.PromptText(message) is { } text)
                {
                    long? ts = Text(r, "timestamp") is { } stamp && DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUnixTimeMilliseconds() : null;
                    model.Prompts[uuid] = (text, ts);
                    current = uuid;
                }
            }
            else if (type == "assistant" && current is not null && hasMessage && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                // Includes subagent (sidechain) calls: they belong to the turn that started them.
                foreach (var b in content.EnumerateArray())
                {
                    if (Text(b, "type") != "tool_use" || Text(b, "name") is not { } tool || !EditTools.TryGetValue(tool, out var field)) continue;
                    if (!b.TryGetProperty("input", out var input) || Text(input, field) is not { Length: > 0 } p) continue;
                    string full;
                    try
                    {
                        var from = !string.IsNullOrEmpty(recordCwd) ? recordCwd : model.Cwd ?? "";
                        full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(from == "" ? p : Path.Combine(from, p)));
                    }
                    catch { continue; } // not a path Windows accepts
                    if (!model.Touched.TryGetValue(current, out var set)) model.Touched[current] = set = [];
                    set.Add(full.ToLowerInvariant());
                }
            }
            else if (type == "file-history-snapshot" && r.TryGetProperty("snapshot", out var snapshot) && snapshot.ValueKind == JsonValueKind.Object)
            {
                var messageId = Text(r, "messageId") ?? "";
                // Later records for the same prompt update its snapshot.
                if (!byId.TryGetValue(messageId, out var s))
                {
                    byId[messageId] = s = new Snapshot(messageId);
                    model.Snapshots.Add(s);
                }
                if (snapshot.TryGetProperty("trackedFileBackups", out var backups) && backups.ValueKind == JsonValueKind.Object)
                    foreach (var entry in backups.EnumerateObject()) s.Set(entry.Name, ReadBackup(entry.Value));
            }
            else if (type == "file-history-delta" && Text(r, "snapshotMessageId") is { Length: > 0 } snapshotId && Text(r, "trackingPath") is { Length: > 0 } trackingPath)
            {
                if (!model.Deltas.TryGetValue(snapshotId, out var first)) model.Deltas[snapshotId] = first = new FirstTracked();
                if (first.Backups.ContainsKey(trackingPath)) return;
                first.Keys.Add(trackingPath);
                first.Backups[trackingPath] = (r.TryGetProperty("backup", out var backup) ? ReadBackup(backup) : null) ?? new Backup(null, true, null);
            }
        });
        // Turns are the prompts that have a snapshot, in order.
        model.Turns = model.Snapshots.Where(s => model.Prompts.ContainsKey(s.MessageId) || model.Deltas.ContainsKey(s.MessageId)).ToList();
        return model;
    }

    // Reads the way Node does: other programs may have the file open for writing.
    private static byte[] ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static Blob BackupContent(string sessionId, Backup? backup)
    {
        if (backup is null || (backup.Valid && backup.Name is null)) return Blob.None;
        if (!backup.Valid || !BackupName().IsMatch(backup.Name!)) return Blob.NotKnown;
        try { return Blob.Of(ReadShared(Path.Combine(DeckPaths.ClaudeDir(), "file-history", sessionId, backup.Name!))); }
        catch { return Blob.NotKnown; }
    }

    private static Blob DiskContent(string file)
    {
        try { return Blob.Of(ReadShared(file)); }
        catch (FileNotFoundException) { return Blob.None; }
        catch (DirectoryNotFoundException) { return Blob.None; }
        catch { return Blob.NotKnown; }
    }

    // A file the restore would change but can't read (locked, a folder, no permission) is never
    // overwritten blind, and can't be saved for Undo: the restore stops before touching anything.
    private static Blob Readable(string file)
    {
        var now = DiskContent(file);
        if (now.Unknown) throw new UserError($"Claude Deck can't read {file} (it may be open in another program, or not a file), so nothing was restored. Close it and try again.", 409);
        return now;
    }

    private static string? HashOf(Blob blob) => blob.Bytes is null ? null : Convert.ToHexString(SHA256.HashData(blob.Bytes)).ToLowerInvariant();

    private static bool SameContent(Blob a, Blob b)
    {
        if (a.Missing || b.Missing) return a.Missing && b.Missing;
        if (a.Unknown || b.Unknown) return false;
        return a.Bytes.AsSpan().SequenceEqual(b.Bytes);
    }

    // A zero byte in the first 8000 bytes marks a binary file.
    private static bool IsBinary(Blob blob) => blob.Bytes is { } bytes && bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).Contains((byte)0);

    // A final newline ends the last line; it doesn't start an empty one.
    private static List<string> ToLines(Blob blob)
    {
        if (blob.Bytes is not { Length: > 0 } bytes) return [];
        var lines = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n").Split('\n').ToList();
        if (lines[^1] == "") lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>
    /// Line diff: trims the common start and end, then a longest-common-subsequence table for the
    /// middle. Very large middles fall back to "all removed, all added" (correct, just not minimal).
    /// Each step is '=' (in both), '-' (only in a) or '+' (only in b), with the line.
    /// </summary>
    public static List<(char Op, string Text)> DiffLines(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var start = 0;
        while (start < a.Count && start < b.Count && a[start] == b[start]) start++;
        var endA = a.Count;
        var endB = b.Count;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        var ops = new List<(char, string)>();
        for (var k = 0; k < start; k++) ops.Add(('=', a[k]));
        var n = endA - start;
        var m = endB - start;
        if ((long)n * m > MaxLcsCells || n > 65000 || m > 65000)
        {
            for (var k = start; k < endA; k++) ops.Add(('-', a[k]));
            for (var k = start; k < endB; k++) ops.Add(('+', b[k]));
        }
        else
        {
            var w = m + 1;
            var t = new ushort[(n + 1) * w];
            for (var x = n - 1; x >= 0; x--)
            {
                for (var y = m - 1; y >= 0; y--)
                {
                    t[x * w + y] = a[start + x] == b[start + y] ? (ushort)(t[(x + 1) * w + y + 1] + 1) : Math.Max(t[(x + 1) * w + y], t[x * w + y + 1]);
                }
            }
            var i = 0;
            var j = 0;
            while (i < n && j < m)
            {
                if (a[start + i] == b[start + j]) { ops.Add(('=', a[start + i])); i++; j++; }
                else if (t[(i + 1) * w + j] >= t[i * w + j + 1]) { ops.Add(('-', a[start + i])); i++; }
                else { ops.Add(('+', b[start + j])); j++; }
            }
            for (; i < n; i++) ops.Add(('-', a[start + i]));
            for (; j < m; j++) ops.Add(('+', b[start + j]));
        }
        for (var k = endA; k < a.Count; k++) ops.Add(('=', a[k]));
        return ops;
    }

    private static (int Added, int Removed) CountOps(List<(char Op, string Text)> ops)
    {
        var added = 0;
        var removed = 0;
        foreach (var (op, _) in ops) { if (op == '+') added++; else if (op == '-') removed++; }
        return (added, removed);
    }

    /// <summary>Unified-diff hunks with line numbers, for display.</summary>
    public static List<DiffHunk> ToHunks(IReadOnlyList<(char Op, string Text)> ops)
    {
        var rows = new List<DiffLine>(ops.Count);
        var oldNo = 1;
        var newNo = 1;
        foreach (var (op, s) in ops)
        {
            rows.Add(new DiffLine(op == '+' ? DiffKind.Add : op == '-' ? DiffKind.Delete : DiffKind.Context, op == '+' ? null : oldNo, op == '-' ? null : newNo, s));
            if (op != '+') oldNo++;
            if (op != '-') newNo++;
        }
        // Changes closer together than two context blocks share a hunk.
        var hunks = new List<DiffHunk>();
        var start = -1;
        var end = -1;
        void Flush()
        {
            var from = Math.Max(0, start - Context);
            hunks.Add(new DiffHunk(rows.GetRange(from, Math.Min(rows.Count, end + Context + 1) - from)));
        }
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Kind == DiffKind.Context) continue;
            if (start == -1) { start = i; end = i; }
            else if (i - end <= Context * 2 + 1) end = i;
            else { Flush(); start = i; end = i; }
        }
        if (start != -1) Flush();
        return hunks;
    }

    // Lines added and removed between two versions of a file. The line diff is the slow part of
    // listing a timeline, so its result is kept by content.
    private (int Added, int Removed) Count(Blob before, Blob after)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(before.Bytes ?? []);
        hash.AppendData([0]);
        hash.AppendData(after.Bytes ?? []);
        var key = Convert.ToHexString(hash.GetHashAndReset());
        if (counts.TryGetValue(key, out var c)) return c;
        c = CountOps(DiffLines(ToLines(before), ToLines(after)));
        counts[key] = c;
        countOrder.Enqueue(key);
        if (counts.Count > 5000) counts.Remove(countOrder.Dequeue());
        return c;
    }

    private void Forget(string? sessionId)
    {
        if (sessionId is null) return;
        cache.Remove(sessionId);
        cacheOrder.Remove(sessionId);
    }

    private Model ModelFor(string sessionId)
    {
        var file = history.FileFor(sessionId) ?? throw new UserError("No transcript found for that session yet.", 404);
        var info = new FileInfo(file);
        // Deleted since the history index last looked.
        if (!info.Exists) throw new UserError("No transcript found for that session yet.", 404);
        var stamp = $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        if (cache.TryGetValue(sessionId, out var hit) && hit.Stamp == stamp) return hit;
        var model = ParseTranscript(file, info.Length);
        model.Stamp = stamp;
        if (!cache.ContainsKey(sessionId)) cacheOrder.Add(sessionId);
        cache[sessionId] = model;
        if (cache.Count > 20) Forget(cacheOrder[0]);
        return model;
    }

    private static int TurnIndex(Model model, string messageId)
    {
        var index = model.Turns.FindIndex(t => t.MessageId == messageId);
        if (index == -1) throw new UserError("That turn was not found.", 404);
        return index;
    }

    // The files one turn changed, with their contents before and after.
    // Snapshots record file states, not who changed them, so a file only counts as Claude's change
    // when an edit tool wrote it during the turn. A difference with no such edit (a manual change, a
    // restore) is marked Outside, and left out for the latest turn, which is compared with the disk.
    private static List<TurnFile> TurnFiles(string sessionId, Model model, int index)
    {
        var snap = model.Turns[index];
        var next = index + 1 < model.Turns.Count ? model.Turns[index + 1] : null;
        var firstTracked = model.Deltas.GetValueOrDefault(snap.MessageId) ?? new FirstTracked();
        var edited = model.Touched.GetValueOrDefault(snap.MessageId) ?? [];
        var files = new List<TurnFile>();
        foreach (var key in snap.Keys.Concat(firstTracked.Keys.Where(k => !snap.Backups.ContainsKey(k))))
        {
            var inSnapshot = snap.Backups.TryGetValue(key, out var beforeBackup);
            if (!inSnapshot) beforeBackup = firstTracked.Backups[key];
            var abs = ResolveKey(key, beforeBackup, model.Cwd);
            var afterBackup = next?.Backups.GetValueOrDefault(key);
            if (afterBackup is not null && beforeBackup is not null && afterBackup.Name == beforeBackup.Name && afterBackup.Valid == beforeBackup.Valid && inSnapshot) continue;
            var before = BackupContent(sessionId, beforeBackup);
            var after = afterBackup is not null ? BackupContent(sessionId, afterBackup) : next is not null ? Blob.NotKnown : DiskContent(abs);
            if (after.Unknown && next is not null) continue; // not re-snapshotted: unchanged in this turn
            if (SameContent(before, after)) continue;
            var outside = !edited.Contains(abs.ToLowerInvariant()) && !firstTracked.Backups.ContainsKey(key);
            if (outside && next is null) continue;
            files.Add(new TurnFile(key, abs, before, after, outside));
        }
        return files.OrderBy(f => f.Path, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>
    /// The turns that changed files, newest first, with each file's status and line counts.
    /// `running` (is this conversation open in a terminal right now) is passed through for the view.
    /// </summary>
    public TimelineView List(string sessionId, bool running = false)
    {
        if (!Launch.Uuid().IsMatch(sessionId ?? "")) throw new UserError("Invalid session ID.");
        history.RefreshIfOlderThan(1000);
        lock (sync)
        {
            var model = ModelFor(sessionId!);
            // A turn's row means reading every backup it touched; the model is kept while the transcript
            // is unchanged, so rows are kept with it. The latest turn is compared with the disk, which
            // can change without the transcript, so it's always worked out afresh.
            var latest = model.Turns.Count - 1;
            var turns = new List<TimelineTurn>();
            for (var i = 0; i < model.Turns.Count; i++)
            {
                if (i != latest && model.Rows.TryGetValue(i, out var kept))
                {
                    turns.Add(kept);
                    continue;
                }
                var snap = model.Turns[i];
                var files = TurnFiles(sessionId!, model, i).Select(f =>
                {
                    var binary = IsBinary(f.Before) || IsBinary(f.After);
                    var large = !binary && (long)f.Before.Length + f.After.Length > MaxDiffBytes;
                    var unknown = f.Before.Unknown || f.After.Unknown;
                    (int Added, int Removed)? lines = binary || large || unknown ? null : Count(f.Before, f.After);
                    var change = f.Before.Missing ? "created" : f.After.Missing ? "deleted" : "edited";
                    var inside = !string.IsNullOrEmpty(model.Cwd) && f.Path.ToLowerInvariant().StartsWith(model.Cwd.ToLowerInvariant() + Path.DirectorySeparatorChar, StringComparison.Ordinal);
                    return new TimelineFile(f.Key, f.Path, inside ? Path.GetRelativePath(model.Cwd!, f.Path) : f.Path, change, binary, large, f.Outside, unknown, lines?.Added, lines?.Removed);
                }).ToList();
                var hasPrompt = model.Prompts.TryGetValue(snap.MessageId, out var prompt);
                var row = new TimelineTurn(snap.MessageId, hasPrompt ? History.Clip(prompt.Text, 400) : "(prompt not found)", hasPrompt ? prompt.Ts : null, i == latest, files, files.Sum(f => f.Added ?? 0), files.Sum(f => f.Removed ?? 0));
                if (i != latest) model.Rows[i] = row;
                turns.Add(row);
            }
            turns.Reverse();
            return new TimelineView(sessionId!, model.Cwd, turns, model.Snapshots.Count > 0, running);
        }
    }

    /// <summary>One file's diff for one turn: `messageId` is the turn's, `key` the file's Key from List.</summary>
    public FileDiff Diff(string sessionId, string messageId, string key)
    {
        if (!Launch.Uuid().IsMatch(sessionId ?? "")) throw new UserError("Invalid session ID.");
        history.RefreshIfOlderThan(1000);
        lock (sync)
        {
            var model = ModelFor(sessionId!);
            var index = TurnIndex(model, messageId ?? "");
            var f = TurnFiles(sessionId!, model, index).Find(x => x.Key == key) ?? throw new UserError("That file did not change in this turn.", 404);
            if (f.Before.Unknown || f.After.Unknown) return new FileDiff(f.Path, [], Unknown: true);
            if (IsBinary(f.Before) || IsBinary(f.After)) return new FileDiff(f.Path, [], Binary: true);
            if ((long)f.Before.Length + f.After.Length > MaxDiffBytes) return new FileDiff(f.Path, [], Large: true);
            var ops = DiffLines(ToLines(f.Before), ToLines(f.After));
            var (added, removed) = CountOps(ops);
            return new FileDiff(f.Path, ToHunks(ops), added, removed);
        }
    }

    // What restoring to "before this turn" does: every file tracked from that turn on goes back to
    // its content when the turn's prompt was sent (files that didn't exist yet are deleted).
    private List<PlanAction> Plan(string sessionId, string messageId)
    {
        var model = ModelFor(sessionId);
        var index = TurnIndex(model, messageId);
        var target = new List<(string Key, Backup? Backup)>(); // the state of each file before the turn
        var seen = new HashSet<string>();
        void Want(string key, Backup? backup)
        {
            if (seen.Add(key)) target.Add((key, backup));
        }
        foreach (var key in model.Turns[index].Keys) Want(key, model.Turns[index].Backups[key]);
        for (var i = index; i < model.Turns.Count; i++)
        {
            var snap = model.Turns[i];
            if (model.Deltas.TryGetValue(snap.MessageId, out var first)) foreach (var key in first.Keys) Want(key, first.Backups[key]);
            foreach (var key in snap.Keys) Want(key, snap.Backups[key]); // tracked later, state at first sight
        }
        var actions = new List<PlanAction>();
        foreach (var (key, backup) in target)
        {
            var abs = ResolveKey(key, backup, model.Cwd);
            var want = BackupContent(sessionId, backup);
            if (want.Unknown) continue; // backup missing: leave the file alone
            var now = Readable(abs);
            if (SameContent(want, now)) continue;
            actions.Add(new PlanAction(abs, want.Missing ? "delete" : now.Missing ? "recreate" : "restore", want.Bytes));
        }
        return actions.OrderBy(a => a.Path, StringComparer.CurrentCulture).ToList();
    }

    private static string RewindsDir() => Path.Combine(DeckPaths.DataDir(), "rewinds");

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static JsonObject? ReadManifest(string undoId) => JsonFiles.ReadNode(Path.Combine(RewindsDir(), undoId, "manifest.json")) as JsonObject;

    private static IEnumerable<JsonObject> ManifestFiles(JsonObject manifest) => (manifest["files"] as JsonArray ?? []).OfType<JsonObject>();

    private static void WriteManifest(string undoId, JsonObject manifest) =>
        JsonFiles.WriteTextAtomic(Path.Combine(RewindsDir(), undoId, "manifest.json"), manifest.ToJsonString(JsonFiles.Options));

    // Save the current versions of these files so a restore can be undone.
    private static string SaveUndo(string sessionId, string messageId, IReadOnlyList<string> filePaths)
    {
        var now = Clock.Now();
        var id = $"{DateTimeOffset.FromUnixTimeMilliseconds(now).UtcDateTime.ToString("yyyy-MM-dd'T'HH-mm-ss-fff'Z'", CultureInfo.InvariantCulture)}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}";
        var dir = Path.Combine(RewindsDir(), id);
        Directory.CreateDirectory(dir);
        var files = new JsonArray();
        for (var i = 0; i < filePaths.Count; i++)
        {
            var current = Readable(filePaths[i]);
            if (current.Bytes is not null) File.WriteAllBytes(Path.Combine(dir, $"{i}.bin"), current.Bytes);
            files.Add(new JsonObject { ["path"] = filePaths[i], ["existed"] = !current.Missing, ["blob"] = current.Bytes is not null ? $"{i}.bin" : null });
        }
        WriteManifest(id, new JsonObject { ["id"] = id, ["sessionId"] = sessionId, ["messageId"] = messageId, ["at"] = now, ["files"] = files });
        // Keep the most recent restores only.
        var all = Directory.GetFileSystemEntries(RewindsDir()).OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();
        foreach (var old in all.Take(Math.Max(0, all.Count - MaxUndo)))
        {
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
            else File.Delete(old);
        }
        return id;
    }

    // After a restore: what each file now holds, so Undo can tell whether it has changed since.
    private static void MarkRestored(string undoId)
    {
        if (ReadManifest(undoId) is not { } manifest) return;
        foreach (var f in ManifestFiles(manifest))
        {
            var now = DiskContent(Str(f["path"]) ?? "");
            if (now.Unknown) f.Remove("restored");
            else f["restored"] = HashOf(now);
        }
        WriteManifest(undoId, manifest);
    }

    private static void WriteFile(string file, byte[] content)
    {
        if (Path.GetDirectoryName(file) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        File.WriteAllBytes(file, content);
    }

    // Gone already is fine; anything else that stops the delete is an error.
    private static void DeleteFile(string file)
    {
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { /* its folder is gone, so the file is */ }
    }

    // Restore from the checkpoints directly. If a file can't be written, the ones already restored
    // go back as they were, so nothing is left half restored.
    private RestoreResult RestoreFiles(string sessionId, string messageId, List<PlanAction> actions)
    {
        if (actions.Count == 0) return new RestoreResult(0, null, []);
        var undoId = SaveUndo(sessionId, messageId, actions.Select(a => a.Path).ToList());
        var done = new List<string>();
        foreach (var a in actions)
        {
            try
            {
                if (a.Content is null) DeleteFile(a.Path);
                else WriteFile(a.Path, a.Content);
            }
            catch (Exception err)
            {
                Forget(sessionId);
                try { PutBack(undoId, done); }
                catch
                {
                    throw new UserError($"Couldn't restore {a.Path} ({err.Message}), and couldn't put back the files already restored. Their earlier versions are in {Path.Combine(RewindsDir(), undoId)}.", 409);
                }
                throw new UserError($"Couldn't restore {a.Path} ({err.Message}), so nothing was restored. Close anything using it and try again.", 409);
            }
            done.Add(a.Path);
        }
        MarkRestored(undoId);
        Forget(sessionId);
        return new RestoreResult(actions.Count, undoId, actions.Select(a => new RestoreFile(a.Path, a.Action)).ToList());
    }

    /// <summary>
    /// Puts every file tracked from this turn on back to how it was when the turn's prompt was sent,
    /// saving what it overwrites so Undo can bring it back. With `preview`, only lists what would
    /// change. `running` is whether the conversation is open in a terminal right now (the caller
    /// knows): a preview is still given, and the restore itself is refused, because that Claude
    /// keeps its own file history and /rewind there keeps it in step.
    /// </summary>
    public RestoreResult Restore(string sessionId, string messageId, bool running, bool preview = false)
    {
        if (!Launch.Uuid().IsMatch(sessionId ?? "") || !Launch.Uuid().IsMatch(messageId ?? "")) throw new UserError("Invalid session or turn ID.");
        history.RefreshIfOlderThan(1000);
        lock (sync)
        {
            var plan = Plan(sessionId!, messageId!);
            if (preview) return new RestoreResult(0, null, plan.Select(a => new RestoreFile(a.Path, a.Action)).ToList(), Preview: true, Running: running);
            if (running) throw new UserError("This conversation is open in a terminal. Use /rewind there, or end that session and try again.", 409);
            return RestoreFiles(sessionId!, messageId!, plan);
        }
    }

    // Writes back the saved versions of these files (all of them when `only` is null), then
    // forgets the saved copy.
    private JsonObject PutBack(string undoId, List<string>? only = null)
    {
        var dir = Path.Combine(RewindsDir(), undoId);
        var manifest = ReadManifest(undoId) ?? throw new UserError("That restore can no longer be undone.", 404);
        foreach (var f in ManifestFiles(manifest))
        {
            if (Str(f["path"]) is not { } file || (only is not null && !only.Contains(file))) continue;
            if (f["existed"] is JsonValue existed && existed.TryGetValue<bool>(out var was) && was) WriteFile(file, File.ReadAllBytes(Path.Combine(dir, Str(f["blob"]) ?? "")));
            else DeleteFile(file);
        }
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Forget(Str(manifest["sessionId"]));
        return manifest;
    }

    /// <summary>
    /// Undoes a restore by its UndoId. Undo refuses if a restored file has changed since (Claude or
    /// someone kept working on it): putting the old version back would throw that work away.
    /// </summary>
    public UndoResult Undo(string? undoId)
    {
        if (undoId is null || !UndoId().IsMatch(undoId)) throw new UserError("Invalid undo id.");
        lock (sync)
        {
            var manifest = ReadManifest(undoId) ?? throw new UserError("That restore can no longer be undone.", 404);
            var changed = ManifestFiles(manifest)
                .Where(f => f.ContainsKey("restored") && HashOf(DiskContent(Str(f["path"]) ?? "")) != Str(f["restored"]))
                .Select(f => Str(f["path"]) ?? "")
                .ToList();
            if (changed.Count > 0)
            {
                var what = changed.Count == 1 ? $"{changed[0]} has" : $"{changed.Count} files have";
                var which = changed.Count == 1 ? "" : $"Changed: {string.Join(", ", changed)}.";
                throw new UserError($"Undo wasn't done, because {what} changed since the restore, and undoing would overwrite that. {which}".Trim(), 409);
            }
            PutBack(undoId);
            return new UndoResult(ManifestFiles(manifest).Count(), Str(manifest["sessionId"]));
        }
    }
}

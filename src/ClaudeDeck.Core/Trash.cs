using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>What deleting a conversation did: the id Undo takes, and how many items were moved.</summary>
public sealed record TrashResult(string TrashId, int Moved);

/// <summary>What Undo did: the conversation put back, and how many items it had.</summary>
public sealed record TrashRestoreResult(string? SessionId, int Restored);

/// <summary>
/// Deleting a conversation from History. Everything Claude Code keeps for it is moved into Claude
/// Deck's trash, so Undo can put it back:
///
///   projects/&lt;project&gt;/&lt;id&gt;.jsonl   the transcript (what History and claude --resume list)
///   projects/&lt;project&gt;/&lt;id&gt;/        tool results and subagent transcripts
///   file-history/&lt;id&gt;/              file checkpoints (the change timeline, /rewind)
///   session-env/&lt;id&gt;/               per-session environment
///
/// Trash: &lt;dataDir&gt;/trash/&lt;stamp&gt;-&lt;id&gt;/&lt;n&gt; plus manifest.json recording where each item came from.
/// Items older than TrashDays are removed for good when the app starts. Checked against
/// claude.exe 2.1.281's layout. This is the one place Claude Deck removes Claude Code's files, and
/// only when the user deletes a conversation that isn't open anywhere.
/// </summary>
public static partial class Trash
{
    public const int TrashDays = 30;
    private const long DayMs = 86400000;

    // Never starting with a dot, so an id can't be . or .. (the trash folder or the data folder).
    [GeneratedRegex("^[A-Za-z0-9_-][A-Za-z0-9_.-]{0,119}\\z")]
    private static partial Regex TrashIdShape();

    /// <summary>One moved item: where it came from, and its name inside the trash folder.</summary>
    internal sealed class Item
    {
        public string From { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>Its original was only partly removed (see Move): Undo copies it over what's left.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Partial { get; set; }
    }

    internal sealed class Manifest
    {
        public string? SessionId { get; set; }
        public long? At { get; set; }
        public string? Title { get; set; }
        public string? Cwd { get; set; }
        public List<Item>? Items { get; set; }
    }

    /// <summary>The destination is on another drive, so a rename can't move it there.</summary>
    internal sealed class OtherDriveException() : IOException("The destination is on another drive.");

    /// <summary>The file operations a move is made of. Tests replace them to act out a second drive and locked files.</summary>
    internal sealed class FileOps
    {
        public Action<string, string> Rename = RenameItem;
        public Action<string, string> Copy = CopyItem;
        public Action<string> Remove = RemoveItem;
    }

    internal static FileOps Files = new();

    private static string TrashDir() => Path.Combine(DeckPaths.DataDir(), "trash");

    private static string ManifestFile(string dir) => Path.Combine(dir, "manifest.json");

    private static bool SameDrive(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static void RenameItem(string from, string to)
    {
        if (!SameDrive(from, to)) throw new OtherDriveException();
        try
        {
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == 17) // ERROR_NOT_SAME_DEVICE
        {
            throw new OtherDriveException();
        }
    }

    private static void CopyItem(string from, string to)
    {
        if (!Directory.Exists(from))
        {
            File.Copy(from, to, overwrite: true);
            return;
        }
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(from)) CopyItem(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    private static void RemoveItem(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        else File.Delete(path); // nothing there is fine
    }

    /// <summary>Windows refused because a file is open or locked somewhere.</summary>
    internal static bool InUse(Exception? ex) =>
        ex is UnauthorizedAccessException
        || (ex is IOException && (ex.HResult & 0xFFFF) is 5 or 32 or 33); // access denied, sharing violation, lock violation

    /// <summary>The items that exist for this conversation, given its transcript's path.</summary>
    public static List<string> SessionItems(string? sessionId, string transcript)
    {
        if (!Launch.Uuid().IsMatch(sessionId ?? "")) throw new UserError("Invalid session ID.");
        var projects = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DeckPaths.ProjectsDir()));
        var file = Path.GetFullPath(transcript);
        var project = Path.GetDirectoryName(file);
        // Only ever a transcript directly inside a project folder, named after the session.
        if (!string.Equals(Path.GetDirectoryName(project), projects, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(file), $"{sessionId}.jsonl", StringComparison.OrdinalIgnoreCase))
        {
            throw new UserError("That transcript is not where Claude Code keeps conversations.");
        }
        string[] candidates =
        [
            file,
            Path.Combine(project!, sessionId!),
            Path.Combine(DeckPaths.ClaudeDir(), "file-history", sessionId!),
            Path.Combine(DeckPaths.ClaudeDir(), "session-env", sessionId!),
        ];
        return candidates.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
    }

    /// <summary>
    /// Across drives a move is a copy, then removing the original. If the removal fails partway,
    /// the copy is complete but the original isn't: the error says so (Data["copied"]), and the
    /// copy is kept.
    /// </summary>
    private static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        try
        {
            Files.Rename(from, to);
        }
        catch (OtherDriveException)
        {
            try
            {
                Files.Copy(from, to);
            }
            catch
            {
                Files.Remove(to); // an incomplete copy; the original is untouched
                throw;
            }
            try
            {
                Files.Remove(from);
            }
            catch (Exception ex)
            {
                ex.Data["copied"] = true;
                throw;
            }
        }
    }

    /// <summary>Puts an item back. One whose original was only partly removed (see Move) is copied over what's left.</summary>
    private static void PutBack(Item item, string dir)
    {
        var src = Path.Combine(dir, item.Name);
        if (!item.Partial)
        {
            Move(src, item.From);
            return;
        }
        Files.Copy(src, item.From);
        Files.Remove(src);
    }

    /// <summary>Moves the conversation to the trash.</summary>
    public static TrashResult TrashSession(string? sessionId, string transcript, string? title = null, string? cwd = null)
    {
        var items = SessionItems(sessionId, transcript);
        if (items.Count == 0) throw new UserError("That conversation has no files left to delete.", 404);
        var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH-mm-ss-fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var trashId = $"{stamp}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}-{sessionId}";
        var dir = Path.Combine(TrashDir(), trashId);
        Directory.CreateDirectory(dir);
        var done = new List<Item>();
        Manifest Record(List<Item> moved) => new()
        {
            SessionId = sessionId, At = Clock.Now(), Title = string.IsNullOrEmpty(title) ? null : title, Cwd = string.IsNullOrEmpty(cwd) ? null : cwd, Items = moved,
        };
        try
        {
            for (var i = 0; i < items.Count; i++)
            {
                var name = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                try
                {
                    Move(items[i], Path.Combine(dir, name));
                }
                catch (Exception ex) when (ex.Data.Contains("copied"))
                {
                    // Its complete copy is in the trash, so it's one of the moved items (see Move).
                    done.Add(new Item { From = items[i], Name = name, Partial = true });
                    throw;
                }
                done.Add(new Item { From = items[i], Name = name });
            }
        }
        catch (Exception ex)
        {
            // Put back whatever already moved, so a conversation is never half deleted. Anything that
            // can't be put back stays in the trash with its manifest, never deleted: Undo still works.
            done.Reverse();
            var left = done.Where(d =>
            {
                try
                {
                    PutBack(d, dir);
                    return false;
                }
                catch
                {
                    return true;
                }
            }).ToList();
            if (left.Count > 0)
            {
                JsonFiles.WriteAtomic(ManifestFile(dir), Record(left));
                throw new UserError($"Claude Deck couldn't finish deleting this conversation ({ex.Message}) or put all of it back. Nothing is lost: what was moved is kept in {dir}, whose manifest.json lists where each item came from.", 409);
            }
            RemoveItem(dir);
            if (InUse(ex)) throw new UserError("Windows says a file of this conversation is in use. Close anything using it and try again.", 409);
            throw;
        }
        JsonFiles.WriteAtomic(ManifestFile(dir), Record(done));
        return new TrashResult(trashId, done.Count);
    }

    /// <summary>
    /// Deletes a conversation from History: its files go to the trash, and Undo (Restore) puts them
    /// back. Refused while the conversation is open anywhere, which <paramref name="isOpen"/> answers.
    /// </summary>
    public static TrashResult Delete(HistoryIndex history, string? sessionId, Func<string, bool> isOpen)
    {
        if (!Launch.Uuid().IsMatch(sessionId ?? "")) throw new UserError("Invalid session ID.");
        history.RefreshIfOlderThan(0);
        var file = history.FileFor(sessionId!) ?? throw new UserError("That conversation was not found in history.", 404);
        if (isOpen(sessionId!)) throw new UserError("This conversation is open right now. End or close it first, then delete it.", 409);
        var meta = history.Get(sessionId!);
        var result = TrashSession(sessionId, file, meta?.Title, meta?.Cwd);
        history.Refresh();
        return result;
    }

    /// <summary>Puts a deleted conversation back where it was. Given the history index, it is read again so the conversation is listed.</summary>
    public static TrashRestoreResult Restore(string? trashId, HistoryIndex? history = null)
    {
        if (trashId is null || !TrashIdShape().IsMatch(trashId)) throw new UserError("Invalid trash ID.");
        var dir = Path.Combine(TrashDir(), trashId);
        var manifest = JsonFiles.Read<Manifest>(ManifestFile(dir));
        if (manifest?.Items is null) throw new UserError("That conversation is no longer in the trash.", 404);
        var clash = manifest.Items.FirstOrDefault(it => !it.Partial && (File.Exists(it.From) || Directory.Exists(it.From)));
        if (clash is not null) throw new UserError($"Something already exists at {clash.From}, so the conversation was not put back.", 409);
        // The manifest is updated after each item, so if one fails, trying again carries on from there.
        var count = manifest.Items.Count;
        var items = new List<Item>(manifest.Items);
        while (items.Count > 0)
        {
            try
            {
                PutBack(items[0], dir);
            }
            catch (Exception ex)
            {
                var why = InUse(ex) ? "Windows says a file of it is in use" : ex.Message;
                throw new UserError($"Only part of the conversation was put back ({why}). Close anything using it, then try Undo again.", 409);
            }
            items.RemoveAt(0);
            manifest.Items = items;
            JsonFiles.WriteAtomic(ManifestFile(dir), manifest);
        }
        RemoveItem(dir);
        history?.Refresh();
        return new TrashRestoreResult(manifest.SessionId, count);
    }

    /// <summary>Removes trashed conversations older than TrashDays. Returns how many were removed.</summary>
    public static int PurgeOld(long? now = null)
    {
        var removed = 0;
        string[] entries;
        try { entries = Directory.GetFileSystemEntries(TrashDir()); } catch { return 0; }
        foreach (var entry in entries)
        {
            var at = JsonFiles.Read<Manifest>(ManifestFile(entry))?.At ?? 0;
            if (at == 0)
            {
                if (!Directory.Exists(entry) && !File.Exists(entry)) continue;
                at = new DateTimeOffset(File.GetLastWriteTimeUtc(entry)).ToUnixTimeMilliseconds();
            }
            if ((now ?? Clock.Now()) - at > TrashDays * DayMs)
            {
                RemoveItem(entry);
                removed++;
            }
        }
        return removed;
    }

    /// <summary>The conversations in the trash, by session id (an Undo brings them back to History).</summary>
    public static List<string> TrashedSessionIds()
    {
        string[] entries;
        try { entries = Directory.GetFileSystemEntries(TrashDir()); } catch { return []; }
        return entries.Select(entry => JsonFiles.Read<Manifest>(ManifestFile(entry))?.SessionId)
            .Where(id => Launch.Uuid().IsMatch(id ?? ""))
            .Select(id => id!)
            .ToList();
    }
}

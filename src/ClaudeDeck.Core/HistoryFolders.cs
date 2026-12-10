using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>
/// A conversation as History lists it: the title it is shown under, the folder it is filed under,
/// and the folder it was started in when the two differ.
/// </summary>
public sealed record HistoryEntry(Conversation Meta, string? Title, string? Folder, string? MovedFrom, string? Color = null)
{
    public string SessionId => Meta.SessionId;
}

/// <summary>History as the window lists it: every conversation, the names folders are shown under, and which conversations are open right now.</summary>
public sealed record HistoryView(List<HistoryEntry> Sessions, Dictionary<string, string> FolderNames, List<string> Live);

/// <summary>One conversation to file under a folder; a null folder puts it back in the one it was started in.</summary>
public sealed record HistoryMove(string? SessionId, string? Folder);

/// <summary>
/// Where each conversation is filed in History's folder view. By default that's the folder it was
/// started in (its cwd, which is also how Claude Code files it under projects/). A conversation
/// dragged into another folder is remembered here, in Claude Deck's own data folder, so Claude
/// Code's files are never touched and `claude --resume` still finds it where it always was.
///
///   &lt;dataDir&gt;/history-folders.json        { "&lt;sessionId&gt;": "&lt;folder path&gt;" }
///   &lt;dataDir&gt;/history-folder-names.json   { "&lt;folder path, lower case&gt;": "&lt;name shown&gt;" }
///   &lt;dataDir&gt;/history-titles.json         { "&lt;sessionId&gt;": "&lt;name&gt;" }
///   &lt;dataDir&gt;/history-colors.json         { "&lt;sessionId&gt;": "&lt;tag id&gt;" }
///
/// A folder's name is only what History shows for it: the folder on disk keeps its own name, so
/// every conversation in it still resumes there and Claude Code's projects/ stays as it is.
/// </summary>
public static partial class HistoryFolders
{
    public const int MaxName = 80;
    /// <summary>The most conversations one Move files at once.</summary>
    public const int MaxMoves = 2000;
    private const int MaxTitle = 120;

    // One lock for the three files: the window and a timer can both read, change and write them.
    private static readonly object Sync = new();

    [GeneratedRegex("\\s+")]
    private static partial Regex Spaces();

    private static string FoldersFile() => Path.Combine(DeckPaths.DataDir(), "history-folders.json");
    private static string NamesFile() => Path.Combine(DeckPaths.DataDir(), "history-folder-names.json");
    private static string TitlesFile() => Path.Combine(DeckPaths.DataDir(), "history-titles.json");
    private static string ColorsFile() => Path.Combine(DeckPaths.DataDir(), "history-colors.json");

    private static bool IsId(string? id) => Launch.Uuid().IsMatch(id ?? "");

    /// <summary>
    /// The file's entries whose key passes and whose value is text with something in it. A file
    /// edited by hand: anything else is left out.
    /// </summary>
    private static Dictionary<string, string> ReadMap(string file, Func<string, bool> keyOk)
    {
        var result = new Dictionary<string, string>();
        if (JsonFiles.ReadNode(file) is not JsonObject stored) return result;
        foreach (var (key, value) in stored)
        {
            if (keyOk(key) && value is JsonValue v && v.TryGetValue<string>(out var text) && text.Trim() != "") result[key] = text;
        }
        return result;
    }

    private static Dictionary<string, string> Keep(Dictionary<string, string> all, IEnumerable<string> sessionIds, string file)
    {
        var keep = new HashSet<string>(sessionIds);
        var next = all.Where(e => keep.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value);
        if (next.Count != all.Count) JsonFiles.WriteAtomic(file, next);
        return next;
    }

    /// <summary>Where conversations were moved to, by session id.</summary>
    public static Dictionary<string, string> Load()
    {
        lock (Sync) return ReadMap(FoldersFile(), IsId);
    }

    /// <summary>The folder as it is kept, or null to put the conversation back where it was started.</summary>
    private static string? CheckFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        if (!Folders.IsAbsolute(folder.Trim())) throw new UserError("Choose a folder from the list.");
        return folder.Trim();
    }

    /// <summary>Files a conversation under <paramref name="folder"/>; null puts it back in the folder it was started in.</summary>
    public static Dictionary<string, string> Set(string? sessionId, string? folder)
    {
        if (!IsId(sessionId)) throw new UserError("Invalid session ID.");
        var kept = CheckFolder(folder);
        lock (Sync)
        {
            var all = Load();
            if (kept is null) all.Remove(sessionId!);
            else all[sessionId!] = kept;
            JsonFiles.WriteAtomic(FoldersFile(), all);
            return all;
        }
    }

    /// <summary>
    /// History's list with each conversation's folder: where it was moved to, else where it was
    /// started. MovedFrom names the starting folder when the two differ.
    /// </summary>
    public static List<HistoryEntry> Annotate(IEnumerable<Conversation> sessions, IReadOnlyDictionary<string, string>? overrides = null)
    {
        overrides ??= Load();
        return sessions.Select(m =>
        {
            var cwd = string.IsNullOrEmpty(m.Cwd) ? null : m.Cwd;
            var moved = overrides.GetValueOrDefault(m.SessionId);
            // The same folder, differently cased: Windows paths, so not a move.
            var movedFrom = moved is not null && !string.Equals(moved, cwd, StringComparison.OrdinalIgnoreCase) ? cwd : null;
            return new HistoryEntry(m, m.Title, moved ?? cwd, movedFrom);
        }).ToList();
    }

    /// <summary>Forgets conversations that are no longer in History (deleted, or their transcript gone).</summary>
    public static Dictionary<string, string> Prune(IEnumerable<string> sessionIds)
    {
        lock (Sync) return Keep(Load(), sessionIds, FoldersFile());
    }

    /// <summary>
    /// The names folders are shown under, keyed by the folder's path in lower case (Windows paths).
    /// </summary>
    public static Dictionary<string, string> Names()
    {
        lock (Sync) return ReadMap(NamesFile(), Folders.IsAbsolute);
    }

    /// <summary>The name a folder is shown under in History, or null when it shows its path.</summary>
    public static string? NameOf(string folder, IReadOnlyDictionary<string, string>? names = null) =>
        (names ?? Names()).GetValueOrDefault(folder.Trim().ToLowerInvariant());

    /// <summary>
    /// Shows <paramref name="folder"/> under <paramref name="name"/> in History; an empty name goes
    /// back to showing its path. Only History's label: the folder on disk isn't renamed.
    /// </summary>
    public static Dictionary<string, string> Rename(string? folder, string? name)
    {
        if (!Folders.IsAbsolute(folder?.Trim())) throw new UserError("Choose a folder from the list.");
        var clean = Spaces().Replace(name ?? "", " ").Trim();
        if (clean.Length > MaxName) throw new UserError($"Keep the name to {MaxName} characters or fewer.");
        lock (Sync)
        {
            var all = Names();
            var key = folder!.Trim().ToLowerInvariant();
            if (clean != "") all[key] = clean;
            else all.Remove(key);
            JsonFiles.WriteAtomic(NamesFile(), all);
            return all;
        }
    }

    /// <summary>
    /// The names sessions were given in Claude Deck (Rename in the Sessions view), by conversation,
    /// so History shows a conversation under the name its session has. Claude Code's transcript
    /// keeps its own title; this is Claude Deck's note beside it.
    /// </summary>
    public static Dictionary<string, string> Titles()
    {
        lock (Sync) return ReadMap(TitlesFile(), IsId);
    }

    /// <summary>
    /// The name a conversation was given in Claude Deck ("" when it has none). A session opened on
    /// that conversation starts under it, so it reads the same in Sessions as it did in History.
    /// </summary>
    public static string GivenName(string? sessionId) => sessionId is null ? "" : Titles().GetValueOrDefault(sessionId, "");

    /// <summary>
    /// { sessionId: name }: a name is kept, an empty one forgotten (History shows Claude Code's
    /// title again). Written only when something changes.
    /// </summary>
    public static Dictionary<string, string> SetTitles(IEnumerable<KeyValuePair<string, string?>>? changes)
    {
        lock (Sync)
        {
            var all = Titles();
            var changed = false;
            foreach (var (id, name) in changes ?? [])
            {
                if (!IsId(id)) continue;
                var clean = (name ?? "").Trim();
                if (clean.Length > MaxTitle) clean = clean[..MaxTitle];
                if (clean != "" && all.GetValueOrDefault(id) != clean)
                {
                    all[id] = clean;
                    changed = true;
                }
                else if (clean == "" && all.Remove(id)) changed = true;
            }
            if (changed) JsonFiles.WriteAtomic(TitlesFile(), all);
            return all;
        }
    }

    /// <summary>
    /// A session renamed in the Sessions view: History shows its conversation under that name too
    /// (an empty name goes back to Claude Code's own title).
    /// </summary>
    public static void SetTitle(string? sessionId, string? name)
    {
        if (!string.IsNullOrEmpty(sessionId) && name is not null) SetTitles([new(sessionId, name)]);
    }

    /// <summary>The list with each conversation under the name its session was given, where it has one.</summary>
    public static List<HistoryEntry> WithTitles(IEnumerable<HistoryEntry> sessions, IReadOnlyDictionary<string, string>? given = null)
    {
        given ??= Titles();
        return sessions.Select(m => given.TryGetValue(m.SessionId, out var title) ? m with { Title = title } : m).ToList();
    }

    public static Dictionary<string, string> PruneTitles(IEnumerable<string> sessionIds)
    {
        lock (Sync) return Keep(Titles(), sessionIds, TitlesFile());
    }

    /// <summary>
    /// The tags sessions were given in Claude Deck, by conversation, so History can show and
    /// group conversations by them. A conversation that never ran in Claude Deck has none.
    /// </summary>
    public static Dictionary<string, string> Colors()
    {
        lock (Sync) return OfExistingTags(ReadMap(ColorsFile(), IsId));
    }

    /// <summary>
    /// A file edited by hand, or a tag deleted since: a color that isn't an existing tag is left out.
    /// Only what is shown is filtered; the file keeps its entries, so tags that can't be read for a
    /// moment don't cost the conversations their colors.
    /// </summary>
    private static Dictionary<string, string> OfExistingTags(Dictionary<string, string> all)
    {
        var tags = Tags.All().Select(t => t.Id).ToHashSet();
        return all.Where(e => tags.Contains(e.Value)).ToDictionary(e => e.Key, e => e.Value);
    }

    /// <summary>The tag a conversation was given ("" when it has none).</summary>
    public static string ColorOf(string? sessionId) => sessionId is null ? "" : Colors().GetValueOrDefault(sessionId, "");

    /// <summary>
    /// { sessionId: tag }: an existing tag's id is kept, anything else (an empty one)
    /// takes the tag away. Written only when something changes.
    /// </summary>
    public static Dictionary<string, string> SetColors(IEnumerable<KeyValuePair<string, string?>>? changes)
    {
        lock (Sync)
        {
            var all = ReadMap(ColorsFile(), IsId);
            var changed = false;
            foreach (var (id, color) in changes ?? [])
            {
                if (!IsId(id)) continue;
                if (color is not null && Tags.Exists(color))
                {
                    if (all.GetValueOrDefault(id) == color) continue;
                    all[id] = color;
                    changed = true;
                }
                else if (all.Remove(id)) changed = true;
            }
            if (changed) JsonFiles.WriteAtomic(ColorsFile(), all);
            return OfExistingTags(all);
        }
    }

    public static void SetColor(string? sessionId, string? color)
    {
        if (!string.IsNullOrEmpty(sessionId)) SetColors([new(sessionId, color)]);
    }

    /// <summary>Takes a deleted tag off every conversation that had it.</summary>
    public static void RemoveTag(string tagId)
    {
        lock (Sync)
        {
            var all = ReadMap(ColorsFile(), IsId);
            var kept = all.Where(e => e.Value != tagId).ToDictionary(e => e.Key, e => e.Value);
            if (kept.Count != all.Count) JsonFiles.WriteAtomic(ColorsFile(), kept);
        }
    }

    public static Dictionary<string, string> PruneColors(IEnumerable<string> sessionIds)
    {
        lock (Sync) return OfExistingTags(Keep(ReadMap(ColorsFile(), IsId), sessionIds, ColorsFile()));
    }

    /// <summary>
    /// The conversations open right now: Claude Deck's own sessions that are running, and every
    /// Claude session running outside it.
    /// </summary>
    public static List<string> LiveSessionIds(IEnumerable<SessionView> sessions) =>
        sessions.Where(s => !string.IsNullOrEmpty(s.SessionId) && (s.IsExternal || s.State == "running")).Select(s => s.SessionId!).Distinct().ToList();

    /// <summary>
    /// History as the window lists it: every conversation, with the folder it's filed under, the
    /// names folders are shown under, and which are open right now. A conversation is listed under
    /// the name and tag its session has in the Sessions view: those of the sessions listed
    /// now are noted first (a session can get its conversation after it was named, and /clear
    /// gives it a new one), so they outlast the session.
    /// </summary>
    public static HistoryView View(HistoryIndex history, IEnumerable<SessionView> sessions)
    {
        var listed = sessions.ToList();
        var own = listed.Where(s => !s.IsExternal && !string.IsNullOrEmpty(s.SessionId)).GroupBy(s => s.SessionId!).Select(g => g.Last()).ToList();
        var titles = SetTitles(own.Where(s => s.Name != "").Select(s => new KeyValuePair<string, string?>(s.SessionId!, s.Name)));
        var colors = SetColors(own.Select(s => new KeyValuePair<string, string?>(s.SessionId!, s.Color)));
        var entries = WithTitles(Annotate(history.List()), titles)
            .Select(e => colors.TryGetValue(e.SessionId, out var color) ? e with { Color = color } : e)
            .ToList();
        return new HistoryView(entries, Names(), LiveSessionIds(listed));
    }

    /// <summary>
    /// Files a conversation that is in History under another folder, or back in the one it was
    /// started in (a null folder). Claude Deck's own note: Claude Code's files aren't touched, and
    /// the conversation resumes from its real folder as before.
    /// </summary>
    public static void Move(HistoryIndex history, string? sessionId, string? folder)
    {
        if (!IsId(sessionId)) throw new UserError("Invalid session ID.");
        history.RefreshIfOlderThan(1000);
        if (history.Get(sessionId!) is null) throw new UserError("That conversation was not found in history.", 404);
        Set(sessionId, folder);
    }

    /// <summary>
    /// Several conversations filed at once (History's Reorganize); a null folder puts one back where
    /// it was started. All are checked before any is moved.
    /// </summary>
    public static void Move(HistoryIndex history, IReadOnlyCollection<HistoryMove?>? moves)
    {
        if (moves is null || moves.Count == 0 || moves.Count > MaxMoves) throw new UserError("Choose the conversations to move.");
        history.RefreshIfOlderThan(1000);
        var checkedMoves = new List<(string SessionId, string? Folder)>();
        foreach (var m in moves)
        {
            if (m is null || !IsId(m.SessionId) || history.Get(m.SessionId!) is null) throw new UserError("One of those conversations was not found in history.", 404);
            if (m.Folder is not null && !Folders.IsAbsolute(m.Folder.Trim())) throw new UserError("Choose a folder from the list.");
            checkedMoves.Add((m.SessionId!, m.Folder?.Trim()));
        }
        lock (Sync)
        {
            var all = Load();
            foreach (var (id, folder) in checkedMoves)
            {
                if (folder is null) all.Remove(id);
                else all[id] = folder;
            }
            JsonFiles.WriteAtomic(FoldersFile(), all);
        }
    }

    /// <summary>
    /// Forgets the folder and name of every conversation that is gone. Trashed conversations keep
    /// theirs until the trash is emptied of them; after that it's forgotten with them. Run at
    /// start, after Trash.PurgeOld.
    /// </summary>
    public static void Tidy(HistoryIndex history)
    {
        var known = history.List().Select(m => m.SessionId).Concat(Trash.TrashedSessionIds()).ToList();
        Prune(known);
        PruneTitles(known);
        PruneColors(known);
    }

    /// <summary>
    /// History's folders as a tree, built from where conversations are filed (the disk is not
    /// read): <paramref name="root"/> first (the default folder), then every other folder that holds
    /// conversations, from its drive down. Only folders that hold conversations, or lead to ones
    /// that do, are in it, and a folder that holds none and leads to just one other is shown joined
    /// with it ("Apps\claude-deck"). Folders and their conversations are in order: names A to Z,
    /// conversations most recent first.
    /// </summary>
    public static List<FolderBranch> Tree(IEnumerable<HistoryEntry> entries, string? root)
    {
        var top = Trimmed(root);
        var under = new Branch(top, top);
        var elsewhere = new Branch("", "");
        foreach (var entry in entries)
        {
            if (entry.Folder is not { Length: > 0 } folder) continue;
            var path = Trimmed(folder);
            if (top != "" && (path.Equals(top, StringComparison.OrdinalIgnoreCase) || path.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase)))
                under.Add(path[top.Length..], entry);
            else elsewhere.Add(path, entry);
        }
        var tree = new List<FolderBranch>();
        if (under.Entries.Count > 0 || under.Kids.Count > 0) tree.Add(under.Freeze(join: false));
        tree.AddRange(elsewhere.Ordered().Select(kid => kid.Freeze(join: true)));
        return tree;
    }

    /// <summary>A path with "/" as "\" and no separator at its end, except "\\" at the start of a network path.</summary>
    private static string Trimmed(string? path) => (path ?? "").Trim().Replace('/', '\\').TrimEnd('\\');

    private sealed class Branch(string name, string path)
    {
        public readonly List<HistoryEntry> Entries = [];
        public readonly Dictionary<string, Branch> Kids = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Files an entry under the folders in <paramref name="rest"/>, below this one.</summary>
        public void Add(string rest, HistoryEntry entry)
        {
            // A network path keeps its leading "\\" on the first folder below it.
            var lead = path == "" && rest.StartsWith(@"\\") ? @"\\" : "";
            var parts = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var at = this;
            for (var i = 0; i < parts.Length; i++)
            {
                if (!at.Kids.TryGetValue(parts[i], out var kid))
                    at.Kids[parts[i]] = kid = new Branch((i == 0 ? lead : "") + parts[i], at == this && path == "" ? lead + parts[i] : $"{at.Path}\\{parts[i]}");
                at = kid;
            }
            at.Entries.Add(entry);
        }

        public string Path => path;

        public IEnumerable<Branch> Ordered() => Kids.Values.OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase);

        private string Name => name;

        public FolderBranch Freeze(bool join)
        {
            var at = this;
            var shown = name;
            while (join && at.Entries.Count == 0 && at.Kids.Count == 1)
            {
                at = at.Kids.Values.First();
                shown += "\\" + at.Name;
            }
            return new FolderBranch(shown, at.Path,
                at.Entries.OrderByDescending(e => e.Meta.UpdatedAt ?? 0).ToList(),
                at.Ordered().Select(kid => kid.Freeze(join: true)).ToList());
        }
    }
}

/// <summary>
/// One folder of History's folder tree: the name shown (one folder, or several joined), its full
/// path, the conversations filed right in it, and the folders below it that hold some.
/// </summary>
public sealed record FolderBranch(string Name, string Path, List<HistoryEntry> Entries, List<FolderBranch> Children);

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>
/// A tag the person can give a session. A built-in tag with no <see cref="Color"/> shows the
/// tuned light and dark pair the window carries; any other tag shows its one color as is.
/// </summary>
public sealed record TagDef(string Id, string Name, string? Color);

/// <summary>
/// The tags to choose from, kept in <c>tags.json</c> in the data folder. Without that file the seven
/// built-in tags are the list. Every tag, built-in ones too, can be renamed, recolored and deleted.
/// </summary>
public static partial class Tags
{
    public const int MaxTags = 50;
    public const int MaxName = 40;

    /// <summary>The ids of the seven tags a fresh install starts with.</summary>
    public static readonly string[] BuiltIn = ["slate", "cyan", "amber", "sage", "rose", "violet", "sand"];

    /// <summary>Raised after every successful change, outside any lock.</summary>
    public static event Action? Changed;

    private sealed record Stored(string Id, string Name, string? Color);

    private static readonly object Sync = new();
    private static List<TagDef>? cache;
    private static string stamp = "";
    // The file exists but could not be read as a JSON array: saving then would overwrite the person's tags.
    private static bool unreadable;

    [GeneratedRegex(@"^#[0-9A-Fa-f]{6}\z")]
    private static partial Regex HexColor();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,40}\z")]
    private static partial Regex IdShape();

    private static string FilePath() => Path.Combine(DeckPaths.DataDir(), "tags.json");

    public static bool IsBuiltIn(string? id) => id is not null && BuiltIn.Contains(id);

    /// <summary>"rose" as a built-in tag is named: "Rose".</summary>
    public static string DefaultName(string id) => id.Length == 0 ? id : char.ToUpperInvariant(id[0]) + id[1..];

    /// <summary>"#3A7BD5" in upper case when it is a six-digit hex color, otherwise null.</summary>
    public static string? NormalizeColor(string? color) => color is not null && HexColor().IsMatch(color) ? color.ToUpperInvariant() : null;

    private static List<TagDef> Defaults() => BuiltIn.Select(id => new TagDef(id, DefaultName(id), null)).ToList();

    /// <summary>Every tag, in the order they are listed.</summary>
    public static List<TagDef> All()
    {
        lock (Sync) return [.. Load()];
    }

    public static TagDef? Find(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (Sync) return Load().FirstOrDefault(t => t.Id == id);
    }

    public static bool Exists(string? id) => Find(id) is not null;

    /// <summary>The tag's name, or "No tag" for "" and for a tag that no longer exists.</summary>
    public static string NameOf(string? id) => Find(id)?.Name ?? "No tag";

    /// <summary>True when a built-in tag was renamed or recolored, so Reset has something to put back.</summary>
    public static bool IsChanged(TagDef tag) => IsBuiltIn(tag.Id) && (tag.Name != DefaultName(tag.Id) || tag.Color is not null);

    /// <summary>The built-in tags that were deleted.</summary>
    public static List<string> MissingBuiltIn()
    {
        var have = All().Select(t => t.Id).ToHashSet();
        return BuiltIn.Where(id => !have.Contains(id)).ToList();
    }

    public static TagDef Add(string? name, string? color)
    {
        TagDef tag;
        lock (Sync)
        {
            var all = Load();
            if (all.Count >= MaxTags) throw new UserError($"There are already {MaxTags} tags. Delete one to make room.");
            tag = new TagDef("tag-" + Guid.NewGuid().ToString("N")[..8], CleanName(name, all, null), CleanColor(color));
            Save([.. all, tag]);
        }
        Changed?.Invoke();
        return tag;
    }

    /// <summary>Renames and/or recolors a tag. A null argument leaves that part as it is.</summary>
    public static TagDef Update(string? id, string? name = null, string? color = null)
    {
        TagDef updated;
        lock (Sync)
        {
            var all = Load();
            var at = all.FindIndex(t => t.Id == id);
            if (at < 0) throw new UserError("That tag no longer exists.", 404);
            var tag = all[at];
            updated = tag with
            {
                Name = name is null ? tag.Name : CleanName(name, all, tag.Id),
                Color = color is null ? tag.Color : CleanColor(color),
            };
            var next = new List<TagDef>(all) { [at] = updated };
            Save(next);
        }
        Changed?.Invoke();
        return updated;
    }

    /// <summary>Puts a built-in tag's name and tuned colors back.</summary>
    public static TagDef Reset(string? id)
    {
        TagDef reset;
        lock (Sync)
        {
            var all = Load();
            var at = all.FindIndex(t => t.Id == id);
            if (at < 0) throw new UserError("That tag no longer exists.", 404);
            if (!IsBuiltIn(id)) throw new UserError("Only a built-in tag can be reset.");
            var name = DefaultName(id!);
            if (all.Any(t => t.Id != id && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new UserError($"There's already a tag named {name}. Rename that one first.");
            reset = new TagDef(id!, name, null);
            Save(new List<TagDef>(all) { [at] = reset });
        }
        Changed?.Invoke();
        return reset;
    }

    /// <summary>
    /// Deletes a tag. Conversations that had it are left untagged (History's notes are cleaned
    /// here; the caller clears Claude Deck's own sessions).
    /// </summary>
    public static bool Delete(string? id)
    {
        lock (Sync)
        {
            var all = Load();
            if (!all.Any(t => t.Id == id)) return false;
            Save(all.Where(t => t.Id != id).ToList());
        }
        HistoryFolders.RemoveTag(id!);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Adds back each deleted built-in tag, at the end, with its name and tuned colors.</summary>
    public static List<TagDef> RestoreBuiltIn()
    {
        var added = new List<TagDef>();
        lock (Sync)
        {
            var all = new List<TagDef>(Load());
            foreach (var id in BuiltIn)
            {
                if (all.Count >= MaxTags) break;
                if (all.Any(t => t.Id == id)) continue;
                var name = DefaultName(id);
                // Someone's own tag may have taken the name meanwhile.
                if (all.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))) name += " (built in)";
                var tag = new TagDef(id, name, null);
                all.Add(tag);
                added.Add(tag);
            }
            if (added.Count > 0) Save(all);
        }
        if (added.Count > 0) Changed?.Invoke();
        return added;
    }

    private static string CleanName(string? name, List<TagDef> all, string? exceptId)
    {
        var clean = (name ?? "").Trim();
        if (clean == "") throw new UserError("Give the tag a name.");
        if (clean.Length > MaxName) throw new UserError($"A tag name can have at most {MaxName} characters. Shorten it.");
        if (all.Any(t => t.Id != exceptId && string.Equals(t.Name, clean, StringComparison.OrdinalIgnoreCase)))
            throw new UserError($"There's already a tag named {clean}.");
        return clean;
    }

    private static string CleanColor(string? color) =>
        NormalizeColor(color?.Trim()) ?? throw new UserError("Choose a color like #3A7BD5.");

    /// <summary>The list, read again only when the file changed. Call inside the lock.</summary>
    private static List<TagDef> Load()
    {
        var file = FilePath();
        var info = new FileInfo(file);
        var key = info.Exists ? $"{file}|{info.LastWriteTimeUtc.Ticks}|{info.Length}" : $"{file}|none";
        if (cache is not null && key == stamp)
        {
            unreadable = false;
            return cache;
        }
        var read = Read(file, info.Exists);
        if (read is null)
        {
            // Unreadable now (corrupt, or locked for a moment): keep the last good list, and read again next time.
            unreadable = true;
            return cache ?? Defaults();
        }
        unreadable = false;
        cache = read;
        stamp = key;
        return cache;
    }

    /// <summary>The file as a list, or null when it exists but isn't a readable JSON array. A file edited by hand is read defensively: bad entries are skipped.</summary>
    private static List<TagDef>? Read(string file, bool exists)
    {
        if (!exists) return Defaults();
        if (JsonFiles.ReadNode(file) is not JsonArray array) return null;
        var tags = new List<TagDef>();
        var seen = new HashSet<string>();
        foreach (var item in array)
        {
            if (tags.Count >= MaxTags) break;
            if (item is not JsonObject entry || Text(entry["id"]) is not { } id || !IdShape().IsMatch(id) || !seen.Add(id)) continue;
            var name = (Text(entry["name"]) ?? "").Trim();
            if (name.Length > MaxName) name = name[..MaxName].TrimEnd();
            if (name == "")
            {
                if (!IsBuiltIn(id)) { seen.Remove(id); continue; }
                name = DefaultName(id);
            }
            tags.Add(new TagDef(id, name, NormalizeColor(Text(entry["color"]))));
        }
        return tags;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static void Save(List<TagDef> tags)
    {
        if (unreadable) throw new UserError("tags.json couldn't be read. Fix or delete it in the data folder, then try again.");
        try
        {
            JsonFiles.WriteAtomic(FilePath(), tags.Select(t => new Stored(t.Id, t.Name, t.Color)).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UserError($"The tags couldn't be saved: {ex.Message} Check that the data folder is writable.");
        }
        cache = null;
    }
}

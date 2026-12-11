using System.Text;

namespace ClaudeDeck;

/// <summary>Why a dropped item was not attached.</summary>
public enum RefusedWhy { TooLarge, Unreadable, NotAFile }

/// <summary>A dropped file that was copied: its name as stored and the full path Claude Code can read it from.</summary>
public sealed record AttachedFile(string Name, string Path);

/// <summary>A dropped item that was left out, with the name it had.</summary>
public sealed record RefusedFile(string Name, RefusedWhy Why);

/// <summary>What a drop came to: the files copied and the items left out.</summary>
public sealed record AttachResult(IReadOnlyList<AttachedFile> Attached, IReadOnlyList<RefusedFile> Refused)
{
    /// <summary>The paths to type into the prompt (quoted, each followed by a space), or "" when nothing was attached.</summary>
    public string Typed => Attachments.Quote(Attached.Select(a => a.Path));
}

/// <summary>
/// Files dropped on a session's terminal. Each is copied to Claude Deck's own folder for that session
/// (so Claude Code reads a stable copy, whatever happens to the original), and its path is typed into
/// the prompt as text. Names are made safe for Windows, never overwrite an earlier attachment, and a
/// file over <see cref="MaxBytes"/> is refused.
/// </summary>
public static class Attachments
{
    /// <summary>The most one file may weigh.</summary>
    public const long MaxBytes = 40L * 1024 * 1024;

    private const int MaxNameLength = 100;

    private static readonly string[] Reserved =
        ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    /// <summary>The folder holding one session's attachments (not created here).</summary>
    public static string FolderFor(string sessionKey) => Path.Combine(DeckPaths.AttachmentsDir(), SafeName(sessionKey, "session"));

    /// <summary>
    /// A file name with what Windows doesn't allow taken out, no trailing dots or spaces, no reserved
    /// device name, and at most 100 characters with the extension kept. <paramref name="fallback"/> is
    /// used when nothing is left.
    /// </summary>
    public static string SafeName(string? name, string fallback = "file")
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string((name ?? "").Select(c => bad.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (clean == "") return fallback;
        var ext = Path.GetExtension(clean);
        var stem = clean[..^ext.Length].TrimEnd(' ', '.');
        if (ext.Length > 16) ext = ext[..16];
        if (stem.Length > MaxNameLength - ext.Length) stem = stem[..Math.Max(1, MaxNameLength - ext.Length)].TrimEnd(' ', '.');
        if (stem == "") stem = fallback;
        if (Reserved.Contains(stem, StringComparer.OrdinalIgnoreCase)) stem += "_";
        return stem + ext;
    }

    /// <summary>The name, or "name (2).ext", "name (3).ext" and so on, whichever isn't taken in the folder yet.</summary>
    public static string UniqueName(string folder, string name)
    {
        if (!File.Exists(Path.Combine(folder, name))) return name;
        var ext = Path.GetExtension(name);
        var stem = name[..^ext.Length];
        for (var n = 2; ; n++)
        {
            var candidate = $"{stem} ({n}){ext}";
            if (!File.Exists(Path.Combine(folder, candidate))) return candidate;
        }
    }

    /// <summary>Paths as typed into a prompt: each in double quotes (a Windows file name has none inside) and followed by a space.</summary>
    public static string Quote(IEnumerable<string> paths)
    {
        var text = new StringBuilder();
        foreach (var path in paths) text.Append('"').Append(path).Append("\" ");
        return text.ToString();
    }

    /// <summary>
    /// Copies each of <paramref name="sources"/> into the session's attachments folder. A folder, a
    /// file that isn't there or can't be read, and a file over <paramref name="maxBytes"/> are left out
    /// and named in the result; the others are copied under a unique, safe name.
    /// </summary>
    public static AttachResult Copy(string sessionKey, IEnumerable<string> sources, long maxBytes = MaxBytes)
    {
        var attached = new List<AttachedFile>();
        var refused = new List<RefusedFile>();
        var folder = FolderFor(sessionKey);
        foreach (var source in sources)
        {
            var shown = string.IsNullOrWhiteSpace(source) ? "dropped item" : Path.GetFileName(source.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : source;
            if (string.IsNullOrWhiteSpace(source)) { refused.Add(new RefusedFile(shown, RefusedWhy.Unreadable)); continue; }
            if (Directory.Exists(source)) { refused.Add(new RefusedFile(shown, RefusedWhy.NotAFile)); continue; }
            string? dest = null;
            try
            {
                var info = new FileInfo(source);
                if (!info.Exists) { refused.Add(new RefusedFile(shown, RefusedWhy.Unreadable)); continue; }
                if (info.Length > maxBytes) { refused.Add(new RefusedFile(shown, RefusedWhy.TooLarge)); continue; }
                Directory.CreateDirectory(folder);
                var name = UniqueName(folder, SafeName(info.Name));
                dest = Path.Combine(folder, name);
                File.Copy(source, dest, overwrite: false);
                attached.Add(new AttachedFile(name, dest));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                if (dest is not null) { try { File.Delete(dest); } catch (IOException) { /* left behind; harmless */ } catch (UnauthorizedAccessException) { /* left behind; harmless */ } }
                refused.Add(new RefusedFile(shown, RefusedWhy.Unreadable));
            }
        }
        return new AttachResult(attached, refused);
    }

    /// <summary>The line for a successful drop: "Attached error.png" or "Attached 3 files"; null when nothing was attached.</summary>
    public static string? AttachedLine(AttachResult result) => result.Attached.Count switch
    {
        0 => null,
        1 => $"Attached {result.Attached[0].Name}",
        var n => $"Attached {n} files",
    };

    /// <summary>One line per refusal: what happened to the item and what to do about it.</summary>
    public static IEnumerable<string> RefusedLines(AttachResult result) => result.Refused.Select(r => r.Why switch
    {
        RefusedWhy.TooLarge => $"{r.Name} is over {MaxBytes / (1024 * 1024)} MB, so it wasn't attached. Share a smaller copy.",
        RefusedWhy.NotAFile => $"{r.Name} is a folder. Drop the files inside it, or zip it first.",
        _ => $"Couldn't read {r.Name}. Check that it still exists and that no other program has it locked.",
    });
}

using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>
/// Making a new folder on disk (History's Reorganize view adds subfolders with it). Choosing a
/// folder is the native Windows folder picker's job.
/// </summary>
public static partial class Folders
{
    [GeneratedRegex("[<>:\"/\\\\|?*\\x00-\\x1f]")]
    private static partial Regex InvalidName();

    [GeneratedRegex("^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();

    /// <summary>
    /// A full Windows path: one that starts at a drive (C:\...) or with a slash (\\server\share,
    /// \folder). "C:folder" and "folder\sub" are relative.
    /// </summary>
    public static bool IsAbsolute(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        static bool Separator(char c) => c is '\\' or '/';
        return Separator(path[0]) || (path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && Separator(path[2]));
    }

    /// <summary>Creates the folder <paramref name="name"/> inside <paramref name="parent"/>. Returns its full path.</summary>
    public static string MakeDir(string? parent, string? name)
    {
        var clean = (name ?? "").Trim();
        if (clean is "" or "." or "..") throw new UserError("Enter a folder name.");
        if (InvalidName().IsMatch(clean) || Reserved().IsMatch(clean) || clean[^1] is '.' or ' ')
            throw new UserError("Folder names cannot contain < > : \" / \\ | ? * or end with a dot or space.");
        if (!IsAbsolute(parent) || !Directory.Exists(parent)) throw new UserError("Open the folder to create it in first.");
        var target = Path.Combine(Path.GetFullPath(parent!), clean);
        if (Directory.Exists(target) || File.Exists(target)) throw new UserError($"{clean} already exists here.", 409);
        Directory.CreateDirectory(target);
        return target;
    }
}

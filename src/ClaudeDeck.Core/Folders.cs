namespace ClaudeDeck;

/// <summary>Folder paths as History files conversations under them. Choosing a folder is the native Windows folder picker's job.</summary>
public static class Folders
{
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
}

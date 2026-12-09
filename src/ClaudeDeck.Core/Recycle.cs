using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace ClaudeDeck;

/// <summary>
/// Moving a folder on disk to the Windows Recycle Bin, for History's Reorganize map (Delete with a
/// folder picked). It goes through .NET's own Recycle Bin call
/// (Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory with SendToRecycleBin), so it can be
/// restored from the Recycle Bin like any folder deleted in Explorer.
///
/// Refused before anything is touched: a drive, a link or junction (removing one through it could
/// reach what it points to), any folder that is or holds Windows, Program Files, ProgramData, the
/// user's own folder, Claude Code's folder or Claude Deck's (its data and its own files), a folder a
/// session is open in, and a folder with a file in use (checked by renaming it and back, which
/// Windows refuses while anything inside is open, so the Recycle Bin call never meets a locked file
/// and never shows an error box of its own).
/// </summary>
public static partial class Recycle
{
    [GeneratedRegex("^[a-z]:$")]
    private static partial Regex DriveLetter();

    [GeneratedRegex("^\\\\\\\\[^\\\\]+(\\\\[^\\\\]+)?$")]
    private static partial Regex NetworkShare();

    // The full path as it is shown: no slash on the end, except for a drive (C:\).
    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));

    private static string Norm(string path) => Path.GetFullPath(path).TrimEnd('\\', '/').ToLowerInvariant();

    private static bool Within(string inner, string outer) => inner == outer || inner.StartsWith(outer + "\\", StringComparison.Ordinal);

    /// <summary>Folders that must never go, nor any folder holding one of them.</summary>
    private static List<string> ProtectedFolders()
    {
        string?[] folders =
        [
            Environment.GetEnvironmentVariable("SystemRoot"), Environment.GetEnvironmentVariable("ProgramFiles"),
            Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramData"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), DeckPaths.ClaudeDir(), DeckPaths.DataDir(),
            AppContext.BaseDirectory, // Claude Deck's own files
        ];
        return folders.Where(p => !string.IsNullOrEmpty(p)).Select(p => Norm(p!)).ToList();
    }

    private static void RunRecycle(string full) => FileSystem.DeleteDirectory(full, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);

    /// <summary>
    /// The folders sessions are open in right now: Claude Deck's own sessions that are running, and
    /// every Claude session running outside it.
    /// </summary>
    public static List<string> OpenIn(IEnumerable<SessionView> sessions) =>
        sessions.Where(s => (s.IsExternal || s.State == "running") && !string.IsNullOrEmpty(s.Cwd)).Select(s => s.Cwd!).ToList();

    /// <summary>
    /// Why this folder can't go to the Recycle Bin, or null when it can. openIn: the folders
    /// sessions are open in.
    /// </summary>
    public static string? Refusal(string? target, IEnumerable<string?>? openIn = null)
    {
        if (!Folders.IsAbsolute(target?.Trim())) return "Choose a folder from the map.";
        var full = Full(target!);
        var me = Norm(full);
        if (DriveLetter().IsMatch(me) || NetworkShare().IsMatch(me)) return $"{full} is a whole drive.";
        FileSystemInfo info = new DirectoryInfo(full);
        if (!info.Exists) info = new FileInfo(full);
        if (!info.Exists) return $"Folder not found: {full}";
        if (info.LinkTarget is not null) return $"{full} is a link to another folder. Remove it in File Explorer instead.";
        if (info is not DirectoryInfo) return $"{full} isn't a folder.";
        var kept = ProtectedFolders().Find(p => Within(p, me));
        if (kept is not null) return kept == me ? $"{full} is a folder Windows, Claude Code or Claude Deck needs." : $"{full} holds {kept}, which Windows, Claude Code or Claude Deck needs.";
        var busy = (openIn ?? []).Where(cwd => !string.IsNullOrEmpty(cwd)).Select(cwd => Norm(cwd!)).FirstOrDefault(cwd => Within(cwd, me));
        if (busy is not null) return $"A session is open in {(busy == me ? "this folder" : busy)}. End or close it first.";
        return null;
    }

    /// <summary>Renames the folder and straight back: Windows refuses while a file inside is open.</summary>
    private static bool InUse(string full)
    {
        var aside = $"{full}.deck-check-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}";
        try
        {
            Directory.Move(full, aside);
        }
        catch (Exception ex)
        {
            return Trash.InUse(ex);
        }
        Directory.Move(aside, full);
        return false;
    }

    /// <summary>
    /// Moves the folder (and everything in it) to the Recycle Bin. Returns its full path.
    /// run: the Recycle Bin call, replaceable in tests.
    /// </summary>
    public static string RecycleFolder(string? target, IEnumerable<string?>? openIn = null, Action<string>? run = null)
    {
        var why = Refusal(target, openIn);
        if (why is not null) throw new UserError(why, why.StartsWith("Folder not found", StringComparison.Ordinal) ? 404 : 409);
        var full = Full(target!);
        if (InUse(full)) throw new UserError($"Windows says something in {full} is in use. Close it and try again.", 409);
        try
        {
            (run ?? RunRecycle)(full);
        }
        catch (Exception ex)
        {
            throw new UserError($"Couldn't move {full} to the Recycle Bin: {ex.Message}", 500);
        }
        if (Directory.Exists(full)) throw new UserError($"{full} is still there: Windows didn't move it to the Recycle Bin.", 500);
        return full;
    }
}

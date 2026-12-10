using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>One kind of file the settings editor opens. Kind is "json" (a settings file) or "text" (a CLAUDE.md).</summary>
public sealed record SettingsScope(string Id, string Kind, string Label, bool NeedsFolder);

/// <summary>A scope resolved to its file. Folder is the project folder, for the scopes that have one.</summary>
public sealed record SettingsTarget(string Scope, string Kind, string Label, string Path, string? Folder);

/// <summary>
/// A file as the editor loads it. Stamp is the file's modification time (ticks), null when the file
/// doesn't exist, and -1 when it kept changing while it was read. Hand it back to
/// <see cref="SettingsFiles.Write"/> or <see cref="SettingsFiles.Restore"/> as the base stamp.
/// </summary>
public sealed record SettingsFile(string Scope, string Kind, string Label, string Path, string? Folder, bool Exists, string Text, long? Stamp, string? BackupPath = null);

/// <summary>One backup: its file name, size in bytes, and when it was made (milliseconds since 1970).</summary>
public sealed record SettingsBackup(string Name, long Size, long? SavedAt);

public sealed record SettingsBackupList(string Path, IReadOnlyList<SettingsBackup> Backups);

/// <summary>
/// Read and write Claude Code settings and memory files, with a backup before every write. This is
/// the only code that writes Claude Code's settings files.
/// </summary>
public static class SettingsFiles
{
    private const int MaxBackups = 30;

    public static readonly IReadOnlyList<SettingsScope> Scopes =
    [
        new("user", "json", "User settings", false),
        new("project", "json", "Project settings (shared)", true),
        new("local", "json", "Project settings (local, not committed)", true),
        new("memory-user", "text", "User memory (CLAUDE.md)", false),
        new("memory-project", "text", "Project memory (CLAUDE.md)", true),
    ];

    private static string FileOf(string scope, string? folder) => Path.GetFullPath(scope switch
    {
        "user" => Path.Combine(DeckPaths.ClaudeDir(), "settings.json"),
        "project" => Path.Combine(folder!, ".claude", "settings.json"),
        "local" => Path.Combine(folder!, ".claude", "settings.local.json"),
        "memory-user" => Path.Combine(DeckPaths.ClaudeDir(), "CLAUDE.md"),
        _ => Path.Combine(folder!, "CLAUDE.md"),
    });

    /// <summary>A full path: it starts with a slash, or with a drive letter, a colon and a slash.</summary>
    internal static bool IsAbsolute(string path) =>
        path.Length > 0 && (IsSeparator(path[0]) || (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && IsSeparator(path[2])));

    private static bool IsSeparator(char ch) => ch is '\\' or '/';

    /// <summary>The folder's full path, without a trailing slash (a drive's root keeps its own).</summary>
    internal static string FullFolder(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    public static SettingsTarget ResolveTarget(string? scope, string? folder = null)
    {
        var def = Scopes.FirstOrDefault(s => s.Id == scope) ?? throw new UserError($"Unknown settings scope: {scope}");
        string? dir = null;
        if (def.NeedsFolder)
        {
            if (string.IsNullOrEmpty(folder) || !IsAbsolute(folder)) throw new UserError("Choose a project folder first.");
            if (File.Exists(folder)) throw new UserError($"Not a folder: {folder}");
            if (!Directory.Exists(folder)) throw new UserError($"Folder not found: {folder}");
            dir = FullFolder(folder);
        }
        return new SettingsTarget(def.Id, def.Kind, def.Label, FileOf(def.Id, dir), dir);
    }

    private readonly record struct FileStat(long Stamp, long Size);

    /// <summary>The file's modification time and size, or null when there is no file. A symbolic link gives the file it points to.</summary>
    private static FileStat? Stat(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is FileInfo real) info = real;
            return info.Exists ? new FileStat(info.LastWriteTimeUtc.Ticks, info.Length) : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    // The file's modification time is taken before and after reading it, and the read is repeated if
    // they differ: text read while something else was writing must never be paired with the newer
    // time, or saving it later would pass the "changed on disk" check and undo that write.
    public static SettingsFile Read(string? scope, string? folder = null)
    {
        var t = ResolveTarget(scope, folder);
        for (var attempt = 0; ; attempt++)
        {
            var text = "";
            var exists = false;
            long? stamp = null;
            var before = Stat(t.Path);
            if (before is { } found)
            {
                try
                {
                    text = JsonFiles.ReadText(t.Path);
                    exists = true;
                    stamp = found.Stamp;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { /* gone since the line above */ }
            }
            var after = Stat(t.Path);
            var steady = before == after;
            if (steady || attempt >= 4) return new SettingsFile(t.Scope, t.Kind, t.Label, t.Path, t.Folder, exists, text, steady ? stamp : -1);
        }
    }

    /// <summary>Keeps the file's own byte-order mark and line endings: the editor works in plain \n text.</summary>
    private static string InFileFormat(string file, string text)
    {
        string raw;
        try { raw = Encoding.UTF8.GetString(File.ReadAllBytes(file)); } catch { return text; }
        var result = raw.Contains("\r\n", StringComparison.Ordinal) ? Regex.Replace(text, "\r?\n", "\r\n") : text;
        if (raw.StartsWith('﻿') && !result.StartsWith('﻿')) result = "﻿" + result;
        return result;
    }

    private static string BackupDir(SettingsTarget target)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(target.Path.ToLowerInvariant()))).ToLowerInvariant()[..10];
        return Path.Combine(DeckPaths.DataDir(), "backups", $"{target.Scope}-{hash}");
    }

    /// <summary>The time now as a file name: 2026-01-31T09-05-07-123Z.</summary>
    private static string StampName() =>
        DateTimeOffset.FromUnixTimeMilliseconds(Clock.Now()).UtcDateTime.ToString("yyyy-MM-dd'T'HH-mm-ss-fff'Z'", CultureInfo.InvariantCulture);

    private static string? Backup(SettingsTarget target)
    {
        if (!File.Exists(target.Path)) return null;
        var dir = BackupDir(target);
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, StampName() + Path.GetExtension(target.Path));
        File.Copy(target.Path, dest, overwrite: true);
        File.WriteAllText(Path.Combine(dir, "source.txt"), target.Path, new UTF8Encoding(false));
        foreach (var old in ListBackupFiles(dir).Skip(MaxBackups)) File.Delete(Path.Combine(dir, old.Name));
        return dest;
    }

    private static readonly Regex StampedName = new(@"^([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2})-([0-9]{2})-([0-9]{2})-([0-9]{3})Z\z");

    private static List<SettingsBackup> ListBackupFiles(string dir)
    {
        string[] names;
        try { names = Directory.GetFiles(dir).Select(f => Path.GetFileName(f)).Where(n => n != "source.txt").ToArray(); }
        catch { return []; }
        // Names are ISO timestamps, so they sort chronologically. (Copying a file keeps the source's
        // modification time on Windows, so file times would give the wrong order.)
        return names.OrderByDescending(n => n, StringComparer.Ordinal).Select(name =>
        {
            var size = new FileInfo(Path.Combine(dir, name)).Length;
            var match = StampedName.Match(Regex.Replace(name, @"\.[^.]+\z", ""));
            long? savedAt = match.Success && DateTimeOffset.TryParseExact(
                $"{match.Groups[1].Value}:{match.Groups[2].Value}:{match.Groups[3].Value}.{match.Groups[4].Value}Z", "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at.ToUnixTimeMilliseconds() : null;
            return new SettingsBackup(name, size, savedAt);
        }).ToList();
    }

    private static void Validate(SettingsTarget target, string? text)
    {
        if (text is null) throw new UserError("File content must be text.");
        if (target.Kind != "json") return;
        bool isObject;
        try
        {
            using var parsed = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 512 });
            isObject = parsed.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException ex)
        {
            throw new UserError($"Not valid JSON: {ex.Message}");
        }
        if (!isObject) throw new UserError("Settings must be a JSON object.");
    }

    // baseStamp is the modification time the editor loaded (null: the file didn't exist). If Claude
    // Code (or anything else) created, changed or removed the file since, refuse unless force is set,
    // so edits are never silently lost.
    private static void RefuseIfChanged(string? scope, string? folder, long? baseStamp, bool force)
    {
        var current = Read(scope, folder);
        if (!force && baseStamp != current.Stamp)
            throw new UserError("This file changed on disk since you opened it. Reload to see the new version, or save again to overwrite it.", 409);
    }

    /// <summary>
    /// The same steps as <see cref="JsonFiles.WriteTextAtomic"/>, for bytes: a temp file renamed over
    /// the target, written through a symbolic link so the link itself stays a link. Restoring a
    /// backup needs its exact bytes.
    /// </summary>
    private static void WriteAtomic(string target, byte[] bytes)
    {
        var file = target;
        try
        {
            if (new FileInfo(target).ResolveLinkTarget(returnFinalTarget: true) is { } real) file = real.FullName;
        }
        catch { /* doesn't exist yet */ }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = $"{file}.{Environment.ProcessId}.{Clock.Now()}.tmp";
        File.WriteAllBytes(tmp, bytes);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tmp, file, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 8 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(40 * (attempt + 1));
            }
            catch
            {
                try { File.Delete(tmp); } catch { /* already gone */ }
                throw;
            }
        }
    }

    /// <summary>
    /// Saves the editor's text: checked, refused with 409 if the file changed since baseStamp was
    /// read (unless force), backed up, then written. Returns the file as it is now, with the backup made.
    /// </summary>
    public static SettingsFile Write(string? scope, string? folder, string? text, long? baseStamp, bool force = false)
    {
        var target = ResolveTarget(scope, folder);
        Validate(target, text);
        RefuseIfChanged(scope, folder, baseStamp, force);
        var backupPath = Backup(target);
        WriteAtomic(target.Path, new UTF8Encoding(false).GetBytes(InFileFormat(target.Path, text!)));
        return Read(scope, folder) with { BackupPath = backupPath };
    }

    public static SettingsBackupList ListBackups(string? scope, string? folder = null)
    {
        var target = ResolveTarget(scope, folder);
        return new SettingsBackupList(target.Path, ListBackupFiles(BackupDir(target)));
    }

    // Backups are named by the time they were made (see Backup); nothing else in the folder is one.
    private static readonly Regex BackupName = new(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}-[0-9]{2}-[0-9]{2}-[0-9]{3}Z(\.[A-Za-z0-9_]+)?\z");

    /// <summary>Like Write: refused if the file changed since the editor loaded it (baseStamp).</summary>
    public static SettingsFile Restore(string? scope, string? folder, string? name, long? baseStamp, bool force = false)
    {
        var target = ResolveTarget(scope, folder);
        if (name is null || !BackupName.IsMatch(name)) throw new UserError("Invalid backup name.");
        var source = Path.Combine(BackupDir(target), name);
        if (!File.Exists(source)) throw new UserError("That backup no longer exists.", 404);
        Validate(target, JsonFiles.ReadText(source));
        RefuseIfChanged(scope, folder, baseStamp, force);
        var backupPath = Backup(target);
        WriteAtomic(target.Path, File.ReadAllBytes(source)); // the backup's own bytes, BOM and line endings included
        return Read(scope, folder) with { BackupPath = backupPath };
    }
}

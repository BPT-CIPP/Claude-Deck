using System.Text;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class SettingsFilesTests
{
    public SettingsFilesTests() => Box.Use();

    /// <summary>
    /// A Claude Code config folder of the test's own, so its user settings.json starts missing and no
    /// other test sees it. The sandbox's own folder comes back when it's disposed.
    /// </summary>
    private sealed class OwnClaudeDir : IDisposable
    {
        public string Dir { get; } = Path.Combine(Box.Root, $"claude-{Guid.NewGuid().ToString()[..8]}");
        public string UserFile => Path.Combine(Dir, "settings.json");

        public OwnClaudeDir()
        {
            Directory.CreateDirectory(Dir);
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Dir);
        }

        public void Dispose() => Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Box.ClaudeDir);
    }

    private static string Project(string name)
    {
        var dir = Path.Combine(Box.Root, $"{name}-{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Stands in for Claude Code changing the file after the editor loaded it.</summary>
    private static void TouchLater(string file, int seconds) => File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(seconds));

    /// <summary>Backups are named by the millisecond; two saves in the same one would share a name.</summary>
    private static void NextMillisecond() => Thread.Sleep(5);

    [Fact]
    public void Reads_a_missing_file_as_empty_and_creates_it_on_save()
    {
        using var claude = new OwnClaudeDir();
        var r = SettingsFiles.Read("user");
        Assert.False(r.Exists);
        Assert.Null(r.Stamp);
        Assert.Equal(claude.UserFile, r.Path);
        var w = SettingsFiles.Write("user", null, "{\"model\":\"opus\"}\n", null);
        Assert.True(w.Exists);
        Assert.Null(w.BackupPath); // nothing to back up the first time
        Assert.Equal("{\"model\":\"opus\"}\n", File.ReadAllText(claude.UserFile));
    }

    [Fact]
    public void Backs_up_before_overwriting_and_refuses_stale_writes()
    {
        using var claude = new OwnClaudeDir();
        SettingsFiles.Write("user", null, "{\"model\":\"opus\"}\n", null);
        NextMillisecond();
        var r = SettingsFiles.Read("user");
        var w = SettingsFiles.Write("user", null, "{\"model\":\"sonnet\"}", r.Stamp);
        Assert.NotNull(w.BackupPath);
        Assert.True(File.Exists(w.BackupPath));
        Assert.Equal("{\"model\":\"opus\"}\n", File.ReadAllText(w.BackupPath));

        TouchLater(claude.UserFile, 5);
        var stale = Assert.Throws<UserError>(() => SettingsFiles.Write("user", null, "{\"model\":\"haiku\"}", w.Stamp));
        Assert.Equal(409, stale.Status);
        Assert.Equal("{\"model\":\"sonnet\"}", File.ReadAllText(claude.UserFile)); // left as it was
        NextMillisecond();
        var forced = SettingsFiles.Write("user", null, "{\"model\":\"haiku\"}", w.Stamp, force: true);
        Assert.Equal("{\"model\":\"haiku\"}", File.ReadAllText(forced.Path));
    }

    [Fact]
    public void Rejects_invalid_JSON_and_non_objects()
    {
        using var claude = new OwnClaudeDir();
        var r = SettingsFiles.Read("user");
        Assert.StartsWith("Not valid JSON", Assert.Throws<UserError>(() => SettingsFiles.Write("user", null, "{nope", r.Stamp)).Message);
        Assert.Contains("JSON object", Assert.Throws<UserError>(() => SettingsFiles.Write("user", null, "[1,2]", r.Stamp)).Message);
        Assert.Contains("JSON object", Assert.Throws<UserError>(() => SettingsFiles.Write("user", null, "null", r.Stamp)).Message);
        Assert.Equal("File content must be text.", Assert.Throws<UserError>(() => SettingsFiles.Write("user", null, null, r.Stamp)).Message);
        Assert.False(File.Exists(claude.UserFile));
    }

    [Fact]
    public void Lists_backups_newest_first_and_restores_one()
    {
        using var claude = new OwnClaudeDir();
        SettingsFiles.Write("user", null, "{\"model\":\"opus\"}\n", null);
        foreach (var model in new[] { "sonnet", "haiku" })
        {
            NextMillisecond();
            SettingsFiles.Write("user", null, $"{{\"model\":\"{model}\"}}", SettingsFiles.Read("user").Stamp);
        }

        var list = SettingsFiles.ListBackups("user");
        Assert.Equal(claude.UserFile, list.Path);
        var backups = list.Backups;
        Assert.Equal(2, backups.Count);
        Assert.True(string.CompareOrdinal(backups[0].Name, backups[1].Name) > 0, "newest first");
        Assert.True(backups[0].SavedAt > 0);
        Assert.InRange(backups[0].SavedAt!.Value, Clock.Now() - 60_000, Clock.Now());
        Assert.EndsWith(".json", backups[0].Name);
        var oldest = backups[^1];

        var now = SettingsFiles.Read("user");
        TouchLater(claude.UserFile, 9);
        // Refused: the file changed since it was loaded.
        Assert.Equal(409, Assert.Throws<UserError>(() => SettingsFiles.Restore("user", null, oldest.Name, now.Stamp)).Status);
        NextMillisecond();
        var restored = SettingsFiles.Restore("user", null, oldest.Name, SettingsFiles.Read("user").Stamp);
        Assert.Equal("{\"model\":\"opus\"}\n", restored.Text);
        Assert.NotNull(restored.BackupPath); // what it replaced was backed up first
        Assert.Equal("{\"model\":\"haiku\"}", File.ReadAllText(restored.BackupPath));

        Assert.Equal("Invalid backup name.", Assert.Throws<UserError>(() => SettingsFiles.Restore("user", null, @"..\secret.json", null)).Message);
        // Not a backup, though it is in the folder.
        Assert.Equal("Invalid backup name.", Assert.Throws<UserError>(() => SettingsFiles.Restore("user", null, "source.txt", null)).Message);
        Assert.Equal(404, Assert.Throws<UserError>(() => SettingsFiles.Restore("user", null, "2001-01-01T00-00-00-000Z.json", null)).Status);
    }

    [Fact]
    public void Restoring_puts_back_the_backups_own_bytes()
    {
        var proj = Project("restore-bytes");
        var file = Path.Combine(proj, "CLAUDE.md");
        File.WriteAllText(file, "﻿# Old\r\nnotes\r\n", new UTF8Encoding(false));
        NextMillisecond();
        var w = SettingsFiles.Write("memory-project", proj, "# New\n", SettingsFiles.Read("memory-project", proj).Stamp);
        var name = Path.GetFileName(w.BackupPath)!;
        NextMillisecond();
        SettingsFiles.Restore("memory-project", proj, name, SettingsFiles.Read("memory-project", proj).Stamp);
        Assert.Equal(Encoding.UTF8.GetBytes("﻿# Old\r\nnotes\r\n"), File.ReadAllBytes(file));
    }

    [Fact]
    public void A_file_that_appeared_after_the_editor_found_none_is_not_overwritten()
    {
        var proj = Project("appeared");
        Directory.CreateDirectory(Path.Combine(proj, ".claude"));
        var r = SettingsFiles.Read("project", proj);
        Assert.Null(r.Stamp);
        File.WriteAllText(r.Path, "{\"from\":\"claude\"}");
        Assert.Equal(409, Assert.Throws<UserError>(() => SettingsFiles.Write("project", proj, "{}", r.Stamp)).Status);
        Assert.Equal("{\"from\":\"claude\"}", File.ReadAllText(r.Path));
    }

    [Fact]
    public void A_file_removed_after_the_editor_loaded_it_is_not_recreated()
    {
        var proj = Project("removed");
        Directory.CreateDirectory(Path.Combine(proj, ".claude"));
        var file = Path.Combine(proj, ".claude", "settings.json");
        File.WriteAllText(file, "{}");
        var r = SettingsFiles.Read("project", proj);
        File.Delete(file);
        Assert.Equal(409, Assert.Throws<UserError>(() => SettingsFiles.Write("project", proj, "{\"a\":1}", r.Stamp)).Status);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Saving_keeps_the_files_byte_order_mark_and_Windows_line_endings()
    {
        var proj = Project("format");
        var file = Path.Combine(proj, "CLAUDE.md");
        File.WriteAllText(file, "﻿# Notes\r\nold\r\n", new UTF8Encoding(false));
        var r = SettingsFiles.Read("memory-project", proj);
        Assert.Equal("# Notes\r\nold\r\n", r.Text);
        SettingsFiles.Write("memory-project", proj, "# Notes\nnew\n", r.Stamp);
        Assert.Equal(Encoding.UTF8.GetBytes("﻿# Notes\r\nnew\r\n"), File.ReadAllBytes(file));
    }

    [Fact]
    public void Saving_through_a_symbolic_link_writes_the_file_it_points_to_and_keeps_the_link()
    {
        var real = Path.Combine(Box.Root, $"dotfiles-settings-{Guid.NewGuid().ToString()[..8]}.json");
        File.WriteAllText(real, "{}");
        var proj = Project("linked");
        Directory.CreateDirectory(Path.Combine(proj, ".claude"));
        var link = Path.Combine(proj, ".claude", "settings.json");
        try { File.CreateSymbolicLink(link, real); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Windows allows symbolic links only with Developer Mode or as an administrator; nothing to test here.
            return;
        }
        SettingsFiles.Write("project", proj, "{\"a\":1}", SettingsFiles.Read("project", proj).Stamp);
        Assert.NotNull(new FileInfo(link).LinkTarget); // still a link
        Assert.Equal("{\"a\":1}", File.ReadAllText(real));
    }

    [Fact]
    public void Project_scopes_need_an_existing_folder_and_write_under_dot_claude()
    {
        Assert.Contains("project folder", Assert.Throws<UserError>(() => SettingsFiles.Read("project", "")).Message);
        Assert.Contains("project folder", Assert.Throws<UserError>(() => SettingsFiles.Read("project", @"relative\dir")).Message);
        Assert.Contains("not found", Assert.Throws<UserError>(() => SettingsFiles.Read("project", Path.Combine(Box.Root, "missing"))).Message);
        var notFolder = Path.Combine(Box.Root, $"a-file-{Guid.NewGuid().ToString()[..8]}.txt");
        File.WriteAllText(notFolder, "");
        Assert.StartsWith("Not a folder", Assert.Throws<UserError>(() => SettingsFiles.Read("local", notFolder)).Message);
        Assert.StartsWith("Unknown settings scope", Assert.Throws<UserError>(() => SettingsFiles.Read("managed")).Message);

        var proj = Project("proj");
        var w = SettingsFiles.Write("local", proj + @"\", "{}", null);
        Assert.Equal(Path.Combine(proj, ".claude", "settings.local.json"), w.Path);
        Assert.Equal(proj, w.Folder);
        var mem = SettingsFiles.Write("memory-project", proj, "# Notes\n", null);
        Assert.Equal(Path.Combine(proj, "CLAUDE.md"), mem.Path);
        Assert.Equal("text", mem.Kind);
        Assert.Equal("Project memory (CLAUDE.md)", mem.Label);
    }

    [Fact]
    public void Keeps_the_newest_thirty_backups()
    {
        var proj = Project("pruned");
        for (var i = 0; i < 33; i++)
        {
            SettingsFiles.Write("memory-project", proj, $"# {i}\n", SettingsFiles.Read("memory-project", proj).Stamp);
            NextMillisecond();
        }
        var backups = SettingsFiles.ListBackups("memory-project", proj).Backups;
        Assert.Equal(30, backups.Count);
        // The newest backup holds what the last save replaced.
        Assert.Equal("# 31\n", SettingsFiles.Restore("memory-project", proj, backups[0].Name, SettingsFiles.Read("memory-project", proj).Stamp).Text);
    }
}

using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class HistoryFoldersTests
{
    private static readonly string FoldersFile = Path.Combine(Box.DataDir, "history-folders.json");
    private static readonly string NamesFile = Path.Combine(Box.DataDir, "history-folder-names.json");
    private static readonly string TitlesFile = Path.Combine(Box.DataDir, "history-titles.json");
    private static readonly string ColorsFile = Path.Combine(Box.DataDir, "history-colors.json");

    private readonly string a = Guid.NewGuid().ToString();
    private readonly string b = Guid.NewGuid().ToString();
    private readonly List<Conversation> sessions;

    /// <summary>Every test starts with no notes kept, so none depends on what another left.</summary>
    public HistoryFoldersTests()
    {
        Box.Use();
        foreach (var file in new[] { FoldersFile, NamesFile, TitlesFile, ColorsFile }) File.Delete(file);
        sessions =
        [
            new Conversation { SessionId = a, Cwd = @"C:\work\demo", CustomTitle = "Demo" },
            new Conversation { SessionId = b, Cwd = @"C:\work\other", CustomTitle = "Other" },
            new Conversation { SessionId = Guid.NewGuid().ToString(), Cwd = null, CustomTitle = "No folder" },
        ];
    }

    /// <summary>A conversation with one real prompt, where Claude Code keeps it. Returns its session id.</summary>
    private static string Transcript(string cwd, string prompt)
    {
        var sid = Guid.NewGuid().ToString();
        var dir = Path.Combine(Box.ClaudeDir, "projects", $"C--folders-{sid[..8]}");
        Directory.CreateDirectory(dir);
        var record = new JsonObject
        {
            ["type"] = "user", ["sessionId"] = sid, ["cwd"] = cwd, ["timestamp"] = "2026-09-25T10:00:00Z",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = prompt },
        };
        File.WriteAllText(Path.Combine(dir, $"{sid}.jsonl"), record.ToJsonString() + "\n");
        return sid;
    }

    private static HistoryIndex Index()
    {
        var index = new HistoryIndex(Path.Combine(Box.Root, $"history-{Guid.NewGuid():N}.json"));
        index.Refresh();
        return index;
    }

    [Fact]
    public void The_folder_tree_starts_at_the_default_folder_and_holds_only_folders_with_conversations()
    {
        HistoryEntry At(string? folder, long updated) => new(new Conversation { SessionId = Guid.NewGuid().ToString(), UpdatedAt = updated }, null, folder, null);
        var older = At(@"C:\code\a", 1);
        var newer = At(@"c:\CODE\A\", 2); // the same folder, cased and ended differently
        var entries = new[]
        {
            older, newer, At(@"C:\code\a\b", 3), At(@"C:\code\x\y\z", 4), At(@"C:\code", 5),
            At(@"D:\other\proj", 6), At(@"C:\Users\me\tmp", 7), At(null, 8), At(@"\\server\share\team", 9),
        };

        var tree = HistoryFolders.Tree(entries, @"C:\code\");

        string Shape(FolderBranch b) => $"{b.Name}={b.Entries.Count}" + (b.Children.Count == 0 ? "" : "[" + string.Join(",", b.Children.Select(Shape)) + "]");
        // The default folder first; inside it, a folder leading to just one other is joined with it.
        // Elsewhere, folders from their drive (or network share) down, joined the same way. No folder: left out.
        Assert.Equal([@"C:\code=1[a=2[b=1],x\y\z=1]", @"C:\Users\me\tmp=1", @"D:\other\proj=1", @"\\server\share\team=1"], tree.Select(Shape));
        Assert.Equal([newer, older], tree[0].Children[0].Entries); // most recent first
        Assert.Equal([@"C:\code", @"C:\code\a", @"C:\code\a\b", @"C:\code\x\y\z", @"C:\Users\me\tmp", @"D:\other\proj", @"\\server\share\team"],
            new[] { tree[0], tree[0].Children[0], tree[0].Children[0].Children[0], tree[0].Children[1], tree[1], tree[2], tree[3] }.Select(b => b.Path));

        // No default folder (or none of it in History): every folder from its drive down.
        Assert.Equal([@"C:=0[code=1[a=2[b=1],x\y\z=1],Users\me\tmp=1]", @"D:\other\proj=1", @"\\server\share\team=1"], HistoryFolders.Tree(entries, null).Select(Shape));
    }

    [Fact]
    public void A_conversation_is_filed_where_it_was_started_until_it_is_moved_and_can_be_put_back()
    {
        Assert.Equal([(@"C:\work\demo", null), (@"C:\work\other", null), (null, null)], HistoryFolders.Annotate(sessions).Select(m => (m.Folder, m.MovedFrom)));
        HistoryFolders.Set(a, @"C:\work\other");
        var list = HistoryFolders.Annotate(sessions);
        Assert.Equal((@"C:\work\other", @"C:\work\demo"), (list[0].Folder, list[0].MovedFrom));
        Assert.Equal((@"C:\work\other", null), (list[1].Folder, list[1].MovedFrom)); // the others are untouched
        Assert.Equal(@"C:\work\demo", list[0].Meta.Cwd); // where it resumes from is unchanged
        // The same folder, differently cased: Windows paths, so not a move.
        HistoryFolders.Set(a, @"c:\WORK\demo");
        list = HistoryFolders.Annotate(sessions);
        Assert.Null(list[0].MovedFrom);
        HistoryFolders.Set(a, null);
        Assert.Empty(HistoryFolders.Load());
        Assert.Equal(@"C:\work\demo", HistoryFolders.Annotate(sessions)[0].Folder);
    }

    [Fact]
    public void Only_a_real_session_id_and_a_full_folder_path_are_accepted()
    {
        Assert.Contains("Invalid session ID", Assert.Throws<UserError>(() => HistoryFolders.Set("nope", @"C:\x")).Message);
        Assert.Contains("Invalid session ID", Assert.Throws<UserError>(() => HistoryFolders.Set(null, @"C:\x")).Message);
        Assert.Contains("Choose a folder", Assert.Throws<UserError>(() => HistoryFolders.Set(a, @"relative\path")).Message);
        Assert.Contains("Choose a folder", Assert.Throws<UserError>(() => HistoryFolders.Set(a, "   ")).Message);
        // Kept without the spaces around it; an empty folder puts it back, as null does.
        Assert.Equal(@"C:\kept", HistoryFolders.Set(a, @"  C:\kept ")[a]);
        Assert.Empty(HistoryFolders.Set(a, ""));
        // A file edited by hand: entries that aren't an id and a path are left out.
        File.WriteAllText(FoldersFile, new JsonObject { [a] = @"C:\kept", ["nope"] = @"C:\x", [b] = 7 }.ToJsonString());
        Assert.Equal(new Dictionary<string, string> { [a] = @"C:\kept" }, HistoryFolders.Load());
        File.WriteAllText(FoldersFile, "[1, 2]");
        Assert.Empty(HistoryFolders.Load());
    }

    [Fact]
    public void A_folder_can_be_given_a_name_in_History_which_never_renames_it_on_disk()
    {
        var real = Path.Combine(Box.Root, $"Real Folder {Guid.NewGuid():N}");
        Directory.CreateDirectory(real);
        Assert.Empty(HistoryFolders.Names());
        HistoryFolders.Rename(real, "  Client   work  ");
        // Keyed by the path in lower case, spaces tidied.
        Assert.Equal(new Dictionary<string, string> { [real.ToLowerInvariant()] = "Client work" }, HistoryFolders.Names());
        Assert.Equal("Client work", HistoryFolders.NameOf(real.ToUpperInvariant()));
        Assert.True(Directory.Exists(real)); // the folder on disk keeps its name
        HistoryFolders.Rename(real.ToUpperInvariant(), "Renamed again");
        Assert.Equal(["Renamed again"], HistoryFolders.Names().Values); // the same folder however it is cased
        // An empty name goes back to showing the path.
        HistoryFolders.Rename(real, "");
        Assert.Empty(HistoryFolders.Names());
        Assert.Null(HistoryFolders.NameOf(real));
        HistoryFolders.Rename(real, "x");
        HistoryFolders.Rename(real, null);
        Assert.Empty(HistoryFolders.Names());
        Assert.Contains("Choose a folder", Assert.Throws<UserError>(() => HistoryFolders.Rename("relative", "x")).Message);
        Assert.Contains("Choose a folder", Assert.Throws<UserError>(() => HistoryFolders.Rename(null, "x")).Message);
        HistoryFolders.Rename(real, new string('x', HistoryFolders.MaxName));
        Assert.Contains("characters or fewer", Assert.Throws<UserError>(() => HistoryFolders.Rename(real, new string('x', HistoryFolders.MaxName + 1))).Message);
        // A file edited by hand: entries that aren't a full path and a name are left out.
        File.WriteAllText(NamesFile, new JsonObject { [@"c:\kept"] = "Kept", ["relative"] = "x", [@"c:\blank"] = "  ", [@"c:\num"] = 3 }.ToJsonString());
        Assert.Equal(new Dictionary<string, string> { [@"c:\kept"] = "Kept" }, HistoryFolders.Names());
    }

    [Fact]
    public void Notes_for_conversations_that_are_gone_are_forgotten()
    {
        HistoryFolders.Set(a, @"C:\work\other");
        HistoryFolders.Set(b, @"C:\work\demo");
        Assert.Equal([b], HistoryFolders.Prune([b]).Keys);
        Assert.Equal([b], HistoryFolders.Load().Keys);
    }

    [Fact]
    public void A_conversation_is_listed_under_the_name_its_session_was_given_until_that_name_is_cleared()
    {
        List<string?> Listed() => HistoryFolders.WithTitles(HistoryFolders.Annotate(sessions)).Select(m => m.Title).ToList();
        Assert.Equal(["Demo", "Other", "No folder"], Listed());
        HistoryFolders.SetTitles(new Dictionary<string, string?> { [a] = "  Renamed in Sessions  ", ["not-an-id"] = "x" });
        Assert.Equal(new Dictionary<string, string> { [a] = "Renamed in Sessions" }, HistoryFolders.Titles());
        Assert.Equal(["Renamed in Sessions", "Other", "No folder"], Listed());
        Assert.Equal("Renamed in Sessions", HistoryFolders.GivenName(a));
        Assert.Equal("", HistoryFolders.GivenName(b));
        // Forgotten with its conversation, and when the name is cleared.
        HistoryFolders.SetTitles(new Dictionary<string, string?> { [b] = "Second" });
        Assert.Equal([a], HistoryFolders.PruneTitles([a]).Keys);
        HistoryFolders.SetTitles(new Dictionary<string, string?> { [a] = "" });
        Assert.Empty(HistoryFolders.Titles());
        Assert.Equal(["Demo", "Other", "No folder"], Listed());
        // A long name is cut to what a session name may be.
        HistoryFolders.SetTitle(a, new string('n', 200));
        Assert.Equal(120, HistoryFolders.GivenName(a).Length);
    }

    [Fact]
    public void The_titles_file_is_written_only_when_a_name_changes()
    {
        HistoryFolders.SetTitles(new Dictionary<string, string?> { [a] = "Kept" });
        var written = File.GetLastWriteTimeUtc(TitlesFile);
        File.SetLastWriteTimeUtc(TitlesFile, written.AddHours(-1));
        HistoryFolders.SetTitles(new Dictionary<string, string?> { [a] = "Kept", [b] = "" });
        Assert.Equal(written.AddHours(-1), File.GetLastWriteTimeUtc(TitlesFile));
    }

    [Fact]
    public void History_lists_each_conversation_with_its_folder_its_given_name_and_whether_it_is_open()
    {
        var one = Transcript(@"C:\work\demo", "Fix the build");
        var two = Transcript(@"C:\work\other", "Write the docs");
        var history = Index();
        HistoryFolders.Move(history, one, @"C:\work\filed");
        HistoryFolders.Rename(@"C:\work\filed", "Filed");
        SessionView[] live =
        [
            new() { Id = "t1", Kind = "embedded", Name = "Build fixes", Color = "rose", State = "running", SessionId = one },
            new() { Id = "t2", Kind = "embedded", Name = "Ended one", State = "ended", SessionId = two },
            new() { Id = "pid:1", Kind = "external", Name = "Outside", Color = "cyan", State = "running", SessionId = a },
        ];

        var view = HistoryFolders.View(history, live);
        var first = view.Sessions.Single(m => m.SessionId == one);
        Assert.Equal(("Build fixes", @"C:\work\filed", @"C:\work\demo"), (first.Title, first.Folder, first.MovedFrom));
        var second = view.Sessions.Single(m => m.SessionId == two);
        // An ended session still names its conversation; it no longer counts as open.
        Assert.Equal(("Ended one", @"C:\work\other", null), (second.Title, second.Folder, second.MovedFrom));
        Assert.Equal("Filed", view.FolderNames[@"c:\work\filed"]);
        Assert.Equal([one, a], view.Live);
        // The names outlast the sessions; a session running outside Claude Deck names nothing.
        Assert.Equal(new Dictionary<string, string> { [one] = "Build fixes", [two] = "Ended one" }, HistoryFolders.Titles());
        Assert.Equal("Build fixes", HistoryFolders.View(history, []).Sessions.Single(m => m.SessionId == one).Title);
        // Tag colors too: each of Claude Deck's own sessions has one; one running outside has none.
        Assert.Equal(("rose", "slate"), (first.Color, second.Color));
        Assert.Equal(new Dictionary<string, string> { [one] = "rose", [two] = "slate" }, HistoryFolders.Colors());
        Assert.Equal("rose", HistoryFolders.View(history, []).Sessions.Single(m => m.SessionId == one).Color);
    }

    [Fact]
    public void A_conversation_keeps_one_of_the_seven_tag_colors_and_an_empty_one_takes_the_tag_away()
    {
        HistoryFolders.SetColor(a, "violet");
        HistoryFolders.SetColors(new Dictionary<string, string?> { [b] = "plaid", ["nope"] = "rose" });
        Assert.Equal(new Dictionary<string, string> { [a] = "violet" }, HistoryFolders.Colors());
        Assert.Equal(("violet", ""), (HistoryFolders.ColorOf(a), HistoryFolders.ColorOf(b)));
        HistoryFolders.SetColor(a, "");
        Assert.Empty(HistoryFolders.Colors());
        // A file edited by hand: a color that isn't a tag color is left out.
        File.WriteAllText(ColorsFile, $"{{\"{a}\":\"sage\",\"{b}\":\"chartreuse\"}}");
        Assert.Equal(new Dictionary<string, string> { [a] = "sage" }, HistoryFolders.Colors());
    }

    [Fact]
    public void Only_conversations_in_History_can_be_moved_and_a_batch_is_checked_before_any_is_moved()
    {
        var one = Transcript(@"C:\work\demo", "First");
        var two = Transcript(@"C:\work\demo", "Second");
        var history = Index();

        Assert.Contains("Invalid session ID", Assert.Throws<UserError>(() => HistoryFolders.Move(history, "nope", @"C:\x")).Message);
        Assert.Equal(404, Assert.Throws<UserError>(() => HistoryFolders.Move(history, a, @"C:\x")).Status);
        Assert.Contains("Choose the conversations", Assert.Throws<UserError>(() => HistoryFolders.Move(history, (HistoryMove[])[])).Message);
        Assert.Contains("Choose the conversations", Assert.Throws<UserError>(() => HistoryFolders.Move(history, (IReadOnlyCollection<HistoryMove?>?)null)).Message);
        var tooMany = Enumerable.Repeat(new HistoryMove(one, @"C:\x"), HistoryFolders.MaxMoves + 1).ToArray();
        Assert.Contains("Choose the conversations", Assert.Throws<UserError>(() => HistoryFolders.Move(history, tooMany)).Message);

        // One bad entry and nothing is moved.
        Assert.Equal(404, Assert.Throws<UserError>(() => HistoryFolders.Move(history, [new(one, @"C:\x"), new(a, @"C:\x")])).Status);
        Assert.Equal(404, Assert.Throws<UserError>(() => HistoryFolders.Move(history, [new(one, @"C:\x"), null])).Status);
        Assert.Contains("Choose a folder", Assert.Throws<UserError>(() => HistoryFolders.Move(history, [new(one, @"C:\x"), new(two, "relative")])).Message);
        Assert.Empty(HistoryFolders.Load());

        HistoryFolders.Move(history, [new(one, @"C:\x"), new(two, @" C:\y ")]);
        Assert.Equal(new Dictionary<string, string> { [one] = @"C:\x", [two] = @"C:\y" }, HistoryFolders.Load());
        HistoryFolders.Move(history, [new(one, null)]);
        Assert.Equal([two], HistoryFolders.Load().Keys);
        HistoryFolders.Move(history, two, null);
        Assert.Empty(HistoryFolders.Load());
    }

    [Fact]
    public void Tidying_keeps_the_notes_of_conversations_in_History_or_in_the_trash()
    {
        var kept = Transcript(@"C:\work\demo", "Kept");
        var trashed = Transcript(@"C:\work\demo", "Trashed");
        var history = Index();
        foreach (var id in new[] { kept, trashed, a })
        {
            HistoryFolders.Set(id, @"C:\filed");
            HistoryFolders.SetTitle(id, "Named");
            HistoryFolders.SetColor(id, "amber");
        }
        Trash.Delete(history, trashed, _ => false);

        HistoryFolders.Tidy(history);
        Assert.Equal(new[] { kept, trashed }.Order(), HistoryFolders.Load().Keys.Order());
        Assert.Equal(new[] { kept, trashed }.Order(), HistoryFolders.Titles().Keys.Order());
        Assert.Equal(new[] { kept, trashed }.Order(), HistoryFolders.Colors().Keys.Order());
    }
}

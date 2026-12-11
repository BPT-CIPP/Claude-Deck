using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class AttachmentsTests
{
    private static string Source(string name, int bytes = 10)
    {
        Box.Use();
        var dir = Directory.CreateTempSubdirectory("drop-").FullName;
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static string Key() => "s" + Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public void The_folder_is_one_per_session_under_the_data_folder()
    {
        Box.Use();
        var folder = Attachments.FolderFor("abc");
        Assert.Equal(Path.Combine(Box.DataDir, "attachments", "abc"), folder);
        Assert.Equal(Path.Combine(Box.DataDir, "attachments", "a_b"), Attachments.FolderFor("a/b"));
    }

    [Theory]
    [InlineData("error.png", "error.png")]
    [InlineData("a<b>c:d.txt", "a_b_c_d.txt")]
    [InlineData("  spaced name .log. ", "spaced name.log")]
    [InlineData("CON.txt", "CON_.txt")]
    [InlineData("nul", "nul_")]
    [InlineData("", "file")]
    [InlineData("...", "file")]
    public void Names_are_made_safe_for_Windows(string given, string expected) => Assert.Equal(expected, Attachments.SafeName(given));

    [Fact]
    public void A_long_name_is_cut_and_keeps_its_extension()
    {
        var safe = Attachments.SafeName(new string('x', 300) + ".csv");
        Assert.Equal(100, safe.Length);
        Assert.EndsWith(".csv", safe);
    }

    [Fact]
    public void A_taken_name_gets_a_number()
    {
        Box.Use();
        var folder = Directory.CreateTempSubdirectory("unique-").FullName;
        Assert.Equal("a.png", Attachments.UniqueName(folder, "a.png"));
        File.WriteAllText(Path.Combine(folder, "a.png"), "x");
        Assert.Equal("a (2).png", Attachments.UniqueName(folder, "a.png"));
        File.WriteAllText(Path.Combine(folder, "a (2).png"), "x");
        Assert.Equal("a (3).png", Attachments.UniqueName(folder, "a.png"));
    }

    [Fact]
    public void Paths_are_quoted_and_each_is_followed_by_a_space()
    {
        Assert.Equal("", Attachments.Quote([]));
        Assert.Equal("\"C:\\a b\\x.png\" ", Attachments.Quote([@"C:\a b\x.png"]));
        Assert.Equal("\"C:\\1.txt\" \"C:\\2.txt\" ", Attachments.Quote([@"C:\1.txt", @"C:\2.txt"]));
    }

    [Fact]
    public void A_dropped_file_is_copied_into_the_sessions_folder()
    {
        var key = Key();
        var source = Source("shot 1.png", 25);
        var result = Attachments.Copy(key, [source]);
        var file = Assert.Single(result.Attached);
        Assert.Empty(result.Refused);
        Assert.Equal(Path.Combine(Attachments.FolderFor(key), "shot 1.png"), file.Path);
        Assert.Equal(25, new FileInfo(file.Path).Length);
        Assert.True(File.Exists(source)); // the original stays where it was
        Assert.Equal($"\"{file.Path}\" ", result.Typed);
        Assert.Equal("Attached shot 1.png", Attachments.AttachedLine(result));
    }

    [Fact]
    public void The_same_name_dropped_twice_keeps_both()
    {
        var key = Key();
        var source = Source("log.txt");
        var first = Attachments.Copy(key, [source]).Attached.Single();
        var second = Attachments.Copy(key, [source]).Attached.Single();
        Assert.Equal("log.txt", first.Name);
        Assert.Equal("log (2).txt", second.Name);
        Assert.True(File.Exists(first.Path) && File.Exists(second.Path));
    }

    [Fact]
    public void Several_files_are_counted_and_typed_in_order()
    {
        var key = Key();
        var result = Attachments.Copy(key, [Source("a.txt"), Source("b.txt"), Source("c.txt")]);
        Assert.Equal(["a.txt", "b.txt", "c.txt"], result.Attached.Select(a => a.Name));
        Assert.Equal("Attached 3 files", Attachments.AttachedLine(result));
        Assert.Equal(3, result.Typed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void A_file_over_the_limit_is_refused_and_not_copied()
    {
        var key = Key();
        var big = Source("big.bin", 200);
        var small = Source("small.txt", 5);
        var result = Attachments.Copy(key, [big, small], maxBytes: 100);
        Assert.Equal("small.txt", Assert.Single(result.Attached).Name);
        var refused = Assert.Single(result.Refused);
        Assert.Equal(new RefusedFile("big.bin", RefusedWhy.TooLarge), refused);
        Assert.False(File.Exists(Path.Combine(Attachments.FolderFor(key), "big.bin")));
        Assert.Contains("40 MB", Attachments.RefusedLines(result).Single());
    }

    [Fact]
    public void A_file_exactly_at_the_limit_is_accepted()
    {
        var result = Attachments.Copy(Key(), [Source("edge.bin", 100)], maxBytes: 100);
        Assert.Single(result.Attached);
        Assert.Empty(result.Refused);
    }

    [Fact]
    public void The_limit_is_forty_megabytes()
    {
        Assert.Equal(40L * 1024 * 1024, Attachments.MaxBytes);
    }

    [Fact]
    public void A_folder_a_missing_file_and_a_blank_path_are_refused_by_name()
    {
        Box.Use();
        var key = Key();
        var folder = Directory.CreateTempSubdirectory("dir-").FullName;
        var missing = Path.Combine(folder, "gone.txt");
        var result = Attachments.Copy(key, [folder, missing, ""]);
        Assert.Empty(result.Attached);
        Assert.Equal([RefusedWhy.NotAFile, RefusedWhy.Unreadable, RefusedWhy.Unreadable], result.Refused.Select(r => r.Why));
        Assert.Equal("gone.txt", result.Refused[1].Name);
        Assert.Null(Attachments.AttachedLine(result));
        Assert.Equal("", result.Typed);
        Assert.Equal(3, Attachments.RefusedLines(result).Count());
        Assert.False(Directory.Exists(Attachments.FolderFor(key))); // nothing attached, so no folder either
    }

    [Fact]
    public async Task Drops_at_the_same_moment_each_keep_their_own_copy()
    {
        var key = Key();
        var source = Source("same.txt", 2000);
        var results = (await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Attachments.Copy(key, [source]))))).ToList();
        var attached = results.SelectMany(r => r.Attached).ToList();
        Assert.All(results, r => Assert.Empty(r.Refused));
        Assert.Equal(12, attached.Select(a => a.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(attached, a => Assert.Equal(2000, new FileInfo(a.Path).Length));
    }

    [Fact]
    public void A_failed_copy_leaves_an_earlier_file_of_the_same_name_alone()
    {
        var key = Key();
        var first = Attachments.Copy(key, [Source("keep.txt", 7)]).Attached.Single();
        var source = Source("keep.txt", 5);
        using (new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(RefusedWhy.Unreadable, Assert.Single(Attachments.Copy(key, [source]).Refused).Why);
        Assert.Equal(7, new FileInfo(first.Path).Length);
        Assert.Single(Directory.GetFiles(Attachments.FolderFor(key)));
    }

    [Fact]
    public void A_locked_file_is_refused_as_unreadable()
    {
        var key = Key();
        var source = Source("locked.txt", 5);
        using var hold = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None);
        var result = Attachments.Copy(key, [source]);
        Assert.Empty(result.Attached);
        Assert.Equal(RefusedWhy.Unreadable, Assert.Single(result.Refused).Why);
        Assert.False(File.Exists(Path.Combine(Attachments.FolderFor(key), "locked.txt")));
    }
}

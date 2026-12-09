using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class FoldersTests
{
    [Fact]
    public void Creates_a_folder_and_refuses_bad_or_duplicate_names()
    {
        Box.Use();
        var root = Path.Combine(Box.Root, $"mkdir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        var made = Folders.MakeDir(root, "  New project ");
        Assert.Equal(Path.Combine(root, "New project"), made);
        Assert.True(Directory.Exists(made));
        Assert.Equal(409, Assert.Throws<UserError>(() => Folders.MakeDir(root, "New project")).Status);
        foreach (var bad in new string?[] { "", null, "  ", ".", "..", "a/b", @"a\b", "a:b", "con", "COM1.txt", "trailing.", "what?" })
        {
            Assert.Throws<UserError>(() => Folders.MakeDir(root, bad));
        }
        Assert.Equal(["New project"], Directory.GetFileSystemEntries(root).Select(Path.GetFileName));
        Assert.Contains("Open the folder", Assert.Throws<UserError>(() => Folders.MakeDir("relative", "x")).Message);
        Assert.Contains("Open the folder", Assert.Throws<UserError>(() => Folders.MakeDir(Path.Combine(root, "nope"), "x")).Message);
        Assert.Contains("Open the folder", Assert.Throws<UserError>(() => Folders.MakeDir(null, "x")).Message);
    }

    [Fact]
    public void A_full_path_starts_at_a_drive_or_with_a_slash()
    {
        Assert.True(Folders.IsAbsolute(@"C:\work"));
        Assert.True(Folders.IsAbsolute("c:/work"));
        Assert.True(Folders.IsAbsolute(@"\\server\share\x"));
        Assert.False(Folders.IsAbsolute(@"relative\path"));
        Assert.False(Folders.IsAbsolute("C:work"));
        Assert.False(Folders.IsAbsolute(""));
        Assert.False(Folders.IsAbsolute(null));
    }
}

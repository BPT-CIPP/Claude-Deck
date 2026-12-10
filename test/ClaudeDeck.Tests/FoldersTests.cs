using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class FoldersTests
{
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

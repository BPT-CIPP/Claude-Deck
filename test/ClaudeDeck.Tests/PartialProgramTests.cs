using System.ComponentModel;
using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class PartialProgramTests
{
    /// <summary>
    /// What a session meets while Claude Code updates itself: claude.exe written only part of the
    /// way, so Windows can't read it as a program.
    /// </summary>
    private static string PartialProgram(byte[] content)
    {
        var file = Path.Combine(Box.Root, $"partial-{Guid.NewGuid():N}", "claude.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, content);
        return file;
    }

    public static IEnumerable<object[]> Partials()
    {
        // Nothing yet: "not a valid Win32 application" (193).
        yield return [Array.Empty<byte>(), 193];
        // The first bytes only: the start of a file still being written. Windows takes it for a
        // program for another version of Windows (216).
        yield return [new byte[] { 0x4D, 0x5A, 0x78, 0x00, 0x01, 0x00, 0x00, 0x00 }, 216];
        // The first bytes, then zeros to its full length: a file made at its size, then filled in.
        var zeros = new byte[64 * 1024];
        zeros[0] = 0x4D;
        zeros[1] = 0x5A;
        yield return [zeros, 216];
    }

    [Theory]
    [MemberData(nameof(Partials))]
    public void A_program_file_that_is_still_being_written_is_refused_with_the_code_Windows_gives_it(byte[] content, int code)
    {
        Box.Use();
        var environment = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? "");
        var error = Assert.Throws<Win32Exception>(() => PseudoConsole.Start(Args.CommandLine([PartialProgram(content)]), Box.Root, environment, 80, 25));
        Assert.Equal(code, error.NativeErrorCode);
    }

    [Fact]
    public void A_session_started_while_Claude_Code_updates_itself_says_so_and_is_not_listed()
    {
        var partial = PartialProgram(new byte[] { 0x4D, 0x5A, 0x00, 0x00 });
        Box.SavePrefs(new JsonObject { ["claudePath"] = partial });
        var terms = new TerminalManager(Path.Combine(Box.Root, $"terminals-{Guid.NewGuid():N}.json"));
        try
        {
            var refusal = Assert.Throws<UserError>(() => terms.Create(new LaunchOptions { Cwd = Box.Root }));
            Assert.Contains("isn't complete right now", refusal.Message);
            Assert.Contains("updating itself", refusal.Message);
            Assert.Empty(terms.List());
        }
        finally
        {
            Box.SavePrefs(new JsonObject { ["claudePath"] = Box.FakeClaude });
        }
    }
}

using System.Text;

namespace ClaudeDeck.Tests;

public class TerminalModesTests
{
    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
    private static string Restored(TerminalModes m) => Encoding.ASCII.GetString(m.Restore());

    [Fact]
    public void Modes_set_in_the_output_are_given_back_alternate_screen_first()
    {
        var m = new TerminalModes();
        m.Feed(B("hello \u001b[?2004h\u001b[?25l\u001b[?1049h text \u001b[?1004;1006h"));
        Assert.Equal("\u001b[?1049h\u001b[?25l\u001b[?1004h\u001b[?1006h\u001b[?2004h", Restored(m));
    }

    [Fact]
    public void The_last_setting_of_a_mode_wins()
    {
        var m = new TerminalModes();
        m.Feed(B("\u001b[?25l\u001b[?25h\u001b[?2004h\u001b[?2004l"));
        Assert.Equal("\u001b[?25h\u001b[?2004l", Restored(m));
    }

    [Fact]
    public void A_sequence_cut_between_two_pieces_is_still_read()
    {
        var m = new TerminalModes();
        m.Feed(B("abc\u001b"));
        m.Feed(B("[?10"));
        m.Feed(B("49h more"));
        Assert.Equal("\u001b[?1049h", Restored(m));
    }

    [Fact]
    public void Other_sequences_and_untracked_modes_are_left_out()
    {
        var m = new TerminalModes();
        m.Feed(B("\u001b[2J\u001b[1;1H\u001b[31mred\u001b[m\u001b[?7h\u001b[?2026h\u001b[4h"));
        Assert.Empty(m.Restore());
    }

    [Fact]
    public void Clear_forgets_everything()
    {
        var m = new TerminalModes();
        m.Feed(B("\u001b[?1049h\u001b[?2"));
        m.Clear();
        m.Feed(B("004h"));
        Assert.Empty(m.Restore());
    }
}

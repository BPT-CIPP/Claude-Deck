using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class DeckShortcutsTests
{
    private static (string Desktop, string Program) Setup(bool withIcon = true)
    {
        var desktop = Directory.CreateTempSubdirectory("desktop-").FullName;
        var programFolder = Directory.CreateTempSubdirectory("app-").FullName;
        var program = Path.Combine(programFolder, "ClaudeDeck.exe");
        File.WriteAllBytes(program, [0]);
        if (withIcon) File.WriteAllBytes(Path.Combine(programFolder, "claude-deck.ico"), [0]);
        return (desktop, program);
    }

    [Fact]
    public void The_shortcut_has_the_name_target_folder_icon_and_description_the_installer_gives_its_own()
    {
        var (desktop, program) = Setup();
        var spec = DeckShortcuts.For(desktop, program);
        var folder = Path.GetDirectoryName(program)!;
        Assert.Equal(Path.Combine(desktop, "Claude Deck.lnk"), spec.Path);
        Assert.Equal(program, spec.Target);
        Assert.Equal(folder, spec.WorkingDirectory);
        Assert.Equal(Path.Combine(folder, "claude-deck.ico"), spec.IconPath);
        Assert.Equal(0, spec.IconIndex);
        Assert.Equal("Run and watch Claude Code sessions", spec.Description);
    }

    [Fact]
    public void Without_the_icon_file_the_programs_own_icon_is_used()
    {
        var (desktop, program) = Setup(withIcon: false);
        Assert.Equal(program, DeckShortcuts.For(desktop, program).IconPath);
    }

    [Fact]
    public void A_shortcut_is_written_and_reads_back_as_made()
    {
        var (desktop, program) = Setup();
        var spec = DeckShortcuts.For(desktop, program);
        Assert.Equal(ShortcutResult.Created, DeckShortcuts.Create(spec).Result);
        Assert.True(File.Exists(spec.Path));
        var read = ShellLink.Read(spec.Path);
        Assert.Equal(spec.Target, read.Target, ignoreCase: true);
        Assert.Equal(spec.WorkingDirectory, read.WorkingDirectory, ignoreCase: true);
        Assert.Equal(spec.IconPath, read.IconPath, ignoreCase: true);
        Assert.Equal(0, read.IconIndex);
        Assert.Equal(spec.Description, read.Description);
    }

    [Fact]
    public void A_second_press_finds_the_shortcut_already_there_and_leaves_it_alone()
    {
        var (desktop, program) = Setup();
        var spec = DeckShortcuts.For(desktop, program);
        Assert.Equal(ShortcutResult.Created, DeckShortcuts.Create(spec).Result);
        var written = File.GetLastWriteTimeUtc(spec.Path);
        Assert.Equal(ShortcutResult.AlreadyThere, DeckShortcuts.Create(spec).Result);
        Assert.Equal(written, File.GetLastWriteTimeUtc(spec.Path));
    }

    [Fact]
    public void A_shortcut_to_the_same_program_in_other_letter_case_is_the_same_shortcut()
    {
        var (desktop, program) = Setup();
        var spec = DeckShortcuts.For(desktop, program);
        Assert.Equal(ShortcutResult.Created, DeckShortcuts.Create(spec).Result);
        Assert.Equal(ShortcutResult.AlreadyThere, DeckShortcuts.Create(spec with { Target = program.ToUpperInvariant() }).Result);
    }

    [Fact]
    public void A_shortcut_to_another_copy_is_reported_with_where_it_points_and_left_alone()
    {
        var (desktop, program) = Setup();
        var (_, other) = Setup();
        var made = DeckShortcuts.For(desktop, other);
        Assert.Equal(ShortcutResult.Created, DeckShortcuts.Create(made).Result);
        var written = File.GetLastWriteTimeUtc(made.Path);

        var outcome = DeckShortcuts.Create(DeckShortcuts.For(desktop, program));
        Assert.Equal(ShortcutResult.PointsElsewhere, outcome.Result);
        Assert.Equal(other, outcome.OtherTarget, ignoreCase: true);
        Assert.False(outcome.OtherTargetMissing);
        Assert.Equal(written, File.GetLastWriteTimeUtc(made.Path));
        Assert.Equal(other, ShellLink.Read(made.Path).Target, ignoreCase: true);
    }

    [Fact]
    public void A_shortcut_to_a_program_that_is_gone_is_reported_as_missing_and_can_be_replaced()
    {
        var (desktop, program) = Setup();
        var (_, moved) = Setup();
        Assert.Equal(ShortcutResult.Created, DeckShortcuts.Create(DeckShortcuts.For(desktop, moved)).Result);
        File.Delete(moved);

        var spec = DeckShortcuts.For(desktop, program);
        var outcome = DeckShortcuts.Create(spec);
        Assert.Equal(ShortcutResult.PointsElsewhere, outcome.Result);
        Assert.Equal(moved, outcome.OtherTarget, ignoreCase: true);
        Assert.True(outcome.OtherTargetMissing);

        Assert.Equal(ShortcutResult.Created, DeckShortcuts.Create(spec, replace: true).Result);
        Assert.Equal(program, ShellLink.Read(spec.Path).Target, ignoreCase: true);
        Assert.Equal(ShortcutResult.AlreadyThere, DeckShortcuts.Create(spec).Result);
    }

    [Fact]
    public void A_file_of_that_name_that_is_not_a_shortcut_is_reported_and_not_replaced()
    {
        var (desktop, program) = Setup();
        var spec = DeckShortcuts.For(desktop, program);
        File.WriteAllText(spec.Path, "not a shortcut");
        var outcome = DeckShortcuts.Create(spec);
        Assert.Equal(ShortcutResult.PointsElsewhere, outcome.Result);
        Assert.Null(outcome.OtherTarget);
        Assert.False(outcome.OtherTargetMissing);
        Assert.Equal("not a shortcut", File.ReadAllText(spec.Path));
    }

    [Fact]
    public void A_missing_program_is_said_not_linked()
    {
        var (desktop, program) = Setup();
        File.Delete(program);
        var error = Assert.Throws<UserError>(() => DeckShortcuts.Create(DeckShortcuts.For(desktop, program)));
        Assert.Contains("was not found", error.Message);
        Assert.False(File.Exists(Path.Combine(desktop, "Claude Deck.lnk")));
    }

    [Fact]
    public void A_missing_desktop_folder_is_said()
    {
        var (desktop, program) = Setup();
        Directory.Delete(desktop);
        Assert.Throws<UserError>(() => DeckShortcuts.Create(DeckShortcuts.For(desktop, program)));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData("1", false)]
    public void Windows_asks_for_an_unlock_token_only_when_its_registry_value_is_a_nonzero_number(object? value, bool needed) =>
        Assert.Equal(needed, DeckShortcuts.PinNeedsUnlockToken(value));

    [Fact]
    public void The_pin_answers_say_what_happened()
    {
        Assert.Equal("Claude Deck is pinned to the taskbar.", DeckShortcuts.PinMessage(pinned: true, alreadyPinned: false, startMenuEntry: true));
        Assert.Equal("Claude Deck is already pinned to the taskbar.", DeckShortcuts.PinMessage(pinned: true, alreadyPinned: true, startMenuEntry: true));
        Assert.Equal("Claude Deck was not pinned.", DeckShortcuts.PinMessage(pinned: false, alreadyPinned: false, startMenuEntry: true));
        Assert.Equal("Claude Deck was not pinned. Right-click Claude Deck on the taskbar and choose Pin to taskbar.", DeckShortcuts.PinMessage(pinned: false, alreadyPinned: false, startMenuEntry: false));
    }
}

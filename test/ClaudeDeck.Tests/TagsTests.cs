using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class TagsTests : IDisposable
{
    private static readonly string TagsFile = Path.Combine(Box.DataDir, "tags.json");
    private static readonly string ColorsFile = Path.Combine(Box.DataDir, "history-colors.json");

    private readonly string a = Guid.NewGuid().ToString();
    private readonly string b = Guid.NewGuid().ToString();

    /// <summary>Every test starts with no tags file, so none depends on what another left.</summary>
    public TagsTests()
    {
        Box.Use();
        File.Delete(TagsFile);
        File.Delete(ColorsFile);
    }

    public void Dispose()
    {
        File.Delete(TagsFile);
        File.Delete(ColorsFile);
    }

    [Fact]
    public void With_no_file_the_seven_built_in_tags_are_the_list()
    {
        var all = Tags.All();
        Assert.Equal(["slate", "cyan", "amber", "sage", "rose", "violet", "sand"], all.Select(t => t.Id));
        Assert.Equal(["Slate", "Cyan", "Amber", "Sage", "Rose", "Violet", "Sand"], all.Select(t => t.Name));
        Assert.All(all, t => Assert.Null(t.Color));
        Assert.True(Tags.Exists("rose"));
        Assert.False(Tags.Exists(""));
        Assert.False(Tags.Exists("plaid"));
        Assert.Equal(("Rose", "No tag", "No tag"), (Tags.NameOf("rose"), Tags.NameOf(""), Tags.NameOf("plaid")));
        Assert.Empty(Tags.MissingBuiltIn());
    }

    [Fact]
    public void A_tag_is_added_renamed_and_recolored_and_each_change_raises_Changed()
    {
        var raised = 0;
        void Count() => raised++;
        Tags.Changed += Count;
        try
        {
            var tag = Tags.Add("  Client work ", "#3a7bd5");
            Assert.Matches("^tag-[0-9a-f]{8}$", tag.Id);
            Assert.Equal(("Client work", "#3A7BD5"), (tag.Name, tag.Color));
            Assert.Equal(tag, Tags.Find(tag.Id));
            Assert.Equal(tag.Id, Tags.All()[^1].Id);

            var renamed = Tags.Update(tag.Id, name: "Clients");
            Assert.Equal(("Clients", "#3A7BD5"), (renamed.Name, renamed.Color));
            var recolored = Tags.Update(tag.Id, color: "#112233");
            Assert.Equal(("Clients", "#112233"), (recolored.Name, recolored.Color));
            // A tuned built-in takes a color of its own; its name changes separately.
            var rose = Tags.Update("rose", name: "Urgent", color: "#FF0000");
            Assert.Equal(("rose", "Urgent", "#FF0000"), (rose.Id, rose.Name, rose.Color));
            Assert.Equal(4, raised);
        }
        finally { Tags.Changed -= Count; }

        // What was saved is what a new read finds.
        Assert.Equal("Urgent", Tags.NameOf("rose"));
    }

    [Fact]
    public void Names_and_colors_are_checked_with_plain_messages()
    {
        Assert.Contains("name", Assert.Throws<UserError>(() => Tags.Add("   ", "#3A7BD5")).Message);
        Assert.Contains("40", Assert.Throws<UserError>(() => Tags.Add(new string('x', 41), "#3A7BD5")).Message);
        Assert.Equal("There's already a tag named rose.", Assert.Throws<UserError>(() => Tags.Add("rose", "#3A7BD5")).Message);
        Assert.Contains("#3A7BD5", Assert.Throws<UserError>(() => Tags.Add("Fine", "blue")).Message);
        Assert.Contains("#3A7BD5", Assert.Throws<UserError>(() => Tags.Add("Fine", "#12345")).Message);
        Assert.Contains("#3A7BD5", Assert.Throws<UserError>(() => Tags.Add("Fine", null)).Message);
        Assert.Contains("already a tag named CYAN", Assert.Throws<UserError>(() => Tags.Update("slate", name: "CYAN")).Message);
        // Keeping its own name is no clash.
        Assert.Equal("slate", Tags.Update("slate", name: "slate").Name);
        Assert.Equal(404, Assert.Throws<UserError>(() => Tags.Update("plaid", name: "X")).Status);

        for (var i = Tags.All().Count; i < Tags.MaxTags; i++) Tags.Add($"Extra {i}", "#010203");
        Assert.Contains("50", Assert.Throws<UserError>(() => Tags.Add("One more", "#010203")).Message);
        Assert.Equal(Tags.MaxTags, Tags.All().Count);
    }

    [Fact]
    public void Deleting_a_tag_takes_it_off_History_and_it_is_no_longer_accepted()
    {
        var tag = Tags.Add("Temp", "#445566");
        HistoryFolders.SetColors(new Dictionary<string, string?> { [a] = tag.Id, [b] = "rose" });
        Assert.Equal(new Dictionary<string, string> { [a] = tag.Id, [b] = "rose" }, HistoryFolders.Colors());
        Assert.Equal(tag.Id, Launch.Normalize(new LaunchOptions { Color = tag.Id }).Color);

        Assert.True(Tags.Delete(tag.Id));
        Assert.False(Tags.Delete(tag.Id));
        Assert.False(Tags.Exists(tag.Id));
        Assert.Equal(new Dictionary<string, string> { [b] = "rose" }, HistoryFolders.Colors());
        // The note itself is gone from the file, not only hidden.
        Assert.DoesNotContain(tag.Id, File.ReadAllText(ColorsFile));
        Assert.Equal("", Launch.Normalize(new LaunchOptions { Color = tag.Id }).Color);
        HistoryFolders.SetColor(a, tag.Id);
        Assert.Equal("", HistoryFolders.ColorOf(a));

        // A built-in goes the same way.
        Tags.Delete("rose");
        Assert.Empty(HistoryFolders.Colors());
        Assert.Equal("", Launch.Normalize(new LaunchOptions { Color = "rose" }).Color);
        Assert.Equal("", Launch.Normalize(new LaunchOptions()).Color);
    }

    [Fact]
    public void Reset_puts_a_built_in_tags_name_and_tuned_colors_back()
    {
        Tags.Update("cyan", name: "Ocean", color: "#0000FF");
        Assert.True(Tags.IsChanged(Tags.Find("cyan")!));
        Assert.False(Tags.IsChanged(Tags.Find("sage")!));
        var reset = Tags.Reset("cyan");
        Assert.Equal(new TagDef("cyan", "Cyan", null), reset);
        Assert.False(Tags.IsChanged(Tags.Find("cyan")!));

        var own = Tags.Add("Mine", "#ABCDEF");
        Assert.Contains("built-in", Assert.Throws<UserError>(() => Tags.Reset(own.Id)).Message);
        Assert.False(Tags.IsChanged(own));
    }

    [Fact]
    public void Deleted_built_in_tags_are_restored_at_the_end_with_their_defaults()
    {
        Tags.Delete("amber");
        Tags.Delete("sand");
        Tags.Add("Mine", "#ABCDEF");
        Assert.Equal(["amber", "sand"], Tags.MissingBuiltIn());

        var added = Tags.RestoreBuiltIn();
        Assert.Equal([new TagDef("amber", "Amber", null), new TagDef("sand", "Sand", null)], added);
        var all = Tags.All();
        Assert.Equal(["amber", "sand"], all.TakeLast(2).Select(t => t.Id));
        Assert.Empty(Tags.MissingBuiltIn());
        Assert.Empty(Tags.RestoreBuiltIn());
    }

    [Fact]
    public void A_file_edited_by_hand_keeps_what_is_usable()
    {
        File.WriteAllText(TagsFile, """
            [
              { "id": "rose", "name": "  Pink  ", "color": "#abcdef" },
              { "id": "rose", "name": "Duplicate id", "color": "#000000" },
              { "id": "tag-12345678", "name": "xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx", "color": "red" },
              { "id": "tag-nameless", "name": "" },
              { "id": 7, "name": "Number id" },
              { "name": "No id" },
              "junk",
              { "id": "sage", "name": "" },
              { "id": "bad id!", "name": "Space and bang" }
            ]
            """);
        var all = Tags.All();
        Assert.Equal(["rose", "tag-12345678", "sage"], all.Select(t => t.Id));
        Assert.Equal(new TagDef("rose", "Pink", "#ABCDEF"), all[0]);
        Assert.Equal(Tags.MaxName, all[1].Name.Length);
        Assert.Null(all[1].Color);
        Assert.Equal(new TagDef("sage", "Sage", null), all[2]);

        // Not a list at all: the last good list stays, and the file isn't written over.
        File.WriteAllText(TagsFile, "{ \"nope\": true }");
        Assert.Equal(["rose", "tag-12345678", "sage"], Tags.All().Select(t => t.Id));
        File.WriteAllText(TagsFile, "not json");
        Assert.Equal(["rose", "tag-12345678", "sage"], Tags.All().Select(t => t.Id));
        Assert.Throws<UserError>(() => Tags.Delete("rose"));
        Assert.Equal("not json", File.ReadAllText(TagsFile));
        // An empty list is a person's choice to have none.
        File.WriteAllText(TagsFile, "[]");
        Assert.Empty(Tags.All());
    }

    [Fact]
    public void A_tags_file_that_cannot_be_read_is_never_overwritten_and_colors_outlast_it()
    {
        var own = Tags.Add("Mine", "#ABCDEF");
        HistoryFolders.SetColors(new Dictionary<string, string?> { [a] = own.Id });
        File.WriteAllText(TagsFile, "not json");

        // Saving refuses, and the broken file is left for the person to fix.
        Assert.Contains("tags.json", Assert.Throws<UserError>(() => Tags.Add("Other", "#010203")).Message);
        Assert.Equal("not json", File.ReadAllText(TagsFile));
        // The last good list keeps answering, so History still shows the color, and a change there keeps every entry.
        Assert.Equal(own.Id, HistoryFolders.ColorOf(a));
        HistoryFolders.SetColors(new Dictionary<string, string?> { [b] = "rose" });
        Assert.Contains(own.Id, File.ReadAllText(ColorsFile));
        File.Delete(TagsFile);
        Tags.Add("Other", "#010203");
        Assert.Contains("Other", Tags.All().Select(t => t.Name));
    }
}

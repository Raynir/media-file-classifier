using MediaFileClassifier.Ui.Guide;

namespace MediaFileClassifier.Ui.Tests.Guide;

public sealed class GuideMarkupTests
{
    [Fact]
    public void Parse_ReadsHeadingsListsPicturesAndParagraphs()
    {
        var blocks = GuideMarkup.Parse("## Add a folder {#add-folder}\r\nText.\n1. One\n2. Two\n- A\n- B\n\n{picture:main|Caption|Description}\n{picture:drop|Caption only}");

        Assert.Collection(
            blocks,
            block => Assert.Equal("add-folder", Assert.IsType<GuideHeading>(block).Anchor),
            block => Assert.IsType<GuideParagraph>(block),
            block => Assert.True(Assert.IsType<GuideList>(block).IsNumbered),
            block => Assert.False(Assert.IsType<GuideList>(block).IsNumbered),
            block => Assert.Equal(new GuidePicture("main", "Caption", "Description"), block),
            block => Assert.Equal(new GuidePicture("drop", "Caption only", string.Empty), block));
    }

    [Fact]
    public void ParseLine_ReadsBoldCommandsKeysAndLinks()
    {
        var line = GuideMarkup.ParseLine(
            "Choose **Library** {command:library.add-folder} {key:view.command-palette} {topic:search#words|here} {topic:search|there} {settings:library|Settings › Library}.");

        Assert.Equal(
            [
                new GuideRun("Choose "),
                new GuideRun("Library", Bold: true),
                new GuideRun(" "),
                new GuideCommandButton("library.add-folder", "{command:library.add-folder}"),
                new GuideRun(" "),
                new GuideKeyTag("view.command-palette", "{key:view.command-palette}"),
                new GuideRun(" "),
                new GuideTopicLink("search", "words", "here"),
                new GuideRun(" "),
                new GuideTopicLink("search", null, "there"),
                new GuideRun(" "),
                new GuideSettingsLink("library", "Settings › Library"),
                new GuideRun("."),
            ],
            line);
    }

    [Theory]
    [InlineData("**open bold")]
    [InlineData("{command:}")]
    [InlineData("{command:library.add-folder")]
    [InlineData("{topic:search}")]
    [InlineData("{unknown:thing}")]
    [InlineData("a } b { c ** d")]
    [InlineData("##No space {#x}")]
    public void DamagedMarkup_IsPlainText(string line)
    {
        var paragraph = Assert.IsType<GuideParagraph>(Assert.Single(GuideMarkup.Parse(line)));

        Assert.Equal(line, string.Concat(paragraph.Inlines.Cast<GuideRun>().Select(run => run.Text)));
    }

    [Fact]
    public void DamagedAnchorAndPicture_StayReadable()
    {
        var blocks = GuideMarkup.Parse("## Title {#Bad Anchor}\n{picture:Bad Name|x}");

        Assert.Null(Assert.IsType<GuideHeading>(blocks[0]).Anchor);
        Assert.IsType<GuideParagraph>(blocks[1]);
        Assert.Empty(GuideMarkup.Parse(null));
    }
}

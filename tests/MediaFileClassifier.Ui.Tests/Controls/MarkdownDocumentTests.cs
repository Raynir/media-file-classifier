using MediaFileClassifier.Ui.Controls;

namespace MediaFileClassifier.Ui.Tests.Controls;

public sealed class MarkdownDocumentTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    public void Parse_EmptyInput_HasNoBlocks(string? markdown) => Assert.Empty(MarkdownDocument.Parse(markdown));

    [Fact]
    public void Parse_Headings_KeepTheirLevelAndDropTheMarks()
    {
        var blocks = MarkdownDocument.Parse("# One\n### Three ###\n####### Seven hashes");

        Assert.Equal((MarkdownBlockKind.Heading, 1, "One"), (blocks[0].Kind, blocks[0].Level, blocks[0].Text));
        Assert.Equal((MarkdownBlockKind.Heading, 3, "Three"), (blocks[1].Kind, blocks[1].Level, blocks[1].Text));

        // More than six hashes is no heading: it stays text.
        Assert.Equal((MarkdownBlockKind.Paragraph, "####### Seven hashes"), (blocks[2].Kind, blocks[2].Text));
    }

    [Fact]
    public void Parse_ConsecutiveLines_JoinIntoOneParagraph()
    {
        var blocks = MarkdownDocument.Parse("first line\nsecond line\n\nnext paragraph");

        Assert.Equal(["first line second line", "next paragraph"], blocks.Select(block => block.Text));
        Assert.All(blocks, block => Assert.Equal(MarkdownBlockKind.Paragraph, block.Kind));
    }

    [Fact]
    public void Parse_BulletAndNumberedLists_KeepMarkersAndNesting()
    {
        var blocks = MarkdownDocument.Parse("- one\n  - nested\n* star\n1. first\n2) second");

        Assert.Equal(
            [(0, (string?)null, "one"), (1, null, "nested"), (0, null, "star"), (0, "1.", "first"), (0, "2)", "second")],
            blocks.Select(block => (block.Level, block.Marker, block.Text)));
        Assert.All(blocks, block => Assert.Equal(MarkdownBlockKind.ListItem, block.Kind));
    }

    [Fact]
    public void Parse_IndentedLineUnderAnItem_ContinuesIt()
    {
        var blocks = MarkdownDocument.Parse("- first part\n    second part\n- next");

        Assert.Equal(["first part second part", "next"], blocks.Select(block => block.Text));
    }

    [Fact]
    public void Parse_FencedCode_IsKeptAsWritten()
    {
        var blocks = MarkdownDocument.Parse("before\n```\n**not bold**\n  indented\n```\nafter");

        Assert.Equal([MarkdownBlockKind.Paragraph, MarkdownBlockKind.Code, MarkdownBlockKind.Paragraph], blocks.Select(block => block.Kind));
        Assert.Equal("**not bold**\n  indented", blocks[1].Text);
        Assert.True(blocks[1].Spans[0].Code);
    }

    [Fact]
    public void Parse_UnclosedFence_KeepsTheCode()
    {
        var blocks = MarkdownDocument.Parse("```\nrest of the notes");

        Assert.Equal(MarkdownBlockKind.Code, Assert.Single(blocks).Kind);
        Assert.Equal("rest of the notes", blocks[0].Text);
    }

    [Fact]
    public void Parse_HorizontalRule_SeparatesParagraphsAndShowsNothing()
    {
        var blocks = MarkdownDocument.Parse("above\n---\nbelow");

        Assert.Equal(["above", "below"], blocks.Select(block => block.Text));
    }

    [Fact]
    public void Parse_WindowsAndOldMacLineEndings_AreHandled()
    {
        Assert.Equal(["a", "b"], MarkdownDocument.Parse("- a\r\n- b").Select(block => block.Text));
        Assert.Equal(["a", "b"], MarkdownDocument.Parse("- a\r- b").Select(block => block.Text));
    }

    [Fact]
    public void ParseInline_BoldItalicAndCode_SetTheirFlags()
    {
        var spans = MarkdownDocument.ParseInline("a **bold** and *italic* and `code`");

        Assert.Contains(spans, span => span is { Text: "bold", Bold: true, Italic: false });
        Assert.Contains(spans, span => span is { Text: "italic", Italic: true, Bold: false });
        Assert.Contains(spans, span => span is { Text: "code", Code: true });
        Assert.Equal("a bold and italic and code", string.Concat(spans.Select(span => span.Text)));
    }

    [Fact]
    public void ParseInline_HttpsLink_KeepsTheAddress()
    {
        var span = Assert.Single(MarkdownDocument.ParseInline("[the page](https://example.test/a?b=1)"));

        Assert.Equal("the page", span.Text);
        Assert.Equal(new Uri("https://example.test/a?b=1"), span.Link);
    }

    [Theory]
    [InlineData("[x](javascript:alert(1))", "x")]
    [InlineData("[x](file:///C:/Windows/notepad.exe)", "x")]
    [InlineData("[x](relative/path)", "x")]
    public void ParseInline_NonHttpLink_ShowsOnlyItsText(string markdown, string text)
    {
        var span = Assert.Single(MarkdownDocument.ParseInline(markdown));

        Assert.Equal(text, span.Text);
        Assert.Null(span.Link);
    }

    [Theory]
    [InlineData("a file_name_here and snake_case")]
    [InlineData("2 * 3 * 4")]
    [InlineData("an unclosed **bold")]
    [InlineData("an unclosed `code")]
    [InlineData("[no address]")]
    [InlineData("[open](https://example.test/a")]
    public void ParseInline_NotFormatting_StaysPlainText(string text)
    {
        var span = Assert.Single(MarkdownDocument.ParseInline(text));

        Assert.Equal(text, span.Text);
        Assert.False(span.Bold || span.Italic || span.Code);
    }

    [Fact]
    public void ParseInline_EscapedMarks_AreLiteral()
    {
        var span = Assert.Single(MarkdownDocument.ParseInline(@"\*not italic\*"));

        Assert.Equal("*not italic*", span.Text);
        Assert.False(span.Italic);
    }
}

using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Search.Query;

namespace MediaFileClassifier.UseCases.Tests.Search.Query;

/// <summary>
/// Tests for <see cref="QueryParser"/>, <see cref="QueryFormatter"/> and <see cref="QueryValues"/> (E09-S10-T01): every
/// syntax form parses, and malformed input falls back to plain text with a hint.
/// </summary>
public sealed class QueryParserTests
{
    public static TheoryData<string, QueryField, string> FieldCases() => new()
    {
        { "tag:beach", QueryField.Tag, "beach" },
        { "tags:beach", QueryField.Tag, "beach" },
        { "type:video", QueryField.Type, "video" },
        { "format:jpg", QueryField.Format, "jpg" },
        { "ext:png", QueryField.Format, "png" },
        { "folder:Photos/2023", QueryField.Folder, "Photos/2023" },
        { "collection:Trips", QueryField.Collection, "Trips" },
        { "favorite:yes", QueryField.Favorite, "yes" },
        { "fav:no", QueryField.Favorite, "no" },
        { "after:2023", QueryField.After, "2023" },
        { "before:2023-05-01", QueryField.Before, "2023-05-01" },
        { "ocr:invoice", QueryField.Ocr, "invoice" },
        { "filename:IMG_0001", QueryField.FileName, "IMG_0001" },
        { "file:IMG", QueryField.FileName, "IMG" },
        { "name:IMG", QueryField.FileName, "IMG" },
        { "text:sunset", QueryField.Text, "sunset" },
        { "TYPE:Video", QueryField.Type, "Video" },
        { "tag:пляж", QueryField.Tag, "пляж" },
    };

    public static TheoryData<string, QueryHintKind> MalformedCases() => new()
    {
        { "foo:bar", QueryHintKind.UnknownField },
        { "type:banana", QueryHintKind.InvalidValue },
        { "favorite:maybe", QueryHintKind.InvalidValue },
        { "after:soon", QueryHintKind.InvalidValue },
        { "after:23", QueryHintKind.InvalidValue },
        { "before:2023-13", QueryHintKind.InvalidValue },
        { "before:2023-02-30", QueryHintKind.InvalidValue },
        { "before:0001", QueryHintKind.InvalidValue },
        { "after:0000", QueryHintKind.InvalidValue },
        { "after:2023-05-01T10", QueryHintKind.InvalidValue },
        { "tag:", QueryHintKind.EmptyValue },
        { "tag:\"\"", QueryHintKind.EmptyValue },
        { "-folder:Photos", QueryHintKind.NegationNotSupported },
        { "-collection:Trips", QueryHintKind.NegationNotSupported },
    };

    [Fact]
    public void StoryExample_ParsesIntoWordsAnOperatorADateANegationAndAPhrase()
    {
        var query = QueryParser.Parse("dog beach type:video after:2023 -cat \"red car\"");

        Assert.Equal(
            [
                new TextNode(new QuerySpan(0, 3), "dog", IsPhrase: false, Negated: false),
                new TextNode(new QuerySpan(4, 5), "beach", IsPhrase: false, Negated: false),
                new FieldNode(new QuerySpan(10, 10), QueryField.Type, "video", IsPhrase: false, Negated: false),
                new FieldNode(new QuerySpan(21, 10), QueryField.After, "2023", IsPhrase: false, Negated: false),
                new TextNode(new QuerySpan(32, 4), "cat", IsPhrase: false, Negated: true),
                new TextNode(new QuerySpan(37, 9), "red car", IsPhrase: true, Negated: false),
            ],
            query.Nodes);
        Assert.Empty(query.Hints);
        Assert.True(query.HasSyntax);
    }

    [Theory]
    [MemberData(nameof(FieldCases))]
    public void FieldOperator_ParsesItsFieldAndValue_IgnoringTheCaseOfTheName(string text, QueryField field, string value)
    {
        var query = QueryParser.Parse(text);

        var node = Assert.IsType<FieldNode>(Assert.Single(query.Nodes));
        Assert.Equal(field, node.Field);
        Assert.Equal(value, node.Value);
        Assert.Equal(new QuerySpan(0, text.Length), node.Span);
        Assert.Empty(query.Hints);
    }

    [Fact]
    public void QuotedValue_KeepsItsSpaces_AndNegationApplies()
    {
        var query = QueryParser.Parse("-tag:\"New  York\" ocr:\"private property\"");

        Assert.Equal(
            [
                new FieldNode(new QuerySpan(0, 16), QueryField.Tag, "New York", IsPhrase: true, Negated: true),
                new FieldNode(new QuerySpan(17, 22), QueryField.Ocr, "private property", IsPhrase: true, Negated: false),
            ],
            query.Nodes);
        Assert.Empty(query.Hints);
    }

    [Fact]
    public void NegatedPhrase_AndPhraseRightAfterAWord_AreSeparateParts()
    {
        var query = QueryParser.Parse("-\"red car\"boat");

        Assert.Equal(
            [
                new TextNode(new QuerySpan(0, 10), "red car", IsPhrase: true, Negated: true),
                new TextNode(new QuerySpan(10, 4), "boat", IsPhrase: false, Negated: false),
            ],
            query.Nodes);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("-5")]
    [InlineData("-.5")]
    [InlineData("t-shirt")]
    [InlineData("10:30")]
    [InlineData("https://example.com")]
    [InlineData("C:\\Photos")]
    [InlineData("a\"b")]
    public void OrdinaryText_WithDashesColonsOrQuotes_IsOneWordWithoutAHint(string text)
    {
        var query = QueryParser.Parse(text);

        Assert.Equal([new TextNode(new QuerySpan(0, text.Length), text, IsPhrase: false, Negated: false)], query.Nodes);
        Assert.Empty(query.Hints);
        Assert.False(query.HasSyntax);
    }

    [Theory]
    [MemberData(nameof(MalformedCases))]
    public void MalformedOperator_IsPlainTextAsTyped_WithAHintOverIt(string text, QueryHintKind kind)
    {
        var query = QueryParser.Parse("dog " + text);

        Assert.Equal(
            [
                new TextNode(new QuerySpan(0, 3), "dog", IsPhrase: false, Negated: false),
                new TextNode(new QuerySpan(4, text.Length), text, IsPhrase: false, Negated: false),
            ],
            query.Nodes);
        Assert.Equal([new QueryHint(new QuerySpan(4, text.Length), kind)], query.Hints);
    }

    [Theory]
    [InlineData("dog \"red car", 4, new[] { "red", "car" })]
    [InlineData("dog ocr:\"red car", 4, new[] { "red", "car" })]
    [InlineData("dog -\"", 4, new string[0])]
    [InlineData("dog -\"red car", 4, new string[0])]
    [InlineData("dog -ocr:\"red car", 4, new string[0])]
    public void UnclosedQuote_MakesTheRestPlainWords_WithAHintToTheEnd(string text, int start, string[] words)
    {
        var query = QueryParser.Parse(text);

        Assert.Equal(["dog", .. words], query.Nodes.Select(node => Assert.IsType<TextNode>(node)).Select(node => node.Text));
        Assert.All(query.Nodes, node => Assert.False(node.Negated));
        Assert.Equal([new QueryHint(new QuerySpan(start, text.Length - start), QueryHintKind.UnclosedQuote)], query.Hints);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    public void EmptyText_OrEmptyPhrase_HasNoNodes(string? text)
    {
        var query = QueryParser.Parse(text);

        Assert.Empty(query.Nodes);
        Assert.Empty(query.Hints);
    }

    [Fact]
    public void TypeOperatorSpaceValue_IsAnEmptyValueThenAWord()
    {
        var query = QueryParser.Parse("type: video");

        Assert.Equal(["type:", "video"], query.Nodes.Select(node => Assert.IsType<TextNode>(node).Text));
        Assert.Equal([new QueryHint(new QuerySpan(0, 5), QueryHintKind.EmptyValue)], query.Hints);
    }

    [Fact]
    public void AnyText_NeverThrows()
    {
        // Every short string over the characters the syntax cares about.
        const string alphabet = "a-:\" 2/";
        var texts = new List<string> { string.Empty };
        for (var length = 0; length < 5; length++)
        {
            texts = [.. texts, .. texts.Where(text => text.Length == length).SelectMany(text => alphabet.Select(c => text + c))];
        }

        foreach (var text in texts.Concat(["\uD800", "type:\uD800", "\"\uD800\"", "after:9999", "after:2024-02-29"]))
        {
            var query = QueryParser.Parse(text);
            Assert.All(query.Nodes.Select(node => node.Span).Concat(query.Hints.Select(hint => hint.Span)), span => Assert.InRange(span.End, span.Start, text.Length));
        }
    }

    [Theory]
    [InlineData("dog beach type:video after:2023 -cat \"red car\"")]
    [InlineData("-tag:\"New York\" tag:beach favorite:no before:2023-05 format:jpg")]
    [InlineData("ocr:\"private property\" -filename:IMG text:sunset collection:\"Summer trip\" folder:Photos/2023")]
    public void Formatter_WritesTextThatParsesBackToTheSameNodes(string text)
    {
        var query = QueryParser.Parse(text);

        var again = QueryParser.Parse(QueryFormatter.Format(query.Nodes));

        Assert.Equal(query.Nodes.Select(Strip), again.Nodes.Select(Strip));
    }

    [Fact]
    public void Formatter_QuotesValuesWithSpaces_UsesCanonicalNames_AndDropsQuotesItCantEscape()
    {
        QueryNode[] nodes =
        [
            new FieldNode(default, QueryField.Tag, "New York", IsPhrase: false, Negated: true),
            new FieldNode(default, QueryField.FileName, "a\"b", IsPhrase: true, Negated: false),
            new FieldNode(default, QueryField.Favorite, "yes", IsPhrase: false, Negated: false),
            new TextNode(default, "red car", IsPhrase: true, Negated: false),
        ];

        Assert.Equal("-tag:\"New York\" filename:\"ab\" favorite:yes \"red car\"", QueryFormatter.Format(nodes));
    }

    [Theory]
    [InlineData("2023", "2023-01-01", "2024-01-01")]
    [InlineData("2023-5", "2023-05-01", "2023-06-01")]
    [InlineData("2023/12", "2023-12-01", "2024-01-01")]
    [InlineData("2023.05.31", "2023-05-31", "2023-06-01")]
    [InlineData("2024-02-29", "2024-02-29", "2024-03-01")]
    public void Period_IsAYearMonthOrDay_InIsoOrder(string value, string start, string end)
    {
        Assert.True(QueryValues.TryParsePeriod(value, out var first, out var after));
        Assert.Equal(DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture), first);
        Assert.Equal(DateOnly.Parse(end, System.Globalization.CultureInfo.InvariantCulture), after);
    }

    [Theory]
    [InlineData("image", MediaType.Image)]
    [InlineData("Photo", MediaType.Image)]
    [InlineData("video", MediaType.Video)]
    [InlineData("animated", MediaType.AnimatedImage)]
    [InlineData("GIF", MediaType.AnimatedImage)]
    [InlineData("AnimatedImage", MediaType.AnimatedImage)]
    public void TypeValues_NameTheMediaTypes(string value, MediaType type)
    {
        Assert.True(QueryValues.TryParseType(value, out var parsed));
        Assert.Equal(type, parsed);
        Assert.True(QueryValues.TryParseType(QueryValues.FormatType(type), out var again));
        Assert.Equal(type, again);
    }

    private static QueryNode Strip(QueryNode node) => node switch
    {
        TextNode text => text with { Span = default },
        FieldNode field => field with { Span = default },
        _ => node,
    };
}

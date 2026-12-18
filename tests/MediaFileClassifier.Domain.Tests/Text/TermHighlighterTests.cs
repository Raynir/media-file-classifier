using MediaFileClassifier.Domain.Text;

namespace MediaFileClassifier.Domain.Tests.Text;

/// <summary>
/// Tests for <see cref="TermHighlighter"/> (MFC-1171): whole words, any case, Cyrillic, overlaps and empty terms.
/// </summary>
public sealed class TermHighlighterTests
{
    [Fact]
    public void Split_MarksTheTermAndKeepsTheRest()
    {
        var parts = TermHighlighter.Split("We watched the sunset today", ["sunset"]);

        Assert.Equal([new("We watched the ", false), new("sunset", true), new(" today", false)], parts);
    }

    [Fact]
    public void Split_IgnoresCase_AndKeepsTheTextsOwnCase()
    {
        var parts = TermHighlighter.Split("Beach DAY", ["day", "BEACH"]);

        Assert.Equal([new("Beach", true), new(" ", false), new("DAY", true)], parts);
    }

    [Fact]
    public void Split_FindsCyrillicInAnyCase()
    {
        Assert.Equal([new("Закат на ", false), new("пляже", true)], TermHighlighter.Split("Закат на пляже", ["ПЛЯЖЕ"]));
        Assert.Equal([new("Закат", true), new(" на пляже", false)], TermHighlighter.Split("Закат на пляже", ["закат"]));
    }

    [Theory]
    [InlineData("sunset over the sea", "sun")]
    [InlineData("sunset over the sea", "set")]
    [InlineData("пляжный день", "пляж")]
    [InlineData("room 101", "10")]
    public void Split_DoesNotMatchInsideAWord(string text, string term)
    {
        Assert.Equal([new(text, false)], TermHighlighter.Split(text, [term]));
    }

    [Fact]
    public void Split_AMultiWordTermMatchesAsAPhrase()
    {
        var parts = TermHighlighter.Split("a red car, a red bike", ["red car"]);

        Assert.Equal([new("a ", false), new("red car", true), new(", a red bike", false)], parts);
    }

    [Fact]
    public void Split_OverlappingTerms_BecomeOnePart()
    {
        var parts = TermHighlighter.Split("a red car here", ["red car", "car here"]);

        Assert.Equal([new("a ", false), new("red car here", true)], parts);
    }

    [Fact]
    public void Split_ATermInsideAnotherTerm_IsOnePart()
    {
        var parts = TermHighlighter.Split("red car", ["red car", "car", "red"]);

        Assert.Equal([new("red car", true)], parts);
    }

    [Fact]
    public void Split_TermsThatTouch_JoinIntoOnePart()
    {
        var parts = TermHighlighter.Split("a.b c", ["a.", "b"]);

        Assert.Equal([new("a.b", true), new(" c", false)], parts);
    }

    [Fact]
    public void Split_TheSameWordTwice_MarksBoth()
    {
        var parts = TermHighlighter.Split("go go home", ["go"]);

        Assert.Equal([new("go", true), new(" ", false), new("go", true), new(" home", false)], parts);
    }

    [Fact]
    public void Split_PunctuationNextToTheTerm_StillMatches()
    {
        var parts = TermHighlighter.Split("Well, sunset!", ["sunset"]);

        Assert.Equal([new("Well, ", false), new("sunset", true), new("!", false)], parts);
    }

    [Fact]
    public void Split_TermWithEdgePunctuation_MatchesWithoutWordBoundaryAtThatEdge()
    {
        var parts = TermHighlighter.Split("use C++ today", ["C++"]);

        Assert.Equal([new("use ", false), new("C++", true), new(" today", false)], parts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Split_NoText_IsEmpty(string? text)
    {
        Assert.Empty(TermHighlighter.Split(text, ["a"]));
    }

    [Fact]
    public void Split_NoTermsEmptyOrBlankTerms_IsTheWholeTextUnmatched()
    {
        Assert.Equal([new("some text", false)], TermHighlighter.Split("some text", null));
        Assert.Equal([new("some text", false)], TermHighlighter.Split("some text", []));
        Assert.Equal([new("some text", false)], TermHighlighter.Split("some text", ["", "  ", null!]));
    }

    [Fact]
    public void Split_TermLongerThanTheText_IsUnmatched()
    {
        Assert.Equal([new("hi", false)], TermHighlighter.Split("hi", ["hello there"]));
    }
}

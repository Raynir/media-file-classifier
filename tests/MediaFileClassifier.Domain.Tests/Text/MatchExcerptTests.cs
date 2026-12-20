using MediaFileClassifier.Domain.Text;

namespace MediaFileClassifier.Domain.Tests.Text;

public sealed class MatchExcerptTests
{
    [Fact]
    public void ShortText_IsKeptWhole() =>
        Assert.Equal("Sunset beach bar", MatchExcerpt.Around("Sunset beach bar", ["beach"]));

    [Fact]
    public void LongText_IsCutAroundTheFirstMatch_AtWordBoundaries_WithEllipses()
    {
        var text = string.Join(' ', Enumerable.Repeat("lorem", 30)) + " sunset " + string.Join(' ', Enumerable.Repeat("ipsum", 30));

        var excerpt = MatchExcerpt.Around(text, ["sunset"], context: 20);

        Assert.StartsWith("…", excerpt, StringComparison.Ordinal);
        Assert.EndsWith("…", excerpt, StringComparison.Ordinal);
        Assert.Contains(" sunset ", excerpt, StringComparison.Ordinal);
        Assert.True(excerpt!.Length < 60);
        Assert.DoesNotContain("loremlorem", excerpt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nothing here", "beach")]
    [InlineData("", "beach")]
    [InlineData("sunset", "")]
    public void NoMatch_IsNull(string text, string term) => Assert.Null(MatchExcerpt.Around(text, [term]));

    [Fact]
    public void LineBreaks_BecomeSpaces() =>
        Assert.Equal("one beach\ntwo".ReplaceLineEndings(" "), MatchExcerpt.Around("one beach\ntwo", ["beach"]));
}

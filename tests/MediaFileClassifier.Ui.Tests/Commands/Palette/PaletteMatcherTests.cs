using MediaFileClassifier.Ui.Commands.Palette;

namespace MediaFileClassifier.Ui.Tests.Commands.Palette;

/// <summary>
/// Tests for the command palette's matching (E13-S09).
/// </summary>
public sealed class PaletteMatcherTests
{
    [Theory]
    [InlineData("imp", "Import folder…", 0, new[] { 0, 1, 2 })]
    [InlineData("fold", "Import folder…", 1, new[] { 7, 8, 9, 10 })]
    [InlineData("port", "Import folder…", 2, new[] { 2, 3, 4, 5 })]
    [InlineData("adcol", "Add to collection", 3, new[] { 0, 1, 7, 8, 9 })]
    [InlineData("FOLDER import", "Import folder…", 1, new[] { 0, 1, 2, 3, 4, 5, 7, 8, 9, 10, 11, 12 })]
    [InlineData("resume", "Résumé analysis", 0, new[] { 0, 1, 2, 3, 4, 5 })]
    [InlineData("résu", "Resume analysis", 0, new[] { 0, 1, 2, 3 })]
    [InlineData("on", "Collection options", 2, new[] { 8, 9 })]
    [InlineData("", "Anything", 0, new int[0])]
    public void Matches(string query, string label, int score, int[] matched)
    {
        var match = PaletteMatcher.Match(query, label);

        Assert.NotNull(match);
        Assert.Equal(score, match.Score);
        Assert.Equal(matched, match.Matched);
    }

    [Theory]
    [InlineData("zzz", "Import folder…")]
    [InlineData("import zzz", "Import folder…")]
    [InlineData("tropmi", "Import folder…")]
    public void DoesNotMatch_UnlessEveryWordDoes(string query, string label) => Assert.Null(PaletteMatcher.Match(query, label));

    [Fact]
    public void TheMenuName_CountsLowest()
    {
        var match = PaletteMatcher.Match("libr", "Import folder…", "Library");

        Assert.NotNull(match);
        Assert.Equal(4, match.Score);
        Assert.Empty(match.Matched);
    }
}

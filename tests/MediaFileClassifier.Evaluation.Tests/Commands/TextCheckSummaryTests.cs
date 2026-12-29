using MediaFileClassifier.Evaluation.Commands;

namespace MediaFileClassifier.Evaluation.Tests.Commands;

public sealed class TextCheckSummaryTests
{
    [Fact]
    public void From_ASkippedImage_CostsOnlyTheCheck()
    {
        var summary = TextCheckSummary.From([Sample(found: false, read: false), Sample(found: true, read: true)]);

        Assert.Equal(new TextCheckSummary(Images: 2, Skipped: 1, Missed: 0, OffMilliseconds: 1000, OnMilliseconds: 600), summary);
    }

    [Fact]
    public void From_ASkippedImageWithText_IsCountedAsMissed()
    {
        var summary = TextCheckSummary.From([Sample(found: false, read: true), Sample(found: true, read: false)]);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal(1, summary.Missed);
    }

    [Fact]
    public void From_NoSamples_IsEmpty()
    {
        Assert.Equal(new TextCheckSummary(0, 0, 0, 0, 0), TextCheckSummary.From([]));
    }

    [Theory]
    [InlineData("3", 3)]
    [InlineData("0", 1)]
    public void Parse_Every_IsAtLeastOne(string value, int expected)
    {
        Assert.Equal(expected, CommandOptions.Parse(["--every", value]).Every);
    }

    private static TextCheckSample Sample(bool found, bool read) =>
        new(found, read, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(1000));
}

using MediaFileClassifier.Domain.Text;

namespace MediaFileClassifier.Domain.Tests.Text;

/// <summary>
/// Tests for <see cref="WordDiff"/> (E08-S06-T01, DNEW-20).
/// </summary>
public sealed class WordDiffTests
{
    [Fact]
    public void Compare_SameText_IsOneSameSegment()
    {
        Assert.Equal([new DiffSegment("Two people", DiffKind.Same)], WordDiff.Compare("Two  people", "Two people"));
    }

    [Fact]
    public void Compare_InsertedWord_IsMarkedBetweenTheSameOnes()
    {
        Assert.Equal(
            [new DiffSegment("Beach", DiffKind.Same), new DiffSegment("day", DiffKind.Inserted)],
            WordDiff.Compare("Beach", "Beach day"));
    }

    [Fact]
    public void Compare_ReplacedWord_IsRemovedThenInserted()
    {
        Assert.Equal(
            [
                new DiffSegment("A", DiffKind.Same),
                new DiffSegment("red", DiffKind.Removed),
                new DiffSegment("blue", DiffKind.Inserted),
                new DiffSegment("car", DiffKind.Same),
            ],
            WordDiff.Compare("A red car", "A blue car"));
    }

    [Theory]
    [InlineData("", "New text", DiffKind.Inserted)]
    [InlineData("Old text", "", DiffKind.Removed)]
    public void Compare_EmptySide_IsAllInsertedOrRemoved(string previous, string current, DiffKind kind)
    {
        var segment = Assert.Single(WordDiff.Compare(previous, current));

        Assert.Equal(kind, segment.Kind);
    }

    [Fact]
    public void Compare_CaseDiffers_IsAChange()
    {
        Assert.DoesNotContain(WordDiff.Compare("beach", "Beach"), segment => segment.Kind == DiffKind.Same);
    }

    [Fact]
    public void Compare_TextsTooLongForTheTable_FallBackToRemovedThenInserted()
    {
        var words = string.Join(' ', Enumerable.Repeat("word", 2_001));

        var segments = WordDiff.Compare(words, words + " more");

        Assert.Equal([DiffKind.Removed, DiffKind.Inserted], segments.Select(segment => segment.Kind));
    }
}

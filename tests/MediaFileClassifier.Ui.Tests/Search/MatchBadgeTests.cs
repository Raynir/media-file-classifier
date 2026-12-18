using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.UseCases.Browsing;

namespace MediaFileClassifier.Ui.Tests.Search;

/// <summary>
/// The match badges on result tiles (E09-S06-T01, D884).
/// </summary>
public sealed class MatchBadgeTests
{
    private readonly Localizer localizer = TestLocalizer.EnUs();

    [Theory]
    [InlineData(SearchFields.Title, false, "Title")]
    [InlineData(SearchFields.Transcript, false, "Transcript")]
    [InlineData(SearchFields.OcrText, false, "Text in the image")]
    [InlineData(SearchFields.None, true, "Visual match")]
    [InlineData(SearchFields.FileName, false, "File name")]
    public void EveryMatchType_HasABadge(SearchFields fields, bool semantic, string tooltip)
    {
        var badge = Assert.Single(MatchBadge.For(new ResultMatch(fields, semantic, IsLessRelevant: false), localizer));

        Assert.Equal(tooltip, badge.ToolTip);
        Assert.Null(badge.Text);
    }

    [Fact]
    public void Badges_AreInPriorityOrder_AndOnlyThreeShow_ThenPlusN()
    {
        var match = new ResultMatch(SearchFields.Transcript | SearchFields.Title | SearchFields.Tags | SearchFields.OcrText | SearchFields.FileName, IsSemantic: true, IsLessRelevant: false);

        var badges = MatchBadge.For(match, localizer);

        Assert.Equal(["Visual match", "Transcript", "Title"], badges.Take(3).Select(badge => badge.ToolTip));
        var more = Assert.Single(badges.Skip(3));
        Assert.Equal("+3", more.Text);
        Assert.Equal("Also matched in: Tags, Text in the image, File name", more.ToolTip);
        Assert.Equal(["Visual match", "Transcript"], MatchBadge.For(match, localizer, MatchBadge.MaxOnSmallTile).Take(2).Select(badge => badge.ToolTip));
        Assert.Equal("+4", MatchBadge.For(match, localizer, MatchBadge.MaxOnSmallTile)[^1].Text);
        Assert.Equal("+2", MatchBadge.For(match, localizer, MatchBadge.MaxInRow)[^1].Text);
    }

    [Fact]
    public void ExactlyThreeMatches_ShowWithoutAMoreChip() =>
        Assert.Equal(3, MatchBadge.For(new ResultMatch(SearchFields.Title | SearchFields.Tags | SearchFields.Description, false, false), localizer).Count);

    [Fact]
    public void NoBadges_WhileBrowsing_ForTheSource_ForNotesOnly_OrWhenOnlyLessRelevant()
    {
        Assert.Empty(MatchBadge.For(null, localizer));
        Assert.Empty(MatchBadge.For(new ResultMatch(SearchFields.None, false, false, IsSource: true), localizer));
        Assert.Empty(MatchBadge.For(new ResultMatch(SearchFields.Other, false, false), localizer));
        Assert.Empty(MatchBadge.For(new ResultMatch(SearchFields.None, false, IsLessRelevant: true), localizer));
    }

    [Fact]
    public void TheTooltip_GetsTheMomentOnASecondLine()
    {
        var match = new ResultMatch(SearchFields.Transcript, true, false)
        {
            TranscriptMoment = new MatchMoment(TimeSpan.FromSeconds(84), MomentKind.Transcript),
        };

        Assert.Equal("Matched in: Transcript · Visual match\nMoment: 01:24", MatchReasonText.For(match, localizer));
    }
}

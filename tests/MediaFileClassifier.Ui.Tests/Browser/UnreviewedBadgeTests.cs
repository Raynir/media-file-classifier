using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Ui.Tests.Browser;

/// <summary>
/// The Unreviewed badge of tiles and list rows (E08-S01-T04, D625): a dot on analysed, unreviewed items, last in the badge row.
/// </summary>
public sealed class UnreviewedBadgeTests
{
    [Fact]
    public void Badges_OfAnItemAwaitingReview_AreTheUnreviewedDot_WithItsTooltip()
    {
        var badge = Assert.Single(TileBadge.For(Summary(MediaItemStatus.Indexed, awaitsReview: true)));

        Assert.Equal("Unreviewed", badge.Kind);
        Assert.Equal("Unreviewed", badge.Label);
        Assert.Equal("Not reviewed yet", badge.ToolTip);
    }

    [Fact]
    public void Badges_OfAReviewedOrUnanalysedItem_HaveNoUnreviewedDot()
    {
        Assert.Empty(TileBadge.For(Summary(MediaItemStatus.Indexed, awaitsReview: false)));
    }

    [Fact]
    public void Badges_PutTheUnreviewedDotLast_AfterAvailabilityAndStatus()
    {
        var item = Summary(MediaItemStatus.Error, awaitsReview: true) with { IsFolderOffline = true, Folder = @"E:\Photos" };

        Assert.Equal(["Offline", "Error", "Unreviewed"], TileBadge.For(item).Select(badge => badge.Kind));
    }

    private static MediaItemSummary Summary(MediaItemStatus status, bool awaitsReview) =>
        FakeResultSource.Summary(default, 1, status) with { AwaitsReview = awaitsReview };
}

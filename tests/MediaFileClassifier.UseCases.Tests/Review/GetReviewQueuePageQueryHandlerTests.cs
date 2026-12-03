using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.UseCases.Review.GetReviewQueuePage;
using MediaFileClassifier.UseCases.Tests.Libraries;

namespace MediaFileClassifier.UseCases.Tests.Review;

/// <summary>
/// Tests for <see cref="GetReviewQueuePageQueryHandler"/> (E08-S02-T01). Reading the real queue after a cursor is
/// covered by the Single review tests in Ui.Tests and the queue tests in Infrastructure.Tests.
/// </summary>
public sealed class GetReviewQueuePageQueryHandlerTests
{
    [Fact]
    public async Task Handle_WithoutAnOpenLibrary_ReturnsNoPositions()
    {
        var handler = new GetReviewQueuePageQueryHandler(new FakeLibrarySession());

        var page = await handler.Handle(
            new GetReviewQueuePageQuery(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, null, 4),
            TestContext.Current.CancellationToken);

        Assert.Empty(page);
    }
}

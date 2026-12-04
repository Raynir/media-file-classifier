using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Infrastructure.DataAccess.Review;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;

namespace MediaFileClassifier.Infrastructure.Tests.Review;

/// <summary>
/// Tests for <see cref="ReviewQueue"/> (E08-S01-T02) against a real library database.
/// </summary>
public sealed class ReviewQueueTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IReviewQueue Queue => bed.Library.ReviewQueue;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Queue_HoldsOnlyIndexedUnreviewedItemsWithAiResults()
    {
        var queued = await AddAsync(1, withRun: true);
        await AddAsync(2, withRun: false);
        var reviewed = await AddAsync(3, withRun: true, review: ReviewOutcome.Edited);
        await AddAsync(4, withRun: true, indexed: false);
        var rejected = await AddAsync(5, withRun: true);
        await bed.Library.Metadata.UpdateAsync(rejected.Id, metadata => metadata.RejectActiveRun(AnalyzerKeys.Describer, bed.Clock.Tick()), Token);

        var page = await Queue.GetPageAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, null, 100, Token);

        Assert.Equal([queued.Id], page.Select(position => position.ItemId));
        Assert.Equal(new ReviewProgress(Reviewed: 1, Pending: 1), await Queue.GetProgressAsync(ReviewQueueScope.Library, Token));
        Assert.Equal(2, (await Queue.GetProgressAsync(ReviewQueueScope.Library, Token)).Total);
        Assert.NotEqual(reviewed.Id, page[0].ItemId);
    }

    [Theory]
    [InlineData(ReviewQueueOrder.NewestImportFirst)]
    [InlineData(ReviewQueueOrder.OldestImportFirst)]
    public async Task GetPageAsync_PagesThroughTheQueueInOrder_BreakingTiesById(ReviewQueueOrder order)
    {
        // Items 1-3 share an import time, so the item ID decides between them.
        var items = new List<MediaItem>();
        for (var number = 1; number <= 7; number++)
        {
            items.Add(await AddAsync(number, withRun: true, importedAt: LibraryTestBed.Start.AddMinutes(Math.Max(number, 3))));
        }

        var expected = items.OrderBy(item => item.ImportedAt).ThenBy(item => item.Id.Value.ToString(), StringComparer.Ordinal).Select(item => item.Id).ToList();
        if (order == ReviewQueueOrder.NewestImportFirst)
        {
            expected.Reverse();
        }

        var seen = new List<Id<MediaItem>>();
        ReviewQueuePosition? after = null;
        while (await Queue.GetPageAsync(ReviewQueueScope.Library, order, after, 3, Token) is { Count: > 0 } page)
        {
            seen.AddRange(page.Select(position => position.ItemId));
            after = page[^1];
        }

        Assert.Equal(expected, seen);
        Assert.Equal(expected[0], (await Queue.GetNextAsync(ReviewQueueScope.Library, order, cancellationToken: Token))?.ItemId);
    }

    [Fact]
    public async Task GetNextAsync_AfterAnItemThatLeftTheQueue_ReturnsTheFollowingOne_AndNullAtTheEnd()
    {
        var older = await AddAsync(1, withRun: true, importedAt: LibraryTestBed.Start.AddMinutes(1));
        var newer = await AddAsync(2, withRun: true, importedAt: LibraryTestBed.Start.AddMinutes(2));
        await bed.Library.Items.SetReviewAsync([newer.Id], ReviewOutcome.Accepted, bed.Clock.Tick(), Token);

        var next = await Queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, ReviewQueuePosition.Of(newer), Token);

        Assert.Equal(ReviewQueuePosition.Of(older), next);
        Assert.Null(await Queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, next, Token));
    }

    [Fact]
    public async Task FolderScope_KeepsTheFolderOrASubfolderIgnoringCase()
    {
        var inside = await AddAsync(1, withRun: true, path: "Trips/2024/a.jpg");
        var nested = await AddAsync(2, withRun: true, path: "trips/2025/b.jpg");
        var outside = await AddAsync(3, withRun: true, path: "Tripsy/c.jpg");

        var subfolder = await Queue.GetPageAsync(ReviewQueueScope.Folder(bed.Folder.Id, "TRIPS"), ReviewQueueOrder.OldestImportFirst, null, 10, Token);
        var whole = await Queue.GetProgressAsync(ReviewQueueScope.Folder(bed.Folder.Id), Token);
        var otherFolder = await Queue.GetProgressAsync(ReviewQueueScope.Folder(Id<Domain.Libraries.IndexedFolder>.New()), Token);

        Assert.Equal([inside.Id, nested.Id], subfolder.Select(position => position.ItemId));
        Assert.Equal(3, whole.Pending);
        Assert.Equal(0, otherFolder.Total);
        Assert.DoesNotContain(outside.Id, subfolder.Select(position => position.ItemId));
    }

    [Fact]
    public async Task ItemsScope_KeepsTheChosenItems_AnyNumberOfThem()
    {
        var first = await AddAsync(1, withRun: true);
        await AddAsync(2, withRun: true);
        var third = await AddAsync(3, withRun: true);

        // More IDs than SQLite allows parameters: they go in as one JSON parameter.
        var ids = Enumerable.Range(0, 40_000).Select(_ => Id<MediaItem>.New()).Append(first.Id).Append(third.Id).ToList();
        var page = await Queue.GetPageAsync(ReviewQueueScope.Items(ids), ReviewQueueOrder.OldestImportFirst, null, 10, Token);

        Assert.Equal([first.Id, third.Id], page.Select(position => position.ItemId));
        Assert.Equal(new ReviewProgress(0, 2), await Queue.GetProgressAsync(ReviewQueueScope.Items(ids), Token));
    }

    [Fact]
    public async Task ApplyingARun_RaisesChanged_SoTheCountsCanFollow()
    {
        var item = await AddAsync(1, withRun: false);
        var raised = 0;
        bed.Library.AnalyzerStates.Changed += (_, _) => raised++;

        await ApplyRunAsync(item.Id, "Dog", ["dog"]);

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task StagingARun_AndReplacingItWithARunThatChangesNothing_RaiseChanged_SoTheNewSuggestionsCountFollows()
    {
        var item = await AddAsync(1, withRun: false);
        await ApplyRunAsync(item.Id, "Dog", ["dog"]);
        var raised = 0;
        bed.Library.AnalyzerStates.Changed += (_, _) => raised++;

        await ApplyRunAsync(item.Id, "Dog park", ["dog"], stage: true);
        Assert.Equal(1, raised);

        await ApplyRunAsync(item.Id, "Dog", ["dog"]);
        Assert.Equal(2, raised);
    }

    [Fact]
    public async Task Summaries_FlagExactlyTheItemsInTheQueue_ForTheUnreviewedBadge()
    {
        var queued = await AddAsync(1, withRun: true);
        var reviewed = await AddAsync(2, withRun: true, review: ReviewOutcome.Accepted);
        var unanalysed = await AddAsync(3, withRun: false);
        var notIndexed = await AddAsync(4, withRun: true, indexed: false);

        var summaries = await bed.Library.Items.GetSummariesByIdsAsync([queued.Id, reviewed.Id, unanalysed.Id, notIndexed.Id], Token);

        Assert.Equal([queued.Id], summaries.Where(summary => summary.AwaitsReview).Select(summary => summary.Id));
        Assert.Equal(1, (await Queue.GetProgressAsync(ReviewQueueScope.Library, Token)).Pending);
    }

    [Fact]
    public async Task ReAnalysis_WithChangedOutput_PutsAReviewedItemBackInTheQueue()
    {
        var item = await AddAsync(1, withRun: true, review: ReviewOutcome.Rejected);
        item.SetFavorite(true, bed.Clock.Tick());
        await bed.Library.Items.UpdateAsync(item, Token);
        Assert.Null(await Queue.GetNextAsync(ReviewQueueScope.Library, cancellationToken: Token));

        await ApplyRunAsync(item.Id, "Dog on a beach", ["dog"]);

        var stored = await bed.Library.Items.GetAsync(item.Id, Token);
        Assert.NotNull(stored);
        Assert.Equal(ReviewStatus.Unreviewed, stored.ReviewStatus);
        Assert.Null(stored.ReviewOutcome);
        Assert.Equal(bed.Clock.GetUtcNow(), stored.ReviewStatusChangedAt);
        Assert.True(stored.IsFavorite);
        Assert.Equal(item.Id, (await Queue.GetNextAsync(ReviewQueueScope.Library, cancellationToken: Token))?.ItemId);
    }

    [Fact]
    public async Task ReAnalysis_WithTheSameOutput_KeepsTheReview()
    {
        var item = await AddAsync(1, withRun: true, review: ReviewOutcome.Accepted);

        await ApplyRunAsync(item.Id, "Dog", ["dog"]);

        var stored = await bed.Library.Items.GetAsync(item.Id, Token);
        Assert.NotNull(stored);
        Assert.Equal(ReviewStatus.Reviewed, stored.ReviewStatus);
        Assert.Equal(ReviewOutcome.Accepted, stored.ReviewOutcome);
        Assert.Equal(item.ReviewStatusChangedAt, stored.ReviewStatusChangedAt);
        Assert.Null(await Queue.GetNextAsync(ReviewQueueScope.Library, cancellationToken: Token));
    }

    [Fact]
    public async Task ReAnalysis_OfAnUnreviewedItem_KeepsItsChangeTime()
    {
        var item = await AddAsync(1, withRun: true);

        await ApplyRunAsync(item.Id, "Cat", ["cat"]);

        var stored = await bed.Library.Items.GetAsync(item.Id, Token);
        Assert.NotNull(stored);
        Assert.Equal(ReviewStatus.Unreviewed, stored.ReviewStatus);
        Assert.Null(stored.ReviewStatusChangedAt);
    }

    [Fact]
    public async Task WithSuggestionsScope_KeepsItemsWithAPendingSuggestion()
    {
        var suggested = await AddAsync(1, withRun: true);
        await AddAsync(2, withRun: true);

        // A re-analysis that adds a tag flags it as a new suggestion (D020).
        await ApplyRunAsync(suggested.Id, "Dog", ["dog", "beach"]);

        var page = await Queue.GetPageAsync(ReviewQueueScope.WithSuggestions, ReviewQueueOrder.NewestImportFirst, null, 10, Token);

        Assert.Equal([suggested.Id], page.Select(position => position.ItemId));
    }

    [Fact]
    public async Task WithSuggestionsScope_IncludesReviewedItemsAndStagedRuns_AndTheyLeaveTheirReviewStateAlone()
    {
        var reviewed = await AddAsync(1, withRun: true, review: ReviewOutcome.Accepted);
        var staged = await AddAsync(2, withRun: true, review: ReviewOutcome.Edited);
        await AddAsync(3, withRun: true);
        await ApplyRunAsync(reviewed.Id, "Dog", ["dog", "beach"]);
        await bed.Library.Items.SetReviewAsync([reviewed.Id], ReviewOutcome.Accepted, bed.Clock.Tick(), Token);

        await ApplyRunAsync(staged.Id, "Cat", ["cat"], stage: true);

        var page = await Queue.GetPageAsync(ReviewQueueScope.WithSuggestions, ReviewQueueOrder.NewestImportFirst, null, 10, Token);
        var progress = await Queue.GetProgressAsync(ReviewQueueScope.WithSuggestions, Token);

        Assert.Equal([staged.Id, reviewed.Id], page.Select(position => position.ItemId));
        Assert.Equal(new ReviewProgress(0, 2), progress);
        Assert.Equal(ReviewStatus.Reviewed, (await bed.Library.Items.GetAsync(staged.Id, Token))!.ReviewStatus);
        Assert.Equal("Dog", (await bed.Library.Metadata.GetAsync(staged.Id, Token)).GetEffectiveValue(DescriptiveField.Title)!.Value.Text);
    }

    [Fact]
    public async Task StagedScope_HoldsOnlyTheItemsWithAStagedRun_ReviewedOrNot()
    {
        var suggested = await AddAsync(1, withRun: true);
        var staged = await AddAsync(2, withRun: true, review: ReviewOutcome.Accepted);
        await ApplyRunAsync(suggested.Id, "Dog", ["dog"]);
        await bed.Library.Metadata.UpdateAsync(suggested.Id, metadata => metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Mine"), bed.Clock.Tick()), Token);
        await ApplyRunAsync(suggested.Id, "Dog park", ["dog"]);
        await ApplyRunAsync(staged.Id, "Cat", ["cat"], stage: true);

        var page = await Queue.GetPageAsync(ReviewQueueScope.Staged, ReviewQueueOrder.NewestImportFirst, null, 10, Token);
        var all = await Queue.GetPageAsync(ReviewQueueScope.WithSuggestions, ReviewQueueOrder.NewestImportFirst, null, 10, Token);

        Assert.Equal([staged.Id], page.Select(position => position.ItemId));
        Assert.Equal(new ReviewProgress(0, 1), await Queue.GetProgressAsync(ReviewQueueScope.Staged, Token));
        Assert.Equal([staged.Id, suggested.Id], all.Select(position => position.ItemId));
    }

    [Fact]
    public async Task LowestConfidenceFirst_OrdersByTheItemsLowestScore_UnscoredLast_TiesByNewestImport()
    {
        // Lowest score per item: a 0.2, b 0.4 (tag), c 0.4 (title), d and e unscored. b and c tie, so the newer c comes first.
        var a = await AddScoredAsync(1, titleConfidence: 0.2, tagConfidence: 0.9);
        var b = await AddScoredAsync(2, titleConfidence: 0.8, tagConfidence: 0.4);
        var c = await AddScoredAsync(3, titleConfidence: 0.4, tagConfidence: null);
        var d = await AddScoredAsync(4, titleConfidence: null, tagConfidence: null);
        var e = await AddScoredAsync(5, titleConfidence: null, tagConfidence: null);
        var expected = new[] { a, c, b, e, d }.Select(item => item.Id).ToList();

        var seen = new List<Id<MediaItem>>();
        ReviewQueuePosition? after = null;
        while (await Queue.GetPageAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, after, 2, Token) is { Count: > 0 } page)
        {
            seen.AddRange(page.Select(position => position.ItemId));
            after = page[^1];
        }

        Assert.Equal(expected, seen);
        Assert.Equal(a.Id, (await Queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, cancellationToken: Token))?.ItemId);
    }

    [Fact]
    public async Task LowestConfidenceFirst_AfterAnItemThatLeftTheQueue_ContinuesFromItsScore()
    {
        var low = await AddScoredAsync(1, titleConfidence: 0.1, tagConfidence: null);
        var mid = await AddScoredAsync(2, titleConfidence: 0.5, tagConfidence: null);
        var unscored = await AddScoredAsync(3, titleConfidence: null, tagConfidence: null);
        await bed.Library.Items.SetReviewAsync([mid.Id], ReviewOutcome.Accepted, bed.Clock.Tick(), Token);

        var afterLow = await Queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, ReviewQueuePosition.Of(low), Token);
        var afterMid = await Queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, ReviewQueuePosition.Of(mid), Token);

        Assert.Equal(unscored.Id, afterLow?.ItemId);
        Assert.Equal(unscored.Id, afterMid?.ItemId);
        Assert.Null(await Queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, afterMid, Token));
    }

    [Fact]
    public async Task LowestConfidenceFirst_PositionsCarryTheScore_SoTheCursorSurvivesItsItemGoingAway()
    {
        var low = await AddScoredAsync(1, titleConfidence: 0.1, tagConfidence: null);
        var mid = await AddScoredAsync(2, titleConfidence: 0.5, tagConfidence: null);
        var high = await AddScoredAsync(3, titleConfidence: 0.9, tagConfidence: null);

        var first = await Queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, cancellationToken: Token);
        // The cursor's item is unknown to the library (deleted since): only its own score places it.
        var gone = new ReviewQueuePosition(Id<MediaItem>.New(), LibraryTestBed.Start, 0.4);
        var afterGone = await Queue.GetPageAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, gone, 10, Token);

        Assert.Equal(0.1, first?.Confidence);
        Assert.Equal([mid.Id, high.Id], afterGone.Select(position => position.ItemId));
        Assert.Equal(low.Id, first?.ItemId);
    }

    [Fact]
    public async Task LowestConfidenceFirst_UsesOnlyTheActiveRun_AndHonoursTheScope()
    {
        var replaced = await AddScoredAsync(1, titleConfidence: 0.1, tagConfidence: null);
        var other = await AddScoredAsync(2, titleConfidence: 0.3, tagConfidence: null, path: "other/b.jpg");

        // The new run makes the first one inactive, so the old 0.1 no longer counts: the item now scores 0.7.
        await ApplyRunAsync(replaced.Id, "Cat", ["cat"], titleConfidence: 0.7);

        var library = await Queue.GetPageAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, null, 10, Token);
        var scoped = await Queue.GetPageAsync(ReviewQueueScope.Folder(bed.Folder.Id, "album"), ReviewQueueOrder.LowestConfidenceFirst, null, 10, Token);

        Assert.Equal([other.Id, replaced.Id], library.Select(position => position.ItemId));
        Assert.Equal([replaced.Id], scoped.Select(position => position.ItemId));
    }

    [Fact]
    public async Task LowestConfidenceFirst_KeepsTheScoreThroughWholeItemWrites_AndForgetsItWhenAiResultsAreRemoved()
    {
        var scored = await AddScoredAsync(1, titleConfidence: 0.2, tagConfidence: null);
        var unscored = await AddScoredAsync(2, titleConfidence: null, tagConfidence: null);

        // A whole-item write (a scan, a favourite) must not reset the stored score.
        var stored = await bed.Library.Items.GetAsync(scored.Id, Token) ?? throw new InvalidOperationException();
        await bed.Library.Items.UpdateAsync(stored, Token);
        var afterWrite = await Queue.GetPageAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, null, 10, Token);

        await bed.Library.Metadata.RemoveAiResultsAsync([scored.Id], Token);
        await bed.Library.Metadata.UpdateAsync(scored.Id, metadata => { }, Token);

        Assert.Equal([scored.Id, unscored.Id], afterWrite.Select(position => position.ItemId));
        Assert.False(await Queue.HasConfidenceAsync(Token));
    }

    [Fact]
    public async Task LowestConfidenceFirst_IgnoresValuesTheUserSetAndTagsTheUserRejected()
    {
        // Both of a's scores are hidden by the user (title edited, tag rejected), so a counts as unscored; b scores 0.6.
        var a = await AddScoredAsync(1, titleConfidence: 0.1, tagConfidence: 0.15);
        var b = await AddScoredAsync(2, titleConfidence: 0.6, tagConfidence: null);

        await bed.Library.Metadata.UpdateAsync(a.Id, metadata =>
        {
            metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("My title"), bed.Clock.Tick());
            metadata.RejectTag(TagName.From("dog"), bed.Clock.Tick());
        }, Token);

        var page = await Queue.GetPageAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, null, 10, Token);

        Assert.Equal([b.Id, a.Id], page.Select(position => position.ItemId));
    }

    [Fact]
    public async Task HasConfidenceAsync_IsTrueOnlyOnceSomeAiResultHasAScore()
    {
        await AddScoredAsync(1, titleConfidence: null, tagConfidence: null);
        Assert.False(await Queue.HasConfidenceAsync(Token));

        await AddScoredAsync(2, titleConfidence: null, tagConfidence: 0.6);
        Assert.True(await Queue.HasConfidenceAsync(Token));
    }

    [Fact]
    public async Task GetPageAsync_LimitOutOfRange_Throws()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Queue.GetPageAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, null, 0, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Queue.GetPageAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, null, 1001, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Queue.GetPageAsync(ReviewQueueScope.Library, (ReviewQueueOrder)9, null, 1, Token));
    }

    private async Task<MediaItem> AddScoredAsync(int number, double? titleConfidence, double? tagConfidence, string? path = null)
    {
        var item = await AddAsync(number, withRun: false, path: path);
        await ApplyRunAsync(item.Id, "Dog", ["dog"], titleConfidence, tagConfidence);
        return item;
    }

    private async Task<MediaItem> AddAsync(
        int number,
        bool withRun,
        ReviewOutcome? review = null,
        bool indexed = true,
        DateTimeOffset? importedAt = null,
        string? path = null)
    {
        var at = importedAt ?? LibraryTestBed.Start.AddMinutes(number);
        var item = MediaItem.Discover(bed.Folder.Id, RelativePath.From(path ?? $"album/IMG_{number:D5}.jpg"), MediaType.Image, 1000, at, at, (UInt128)number, at);
        item.ChangeStatus(MediaItemStatus.Pending, at);
        if (indexed)
        {
            item.ChangeStatus(MediaItemStatus.Indexed, at);
        }

        await bed.Library.Items.AddAsync(item, Token);
        if (withRun)
        {
            await ApplyRunAsync(item.Id, "Dog", ["dog"]);
        }

        // Reviewed after the run: the first run changes the effective values, so it would send the item back.
        if (review is { } outcome)
        {
            await bed.Library.Items.SetReviewAsync([item.Id], outcome, at, Token);
            item.MarkReviewed(outcome, at);
        }

        return item;
    }

    private async Task ApplyRunAsync(Id<MediaItem> itemId, string title, string[] tags, double? titleConfidence = null, double? tagConfidence = null, bool stage = false)
    {
        var run = AnalysisRun.Start(itemId, AnalyzerKeys.Describer, bed.Model, "p1", bed.Clock.Tick());
        run.Complete(bed.Clock.Tick());
        var now = bed.Clock.GetUtcNow();
        if (stage)
        {
            await bed.Library.AnalyzerStates.StageRunAsync(
                run,
                [AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText(title), null, now)],
                [.. tags.Select(tag => TagAssignment.Ai(run, TagName.From(tag), null, now))],
                AnalyzerState.Done(itemId, AnalyzerKeys.Describer, run.Id, now),
                Token);
            return;
        }

        await bed.Library.AnalyzerStates.ApplyRunAsync(
            run,
            [AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText(title), titleConfidence, now)],
            [.. tags.Select(tag => TagAssignment.Ai(run, TagName.From(tag), tagConfidence, now))],
            1,
            AnalyzerState.Done(itemId, AnalyzerKeys.Describer, run.Id, now),
            Token);
    }
}

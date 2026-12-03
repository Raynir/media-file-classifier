using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Infrastructure.Tests.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Review.ReviewItems;

namespace MediaFileClassifier.Infrastructure.Tests.Review;

/// <summary>
/// Tests for the review actions Accept and Edit (E08-S03-T01, D021) against a real library: what they write, and what a
/// later re-analysis does to it through <see cref="Abstractions.Repositories.IAnalyzerStateRepository.ApplyRunAsync"/>.
/// </summary>
public sealed partial class ReviewActionFlowTests : IAsyncLifetime
{
    private static readonly DescriptiveField Title = DescriptiveField.Title;
    private static readonly DescriptiveField Description = DescriptiveField.Description;

    private MetadataTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await MetadataTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Accept_ConfirmsEveryAiValueAndTag_FromTheActiveRun_AndMarksTheItemAccepted()
    {
        var run = await ApplyAsync("Beach", "Sand and sea", ["sea", "sand"]);

        var result = await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);

        Assert.Equal([bed.Item.Id], result.ChangedItemIds);
        var metadata = await bed.GetAsync();
        Assert.All(metadata.GetEffectiveValues(), value => AssertAcceptedFrom(run, value.Source, value.Origin, value.RunId));
        Assert.Equal(2, metadata.GetEffectiveTags().Count);
        Assert.All(metadata.GetEffectiveTags(), tag => AssertAcceptedFrom(run, tag.Source, tag.Origin, tag.RunId));
        await AssertReviewAsync(ReviewOutcome.Accepted);
        Assert.Equal([bed.Item.Id], Assert.Single(bed.Published).ItemIds);
    }

    [Fact]
    public async Task Accept_ThenAReanalysisThatChangesValues_GivesSuggestions_InsteadOfOverwriting()
    {
        await ApplyAsync("Beach", "Sand and sea", ["sea", "sand"]);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);

        var second = await ApplyAsync("Beach day", "Sand and sea", ["sea"]);

        var metadata = await bed.GetAsync();
        Assert.Equal("Beach", metadata.GetEffectiveValue(Title)?.Value.Text);
        Assert.Equal(second.Id, metadata.GetUserValue(Title)?.SuggestionRunId);
        Assert.Null(metadata.GetUserValue(Description)?.SuggestionRunId);
        Assert.Equal(["sand", "sea"], metadata.GetEffectiveTags().Select(tag => tag.Tag.Value).Order());
        Assert.Equal(TagSuggestionKind.Removed, metadata.GetTagSuggestion(TagName.From("sand"))?.Kind);

        // Only user-owned values differ, so nothing effective changed and the review stays (D020, D021).
        await AssertReviewAsync(ReviewOutcome.Accepted);
    }

    [Fact]
    public async Task Accept_ThenAReanalysisThatAddsATag_SuggestsIt_AndSendsTheItemBackToReview()
    {
        await ApplyAsync("Beach", null, ["sea"]);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);

        await ApplyAsync("Beach", null, ["sea", "dog"]);

        // The tag isn't user-owned, so it becomes effective and is flagged; the effective tags changed (D021).
        var metadata = await bed.GetAsync();
        Assert.Equal(TagSuggestionKind.Added, metadata.GetTagSuggestion(TagName.From("dog"))?.Kind);
        Assert.Equal(UserValueOrigin.Accepted, metadata.GetEffectiveTags().Single(tag => tag.Tag == TagName.From("sea")).Origin);
        await AssertReviewAsync(null);
    }

    [Fact]
    public async Task Accept_KeepsValuesTheUserEdited()
    {
        await ApplyAsync("Beach", "Sand and sea", []);
        await bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], [new MetadataEdit.SetField(Title, FieldValue.FromText("My beach"))]), Token);

        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);

        var title = (await bed.GetAsync()).GetUserValue(Title);
        Assert.Equal(("My beach", UserValueOrigin.Edited), (title?.Value.Text, title?.Origin));
        Assert.Equal(UserValueOrigin.Accepted, (await bed.GetAsync()).GetUserValue(Description)?.Origin);
    }

    [Fact]
    public async Task Accept_OnAnItemWithNothingToConfirm_StillReviewsIt_AndPublishesNoChange()
    {
        await ApplyAsync("Beach", null, []);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);
        bed.Published.Clear();
        await bed.Open.Items.SetReviewAsync([bed.Item.Id], null, bed.Library.Clock.Tick(), Token);

        var result = await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);

        Assert.Empty(result.ChangedItemIds);
        Assert.Empty(bed.Published);
        await AssertReviewAsync(ReviewOutcome.Accepted);
    }

    [Fact]
    public async Task Accept_Again_KeepsTheReviewDate()
    {
        await ApplyAsync("Beach", null, []);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);
        var reviewedAt = (await bed.Open.Items.GetAsync(bed.Item.Id, Token))!.ReviewStatusChangedAt;
        bed.Library.Clock.Tick();

        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);

        Assert.Equal(reviewedAt, (await bed.Open.Items.GetAsync(bed.Item.Id, Token))!.ReviewStatusChangedAt);
    }

    [Fact]
    public async Task Accept_ManyItems_ReviewsEachExistingItem_AndSkipsMissingOnes()
    {
        var other = await bed.AddItemAsync(2);
        await ApplyAsync("Beach", null, ["sea"]);
        await ApplyAsync("Dog", null, ["dog"], other);
        var gone = await bed.AddItemAsync(3);
        await bed.Open.Items.DeleteAsync(gone.Id, Token);

        var result = await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id, other.Id, gone.Id], ReviewAction.Accept), Token);

        Assert.Equal(new[] { bed.Item.Id, other.Id }.ToHashSet(), result.ChangedItemIds.ToHashSet());
        await AssertReviewAsync(ReviewOutcome.Accepted);
        await AssertReviewAsync(ReviewOutcome.Accepted, other);
    }

    [Fact]
    public async Task Accept_SkipsItemsWithoutAnAiRun_AndNamesTheReviewedItems()
    {
        // Items without AI results are never queued and don't count in review progress (D620).
        var plain = await bed.AddItemAsync(2);
        await ApplyAsync("Beach", null, []);

        var result = await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id, plain.Id], ReviewAction.Accept), Token);

        Assert.Equal([bed.Item.Id], result.ReviewedItemIds);
        await AssertReviewAsync(ReviewOutcome.Accepted);
        await AssertReviewAsync(null, plain);
    }

    [Fact]
    public async Task Accept_ManyItems_IsNotLoggedAsABulkEdit()
    {
        var other = await bed.AddItemAsync(2);
        await ApplyAsync("Beach", null, ["sea"]);
        await ApplyAsync("Dog", null, ["dog"], other);

        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id, other.Id], ReviewAction.Accept), Token);

        Assert.Equal(0, await bed.Open.Activity.CountAsync(new ActivityFilter([ActivityEventType.BulkEdit]), Token));
    }

    [Fact]
    public async Task Accept_AfterReject_TakesTheRejectionBack_AndAcceptsTheRunsValues()
    {
        var run = await ApplyAsync("Beach", null, ["sea"]);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Reject), Token);

        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);

        var metadata = await bed.GetAsync();
        Assert.False(Assert.Single(metadata.Runs).IsRejected);
        var title = metadata.GetEffectiveValue(Title)!;
        AssertAcceptedFrom(run, title.Source, title.Origin, title.RunId);
        Assert.Equal("Beach", title.Value.Text);
        Assert.Equal(UserValueOrigin.Accepted, Assert.Single(metadata.GetEffectiveTags()).Origin);
        await AssertReviewAsync(ReviewOutcome.Accepted);
    }

    [Fact]
    public async Task EditInReview_MarksTheItemEdited_AndOnlyTheChangedFieldBecomesUserOwned()
    {
        await ApplyAsync("Beach", "Sand and sea", ["sea"]);

        await bed.Sender.Send(
            new EditMetadataCommand([bed.Item.Id], [new MetadataEdit.SetField(Title, FieldValue.FromText("My beach"))], Review: ReviewOutcome.Edited),
            Token);

        await AssertReviewAsync(ReviewOutcome.Edited);
        var metadata = await bed.GetAsync();
        Assert.Equal(UserValueOrigin.Edited, metadata.GetUserValue(Title)?.Origin);
        Assert.Null(metadata.GetUserValue(Description));
        Assert.Equal(MetadataSource.AI, Assert.Single(metadata.GetEffectiveTags()).Source);

        // Untouched AI values stay AI values, so a re-analysis still updates them (D020, D021).
        await ApplyAsync("Beach day", "Sand, sea and a dog", ["sea", "dog"]);
        metadata = await bed.GetAsync();
        Assert.Equal("My beach", metadata.GetEffectiveValue(Title)?.Value.Text);
        Assert.Equal("Sand, sea and a dog", metadata.GetEffectiveValue(Description)?.Value.Text);
        Assert.Equal(2, metadata.GetEffectiveTags().Count);
    }

    [Fact]
    public async Task EditOutsideReview_LeavesTheReviewStateAlone()
    {
        await ApplyAsync("Beach", null, []);

        await bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], [new MetadataEdit.SetField(Title, FieldValue.FromText("My beach"))]), Token);

        await AssertReviewAsync(null);
    }

    [Fact]
    public async Task ReviewWrite_ThatFails_LeavesNeitherTheMetadataNorTheReviewState()
    {
        await ApplyAsync("Beach", null, []);

        await Assert.ThrowsAsync<InvalidOperationException>(() => bed.Open.Items.ReviewAsync(
            [bed.Item.Id],
            metadata =>
            {
                metadata.AcceptAll(bed.Library.Clock.GetUtcNow());
                throw new InvalidOperationException("failed");
            },
            ReviewOutcome.Accepted,
            bed.Library.Clock.Tick(),
            cancellationToken: Token));

        Assert.Null((await bed.GetAsync()).GetUserValue(Title));
        await AssertReviewAsync(null);
    }

    [Fact]
    public async Task Reject_HidesTheAiTextAndTags_KeepsUserValuesAndTheRun_AndMarksTheItemRejected()
    {
        var run = await ApplyAsync("Beach", "Sand and sea", ["sea", "sand"]);
        await bed.Sender.Send(
            new EditMetadataCommand([bed.Item.Id], [new MetadataEdit.SetField(Title, FieldValue.FromText("My beach")), new MetadataEdit.ConfirmTag(TagName.From("sea"))]),
            Token);

        var result = await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Reject), Token);

        Assert.Equal([bed.Item.Id], result.ChangedItemIds);
        var metadata = await bed.GetAsync();
        Assert.Equal("My beach", metadata.GetEffectiveValue(Title)?.Value.Text);
        Assert.Null(metadata.GetEffectiveValue(Description));
        var tag = Assert.Single(metadata.GetEffectiveTags());
        Assert.Equal(("sea", MetadataSource.User), (tag.Tag.Value, tag.Source));
        Assert.True(Assert.Single(metadata.Runs, kept => kept.Id == run.Id).IsRejected);
        await AssertReviewAsync(ReviewOutcome.Rejected);
    }

    [Fact]
    public async Task Reject_RejectsTheActiveRunOfEveryAnalyzer()
    {
        await ApplyAsync("Beach", null, ["sea"]);
        await ApplyAsync("Beach", null, ["sign"], analyzer: AnalyzerKeys.Ocr);

        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Reject), Token);

        var metadata = await bed.GetAsync();
        Assert.Equal(2, metadata.Runs.Count(run => run.IsActive && run.IsRejected));
        Assert.Empty(metadata.GetEffectiveValues());
        Assert.Empty(metadata.GetEffectiveTags());
    }

    [Fact]
    public async Task Reject_TakesTheItemOutOfTheQueue_AndAReanalysisBringsItBackWithANewActiveRun()
    {
        await IndexAsync();
        var rejected = await ApplyAsync("Beach", null, ["sea"]);
        Assert.Equal(1, (await bed.Open.ReviewQueue.GetProgressAsync(ReviewQueueScope.Library, Token)).Pending);
        var changes = 0;
        bed.Open.Items.Changed += (_, _) => changes++;

        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Reject), Token);

        Assert.True(changes > 0);
        Assert.Equal(new ReviewProgress(Reviewed: 1, Pending: 0), await bed.Open.ReviewQueue.GetProgressAsync(ReviewQueueScope.Library, Token));

        var next = await ApplyAsync("Beach day", null, ["sea"]);

        var metadata = await bed.GetAsync();
        Assert.Equal(next.Id, metadata.GetActiveRun(AnalyzerKeys.Describer)?.Id);
        var previous = Assert.Single(metadata.GetPreviousRuns(AnalyzerKeys.Describer));
        Assert.Equal((rejected.Id, true), (previous.Id, previous.IsRejected));
        Assert.Equal("Beach day", metadata.GetEffectiveValue(Title)?.Value.Text);
        await AssertReviewAsync(null);
        Assert.Equal(1, (await bed.Open.ReviewQueue.GetProgressAsync(ReviewQueueScope.Library, Token)).Pending);
    }

    private static void AssertAcceptedFrom(AnalysisRun run, MetadataSource source, UserValueOrigin? origin, Domain.Identity.Id<AnalysisRun>? runId) =>
        Assert.Equal((MetadataSource.User, UserValueOrigin.Accepted, run.Id), (source, origin, runId));

    private async Task AssertReviewAsync(ReviewOutcome? outcome, MediaItem? item = null)
    {
        var stored = await bed.Open.Items.GetAsync((item ?? bed.Item).Id, Token);
        Assert.NotNull(stored);
        Assert.Equal(
            (outcome is null ? ReviewStatus.Unreviewed : ReviewStatus.Reviewed, outcome),
            (stored.ReviewStatus, stored.ReviewOutcome));
    }

    private async Task IndexAsync()
    {
        var item = (await bed.Open.Items.GetAsync(bed.Item.Id, Token))!;
        if (item.Status != MediaItemStatus.Pending)
        {
            item.ChangeStatus(MediaItemStatus.Pending, bed.Library.Clock.Tick());
        }

        item.ChangeStatus(MediaItemStatus.Indexed, bed.Library.Clock.Tick());
        await bed.Open.Items.UpdateAsync(item, Token);
    }

    // A completed run applied the way analysis does it (E06-S07-T03), so the re-analysis review reset runs too.
    private async Task<AnalysisRun> ApplyAsync(string title, string? description, IReadOnlyList<string> tags, MediaItem? item = null, string analyzer = AnalyzerKeys.Describer)
    {
        var target = (item ?? bed.Item).Id;
        var clock = bed.Library.Clock;
        var run = AnalysisRun.Start(target, analyzer, bed.Library.Model, "p1", clock.Tick());
        run.Complete(clock.Tick());
        var now = clock.Tick();
        List<AiFieldValue> values = [AiFieldValue.For(run, Title, FieldValue.FromText(title), 0.9, now)];
        if (description is not null)
        {
            values.Add(AiFieldValue.For(run, Description, FieldValue.FromText(description), 0.8, now));
        }

        await bed.Open.AnalyzerStates.ApplyRunAsync(
            run,
            values,
            [.. tags.Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.8, now))],
            1,
            AnalyzerState.Done(target, analyzer, run.Id, now),
            Token);
        return run;
    }
}

using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Review.ReviewItems;
using MediaFileClassifier.UseCases.Review.SkipReviewItem;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Infrastructure.Tests.Review;

/// <summary>
/// Tests for the review action undo (E08-S03-T04) against a real library: each action is put back as it was, metadata,
/// run rejections and review state together.
/// </summary>
public sealed partial class ReviewActionFlowTests
{
    [Fact]
    public async Task UndoAccept_PutsBackTheAiValues_AndTheReviewStateWithItsDate()
    {
        await ApplyAsync("Beach", "Sand and sea", ["sea", "sand"]);
        var before = (await bed.Open.Items.GetAsync(bed.Item.Id, Token))!;
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);
        bed.Published.Clear();

        var result = await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        Assert.Equal(ReviewUndoAction.Accept, result.Action);
        Assert.Equal([bed.Item.Id], result.ItemIds);
        var metadata = await bed.GetAsync();
        Assert.All(metadata.GetEffectiveValues(), value => Assert.Equal(MetadataSource.AI, value.Source));
        Assert.All(metadata.GetEffectiveTags(), tag => Assert.Equal(MetadataSource.AI, tag.Source));
        var after = (await bed.Open.Items.GetAsync(bed.Item.Id, Token))!;
        Assert.Equal((before.ReviewStatus, before.ReviewOutcome, before.ReviewStatusChangedAt), (after.ReviewStatus, after.ReviewOutcome, after.ReviewStatusChangedAt));
        Assert.Equal([bed.Item.Id], Assert.Single(bed.Published).ItemIds);
        Assert.Equal(0, bed.Services.GetRequiredService<ReviewUndoStack>().Count);
    }

    [Fact]
    public async Task UndoReject_MakesTheRunEffectiveAgain_AndBringsBackTheSuggestionItCleared()
    {
        await ApplyAsync("Beach", null, ["sea"]);
        await bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], [new MetadataEdit.SetField(Title, FieldValue.FromText("My beach"))]), Token);
        var second = await ApplyAsync("Beach day", null, ["sea"]);
        Assert.Equal(second.Id, (await bed.GetAsync()).GetUserValue(Title)?.SuggestionRunId);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Reject), Token);
        Assert.Null((await bed.GetAsync()).GetUserValue(Title)?.SuggestionRunId);

        await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        var metadata = await bed.GetAsync();
        Assert.False(metadata.GetActiveRun(AnalyzerKeys.Describer)!.IsRejected);
        Assert.Equal(second.Id, metadata.GetUserValue(Title)?.SuggestionRunId);
        Assert.Equal("sea", Assert.Single(metadata.GetEffectiveTags()).Tag.Value);
        await AssertReviewAsync(null);
    }

    [Fact]
    public async Task UndoAccept_OfARejectedItem_RejectsItsRunsAgain()
    {
        await ApplyAsync("Beach", null, ["sea"]);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Reject), Token);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);

        await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        var metadata = await bed.GetAsync();
        Assert.True(metadata.GetActiveRun(AnalyzerKeys.Describer)!.IsRejected);
        Assert.Empty(metadata.GetEffectiveTags());
        await AssertReviewAsync(ReviewOutcome.Rejected);

        // The Reject below it is still undoable.
        Assert.Equal(ReviewUndoAction.Reject, (await bed.Sender.Send(new UndoReviewActionCommand(), Token)).Action);
        Assert.False((await bed.GetAsync()).GetActiveRun(AnalyzerKeys.Describer)!.IsRejected);
        await AssertReviewAsync(null);
    }

    [Fact]
    public async Task UndoEdit_PutsBackTheAiValue_AndTheItemIsUnreviewedAgain()
    {
        await ApplyAsync("Beach", null, ["sea"]);
        await bed.Sender.Send(
            new EditMetadataCommand([bed.Item.Id], [new MetadataEdit.SetField(Title, FieldValue.FromText("Mine"))], Review: ReviewOutcome.Edited),
            Token);

        var result = await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        Assert.Equal(ReviewUndoAction.Edit, result.Action);
        var title = (await bed.GetAsync()).GetEffectiveValue(Title);
        Assert.Equal(("Beach", MetadataSource.AI), (title?.Value.Text, title?.Source));
        await AssertReviewAsync(null);
    }

    [Fact]
    public async Task UndoSkip_ReturnsTheItem_AndWritesNothing()
    {
        await ApplyAsync("Beach", null, ["sea"]);
        await bed.Sender.Send(new SkipReviewItemCommand(bed.Item.Id), Token);
        bed.Published.Clear();

        var result = await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        Assert.Equal(ReviewUndoAction.Skip, result.Action);
        Assert.Equal([bed.Item.Id], result.ItemIds);
        Assert.Empty(bed.Published);
        Assert.Equal(0, await bed.Open.Activity.CountAsync(new ActivityFilter([ActivityEventType.Review]), Token));
    }

    [Fact]
    public async Task UndoAccept_OverwritesAnEditMadeSince_LikeTheBulkEditUndo()
    {
        await ApplyAsync("Beach", null, ["sea"]);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);
        await bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], [new MetadataEdit.SetField(Title, FieldValue.FromText("Mine"))]), Token);

        await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        var title = (await bed.GetAsync()).GetEffectiveValue(Title);
        Assert.Equal(("Beach", MetadataSource.AI), (title?.Value.Text, title?.Source));
        await AssertReviewAsync(null);
    }

    [Fact]
    public async Task UndoAccept_OfAnItemRemovedSince_DoesNotReturnIt()
    {
        var other = await bed.AddItemAsync(2);
        await ApplyAsync("Beach", null, ["sea"]);
        await ApplyAsync("Dog", null, ["dog"], other);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id, other.Id], ReviewAction.Accept), Token);
        await bed.Open.Items.DeleteAsync(other.Id, Token);

        var result = await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        Assert.Equal([bed.Item.Id], result.ItemIds);
    }

    [Fact]
    public async Task UndoWithNothingToUndo_DoesNothing()
    {
        var result = await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        Assert.Equal((null, 0), (result.Action, result.ItemIds.Count));
    }

    [Fact]
    public async Task BulkAccept_IsOneUndoEntry_AndUndoPutsBackEveryItem()
    {
        var other = await bed.AddItemAsync(2);
        await ApplyAsync("Beach", null, ["sea"]);
        await ApplyAsync("Dog", null, ["dog"], other);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id, other.Id], ReviewAction.Accept), Token);
        var stack = bed.Services.GetRequiredService<ReviewUndoStack>();
        Assert.Equal((1, 2), (stack.Count, stack.Last!.ItemIds.Count));

        await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        await AssertReviewAsync(null);
        await AssertReviewAsync(null, other);
        Assert.All((await bed.GetAsync(other)).GetEffectiveTags(), tag => Assert.Equal(MetadataSource.AI, tag.Source));
    }

    [Fact]
    public async Task ReviewActions_AndTheirUndo_AreWrittenToTheActivityLogUnderReview()
    {
        var other = await bed.AddItemAsync(2);
        await ApplyAsync("Beach", null, ["sea"]);
        await ApplyAsync("Dog", null, ["dog"], other);

        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id, other.Id], ReviewAction.Accept), Token);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Reject), Token);
        await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        // As a set: the three events can be written in one millisecond, and their IDs then sort at random (D750).
        var events = await bed.Open.Activity.GetPageAsync(new ActivityFilter([ActivityEventType.Review]), 0, 10, Token);
        Assert.Equal(3, events.Count);
        HashSet<(string, long, bool)> expected = [(ActivityCounts.Accepted, 2L, false), (ActivityCounts.Rejected, 1L, true), (ActivityCounts.Restored, 1L, true)];
        Assert.Equal(
            expected,
            events.Select(activity => (
                activity.Counts.Single().Key,
                activity.Counts.Single().Value,
                activity.ItemId == bed.Item.Id)).ToHashSet());
    }

    [Fact]
    public async Task OpeningAnotherLibrary_EmptiesTheUndoStack()
    {
        await ApplyAsync("Beach", null, ["sea"]);
        await bed.Sender.Send(new ReviewItemsCommand([bed.Item.Id], ReviewAction.Accept), Token);
        var stack = bed.Services.GetRequiredService<ReviewUndoStack>();
        Assert.Equal(1, stack.Count);

        await ((TestSession)bed.Session).SetCurrentAsync(bed.Open);

        Assert.Equal(0, stack.Count);
    }
}

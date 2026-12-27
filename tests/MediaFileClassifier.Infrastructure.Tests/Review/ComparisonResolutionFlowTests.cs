#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using System.Reflection;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Tests.Metadata;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Review.CompareRuns;
using MediaFileClassifier.UseCases.Review.GetSuggestionQueue;
using MediaFileClassifier.UseCases.Review.ResolveSuggestions;

namespace MediaFileClassifier.Infrastructure.Tests.Review;

/// <summary>
/// Tests for the per-field resolutions of the re-analysis comparison (E08-S06-T02) against a real library: each
/// resolution, applied through <see cref="EditMetadataCommand"/>, is reflected in the item's provenance after a reload.
/// </summary>
public sealed class ComparisonResolutionFlowTests : IAsyncLifetime
{
    private static readonly DescriptiveField Title = DescriptiveField.Title;

    private MetadataTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await MetadataTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Query_ReturnsTheComparison_WithModelNames()
    {
        await bed.ApplyRunAsync("Beach", ["sea"]);
        var second = await bed.ApplyRunAsync("Beach day", ["dog"]);

        var view = await bed.Sender.Send(new GetRunComparisonQuery(bed.Item.Id), Token);

        Assert.NotNull(view);
        Assert.Equal(second.Id, view.Comparison.Runs[0].NewRun.Id);
        Assert.Equal(bed.Library.Model.ModelName, view.ModelName(second));
        Assert.True(Assert.Single(view.Comparison.Fields).IsChanged);
        Assert.Equal(2, view.Comparison.Tags.Count);
    }

    [Fact]
    public async Task Query_WithoutAnyRun_ReturnsNull()
    {
        Assert.Null(await bed.Sender.Send(new GetRunComparisonQuery(bed.Item.Id), Token));
    }

    [Fact]
    public async Task AcceptNew_OnAnUntouchedField_IsAcceptedFromTheNewRun()
    {
        await bed.ApplyRunAsync("Beach", []);
        var second = await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.AcceptNew)], []);

        AssertAccepted(await EffectiveTitleAsync(), "Beach day", second);
    }

    [Fact]
    public async Task AcceptNew_OnAnEditedFieldWithASuggestion_ReplacesIt_AndClearsTheSuggestion()
    {
        await bed.ApplyRunAsync("Beach", []);
        await EditAsync(new MetadataEdit.SetField(Title, FieldValue.FromText("Sunny day")));
        var second = await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.AcceptNew)], []);

        var title = await EffectiveTitleAsync();
        AssertAccepted(title, "Beach day", second);
        Assert.Null(title.SuggestionRunId);
    }

    [Fact]
    public async Task KeepCurrent_KeepsTheEditedValue_AndDismissesTheSuggestion()
    {
        await bed.ApplyRunAsync("Beach", []);
        await EditAsync(new MetadataEdit.SetField(Title, FieldValue.FromText("Sunny day")));
        await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.KeepCurrent)], []);

        var title = await EffectiveTitleAsync();
        Assert.Equal(("Sunny day", UserValueOrigin.Edited, null), (title.Value.Text, title.Origin, title.SuggestionRunId));
        Assert.False((await bed.GetAsync()).HasNewAiSuggestions);
    }

    [Fact]
    public async Task RestorePrevious_OnAnUntouchedField_IsAcceptedFromThePreviousRun_AndSurvivesReanalysis()
    {
        var first = await bed.ApplyRunAsync("Beach", []);
        await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.RestorePrevious)], []);

        AssertAccepted(await EffectiveTitleAsync(), "Beach", first);
        await bed.ApplyRunAsync("Beach at noon", []);
        Assert.Equal("Beach", (await EffectiveTitleAsync()).Value.Text);
    }

    [Fact]
    public async Task RestorePrevious_OnAnEditedField_ReplacesTheEditedValue()
    {
        var first = await bed.ApplyRunAsync("Beach", []);
        await EditAsync(new MetadataEdit.SetField(Title, FieldValue.FromText("Sunny day")));
        await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.RestorePrevious)], []);

        var title = await EffectiveTitleAsync();
        AssertAccepted(title, "Beach", first);
        Assert.Null(title.SuggestionRunId);
    }

    [Fact]
    public async Task UndecidedRows_KeepTheirSuggestions()
    {
        await bed.ApplyRunAsync("Beach", ["sea"], description: "Two people");
        await EditAsync(new MetadataEdit.SetField(Title, FieldValue.FromText("Sunny day")));
        await bed.ApplyRunAsync("Beach day", ["sea"], description: "Two people and a dog");

        await ResolveAsync([new FieldChoice(DescriptiveField.Description, FieldResolution.AcceptNew)], []);

        Assert.NotNull((await bed.GetAsync()).GetUserValue(Title)?.SuggestionRunId);
    }

    [Fact]
    public async Task AddedTag_Accept_IsAcceptedFromTheNewRun()
    {
        await bed.ApplyRunAsync("Beach", ["beach"]);
        var second = await bed.ApplyRunAsync("Beach", ["beach", "dog"]);

        await ResolveAsync([], [new TagChoice(TagName.From("dog"), true)]);

        var dog = await EffectiveTagAsync("dog");
        Assert.Equal((MetadataSource.User, UserValueOrigin.Accepted, second.Id), (dog?.Source, dog?.Origin, dog?.RunId));
        Assert.Empty((await bed.GetAsync()).TagSuggestions);
    }

    [Fact]
    public async Task AddedTag_Dismiss_RejectsIt_WithATombstoneFromTheNewRun()
    {
        await bed.ApplyRunAsync("Beach", ["beach"]);
        var second = await bed.ApplyRunAsync("Beach", ["beach", "dog"]);

        await ResolveAsync([], [new TagChoice(TagName.From("dog"), false)]);

        var metadata = await bed.GetAsync();
        Assert.Null(await EffectiveTagAsync("dog"));
        Assert.Equal(second.Id, Assert.Single(metadata.Rejections).RejectedFrom?.RunId);
        Assert.Empty(metadata.TagSuggestions);
    }

    [Fact]
    public async Task RemovedTag_Dismiss_KeepsItAsAcceptedFromThePreviousRun()
    {
        var first = await bed.ApplyRunAsync("Beach", ["beach", "sea"]);
        await bed.ApplyRunAsync("Beach", ["beach"]);

        await ResolveAsync([], [new TagChoice(TagName.From("sea"), false)]);

        var sea = await EffectiveTagAsync("sea");
        Assert.Equal((MetadataSource.User, UserValueOrigin.Accepted, first.Id), (sea?.Source, sea?.Origin, sea?.RunId));
    }

    [Fact]
    public async Task RemovedTag_AcceptOnAnUntouchedTag_RejectsIt_SoTheChipIsSettled()
    {
        await bed.ApplyRunAsync("Beach", ["beach", "sea"]);
        await bed.ApplyRunAsync("Beach", ["beach"]);

        var result = await ResolveAsync([], [new TagChoice(TagName.From("sea"), true)]);

        Assert.Single(result.ChangedItemIds);
        Assert.Null(await EffectiveTagAsync("sea"));
        Assert.Contains((await bed.GetAsync()).Rejections, rejection => rejection.Tag.Value == "sea");
        Assert.Empty((await bed.GetAsync()).CompareRuns()!.Tags);
    }

    [Fact]
    public async Task StagedRun_ChangesNothingUntilApproved_ThenEveryChoiceLeavesProvenance()
    {
        var current = await bed.ApplyRunAsync("Beach", ["sea"]);
        var staged = await StageAsync("Beach day", ["dog"]);
        Assert.Equal("Beach", (await EffectiveTitleAsync()).Value.Text);
        Assert.Null(await EffectiveTagAsync("dog"));
        Assert.True(staged.IsStaged);

        var comparison = (await bed.Sender.Send(new GetRunComparisonQuery(bed.Item.Id), Token))!.Comparison;
        Assert.True(comparison.IsStaged);
        Assert.False(ComparisonChoices.IsComplete(comparison, [new FieldChoice(Title, FieldResolution.AcceptNew)], []));
        await bed.Sender.Send(
            new EditMetadataCommand(
                [bed.Item.Id],
                ComparisonChoices.ToEdits(comparison, [new FieldChoice(Title, FieldResolution.AcceptNew)], [new TagChoice(TagName.From("dog"), true), new TagChoice(TagName.From("sea"), false)], 1)),
            Token);

        var metadata = await bed.GetAsync();
        Assert.Equal(staged.Id, metadata.GetActiveRun("describe")!.Id);
        Assert.Equal("Beach day", metadata.GetEffectiveValue(Title)!.Value.Text);
        Assert.NotNull(await EffectiveTagAsync("dog"));
        var sea = await EffectiveTagAsync("sea");
        Assert.Equal((MetadataSource.User, UserValueOrigin.Accepted, current.Id), (sea?.Source, sea?.Origin, sea?.RunId));
        Assert.False(metadata.HasStagedRun);
    }

    [Fact]
    public async Task StagedRun_AllKept_IsDiscarded()
    {
        await bed.ApplyRunAsync("Beach", []);
        var staged = await StageAsync("Beach day", []);
        var comparison = (await bed.GetAsync()).CompareRuns()!;

        await bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], ComparisonChoices.ToEdits(comparison, [new FieldChoice(Title, FieldResolution.KeepCurrent)], [], 1)), Token);

        var metadata = await bed.GetAsync();
        Assert.DoesNotContain(metadata.Runs, run => run.Id == staged.Id);
        Assert.Equal("Beach", metadata.GetEffectiveValue(Title)!.Value.Text);
        Assert.Null(metadata.GetUserValue(Title));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovedTag_TheUserAccepted_FollowsOrDismissesTheSuggestion(bool accept)
    {
        await bed.ApplyRunAsync("Beach", ["sea"]);
        await EditAsync(new MetadataEdit.ConfirmTag(TagName.From("sea")));
        await bed.ApplyRunAsync("Beach", []);

        await ResolveAsync([], [new TagChoice(TagName.From("sea"), accept)]);

        var metadata = await bed.GetAsync();
        Assert.Equal(!accept, metadata.GetEffectiveTags().Any(tag => tag.Tag.Value == "sea"));
        Assert.Empty(metadata.TagSuggestions);
    }

    [Fact]
    public async Task Resolution_OfAPrunedRun_ChangesNothing()
    {
        var first = await bed.ApplyRunAsync("Beach", []);
        await bed.ApplyRunAsync("Beach day", []);
        var stale = (await bed.GetAsync()).CompareRuns()!;
        await bed.ApplyRunAsync("Beach at noon", []);

        var result = await bed.Sender.Send(
            new EditMetadataCommand([bed.Item.Id], ComparisonChoices.ToEdits(stale, [new FieldChoice(Title, FieldResolution.RestorePrevious)], [])),
            Token);

        Assert.Empty(result.ChangedItemIds);
        Assert.DoesNotContain((await bed.GetAsync()).Runs, run => run.Id == first.Id);
    }

    [Fact]
    public async Task RemovedTag_AcceptOnATagTheFileStillGives_LeavesNoTombstone()
    {
        await bed.Open.Metadata.UpdateAsync(bed.Item.Id, metadata => metadata.SetTechnicalTags([TagName.From("sea")], TagRuleSet.Empty, bed.Library.Clock.Tick()), Token);
        await bed.ApplyRunAsync("Beach", ["beach", "sea"]);
        await bed.ApplyRunAsync("Beach", ["beach"]);

        await ResolveAsync([], [new TagChoice(TagName.From("sea"), true)]);

        Assert.Empty((await bed.GetAsync()).Rejections);
        Assert.Equal(MetadataSource.Technical, (await EffectiveTagAsync("sea"))?.Source);
    }

    [Fact]
    public async Task StagedRuns_OneWithNothingToDecide_IsApprovedWithTheOthers()
    {
        await bed.ApplyRunAsync("Beach", []);
        await ApplyOcrRunAsync("EXIT");
        var describer = await StageAsync("Beach day", []);
        var ocr = await StageAsync("EXIT", [], AnalyzerKeys.Ocr, DescriptiveField.OcrText);
        var comparison = (await bed.GetAsync()).CompareRuns()!;
        Assert.Equal(2, comparison.Runs.Count);

        await bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], ComparisonChoices.ToEdits(comparison, [new FieldChoice(Title, FieldResolution.AcceptNew)], [], 1)), Token);

        var metadata = await bed.GetAsync();
        Assert.False(metadata.HasStagedRun);
        Assert.Equal(describer.Id, metadata.GetActiveRun("describe")!.Id);
        Assert.Equal(ocr.Id, metadata.GetActiveRun(AnalyzerKeys.Ocr)!.Id);
    }

    [Fact]
    public void ToEdits_DismissOnAnAddedTagTheUserOwns_DismissesTheSuggestion_AndKeepsTheTag()
    {
        var run = AnalysisRun.Start(bed.Item.Id, "describe", bed.Library.Model, null, DateTimeOffset.UnixEpoch);
        var pair = new RunPair("describe", run, run);
        var dog = TagName.From("dog");
        var comparison = new RunComparison([pair], [], [new TagComparison(dog, TagChange.Added, pair, UserValueOrigin.Accepted, TagSuggestionKind.Added)], []);

        var edit = Assert.Single(ComparisonChoices.ToEdits(comparison, [], [new TagChoice(dog, false)]));

        Assert.Equal(new MetadataEdit.DismissTagSuggestion(dog), edit);
    }

    [Fact]
    public async Task BulkApproval_FailingPartWay_RethrowsTheCause_EvenWhenSendingItemsBackToReviewFails()
    {
        await bed.ApplyRunAsync("Beach", []);
        await StageAsync("Beach day", []);
        var library = ForwardingProxy<IOpenLibrary>.Wrap(bed.Open, "Items", ForwardingProxy<IMediaItemRepository>.Wrap(bed.Open.Items, "SetReviewAsync", null));
        var handler = new ResolveSuggestionsCommandHandler(new FixedSession(library), new FailingAfterSend(bed.Sender), TimeProvider.System);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(new ResolveSuggestionsCommand([bed.Item.Id], SuggestionBulkAction.ApproveStaged), Token));

        Assert.Equal("The edit stopped part-way.", thrown.Message);
        Assert.False((await bed.GetAsync()).HasStagedRun);
    }

    [Fact]
    public async Task BulkApproval_StoppedBecauseTheLibraryCloses_SendsItsItemsBackToReviewFirst()
    {
        await bed.ApplyRunAsync("Beach", []);
        await StageAsync("Beach day", []);
        var work = new LibraryWorkRegistry();
        var handler = new ResolveSuggestionsCommandHandler(new FixedSession(bed.Open), new FailingAfterSend(bed.Sender), TimeProvider.System, work: work);
        var action = handler.Handle(new ResolveSuggestionsCommand([bed.Item.Id], SuggestionBulkAction.ApproveStaged), Token);
        Assert.True(action.IsCompleted || work.GetRunning(bed.Open).SequenceEqual([LibraryWorkKind.BulkAction]));

        using var stopped = await work.StopAsync(bed.Open);

        // The action has ended completely, so nothing of it writes to the library any more.
        Assert.Empty(work.GetRunning(bed.Open));
        await Assert.ThrowsAnyAsync<Exception>(() => action);
    }

    [Fact]
    public void ToEdits_ResolutionTheRowDoesNotOffer_Throws()
    {
        var metadata = new ItemMetadata(bed.Item.Id);
        var run = AnalysisRun.Start(bed.Item.Id, "describe", bed.Library.Model, null, DateTimeOffset.UnixEpoch);
        run.Complete(DateTimeOffset.UnixEpoch);
        metadata.ApplyRun(run, [AiFieldValue.For(run, Title, FieldValue.FromText("Beach"), null, DateTimeOffset.UnixEpoch)], [], 1);

        Assert.Throws<ArgumentException>(() =>
            ComparisonChoices.ToEdits(metadata.CompareRuns()!, [new FieldChoice(Title, FieldResolution.KeepCurrent)], []));
    }

    [Theory]
    [InlineData(SuggestionBulkAction.ApproveStaged, "Beach day", ReviewStatus.Unreviewed)]
    [InlineData(SuggestionBulkAction.DiscardStaged, "Beach", ReviewStatus.Reviewed)]
    public async Task BulkStagedAction_AppliesOrDiscards_AndApprovingSendsAChangedReviewedItemBackToReview(
        SuggestionBulkAction action,
        string title,
        ReviewStatus review)
    {
        await bed.ApplyRunAsync("Beach", []);
        await StageAsync("Beach day", []);
        await bed.Open.Items.SetReviewAsync([bed.Item.Id], ReviewOutcome.Accepted, bed.Library.Clock.Tick(), Token);

        var result = await bed.Sender.Send(new ResolveSuggestionsCommand([bed.Item.Id], action), Token);

        Assert.Equal([bed.Item.Id], result.ChangedItemIds);
        var metadata = await bed.GetAsync();
        Assert.False(metadata.HasStagedRun);
        Assert.Equal(title, metadata.GetEffectiveValue(Title)!.Value.Text);
        Assert.Equal(review, (await bed.Open.Items.GetAsync(bed.Item.Id, Token))!.ReviewStatus);
    }

    [Fact]
    public async Task SuggestionQueue_ListsTheStagedItem_AndIsEmptyOnceItIsApproved()
    {
        // The queue holds indexed items only.
        var item = (await bed.Open.Items.GetAsync(bed.Item.Id, Token))!;
        item.ChangeStatus(MediaItemStatus.Pending, bed.Library.Clock.Tick());
        item.ChangeStatus(MediaItemStatus.Indexed, bed.Library.Clock.Tick());
        await bed.Open.Items.UpdateAsync(item, Token);
        await bed.ApplyRunAsync("Beach", []);
        await StageAsync("Beach day", []);

        var queue = await bed.Sender.Send(new GetSuggestionQueueQuery(), Token);
        Assert.Equal([bed.Item.Id], queue.Items);
        Assert.Equal([bed.Item.Id], queue.StagedItems);

        await bed.Sender.Send(new ResolveSuggestionsCommand(queue.StagedItems, SuggestionBulkAction.ApproveStaged), Token);

        var after = await bed.Sender.Send(new GetSuggestionQueueQuery(), Token);
        Assert.Empty(after.Items);
        Assert.Empty(after.StagedItems);
    }

    private async Task<AnalysisRun> StageAsync(string title, IReadOnlyList<string> tags, string analyzer = "describe", DescriptiveField? field = null)
    {
        var run = AnalysisRun.Start(bed.Item.Id, analyzer, bed.Library.Model, "p1", bed.Library.Clock.Tick());
        run.Complete(bed.Library.Clock.Tick());
        var now = bed.Library.Clock.GetUtcNow();
        var state = AnalyzerState.Done(bed.Item.Id, analyzer, run.Id, now);
        await bed.Open.AnalyzerStates.StageRunAsync(
            run,
            [AiFieldValue.For(run, field ?? Title, FieldValue.FromText(title), 0.9, now)],
            [.. tags.Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.8, now))],
            state,
            Token);
        return (await bed.GetAsync()).Runs.Single(stored => stored.Id == run.Id);
    }

    private async Task ApplyOcrRunAsync(string text)
    {
        var run = AnalysisRun.Start(bed.Item.Id, AnalyzerKeys.Ocr, bed.Library.Model, "p1", bed.Library.Clock.Tick());
        run.Complete(bed.Library.Clock.Tick());
        var now = bed.Library.Clock.GetUtcNow();
        await bed.Open.Metadata.UpdateAsync(
            bed.Item.Id,
            metadata => metadata.ApplyRun(run, [AiFieldValue.For(run, DescriptiveField.OcrText, FieldValue.FromText(text), 0.9, now)], [], 1),
            Token);
    }

    private static void AssertAccepted(ResolvedField field, string text, AnalysisRun run) =>
        Assert.Equal(
            (text, MetadataSource.User, (UserValueOrigin?)UserValueOrigin.Accepted, (Domain.Identity.Id<AnalysisRun>?)run.Id),
            (field.Value.Text, field.Source, field.Origin, field.RunId));

    private async Task<EditMetadataResult> ResolveAsync(FieldChoice[] fields, TagChoice[] tags)
    {
        var comparison = (await bed.Sender.Send(new GetRunComparisonQuery(bed.Item.Id), Token))!.Comparison;
        return await bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], ComparisonChoices.ToEdits(comparison, fields, tags)), Token);
    }

    private Task<EditMetadataResult> EditAsync(MetadataEdit edit) =>
        bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], [edit]), Token);

    private async Task<ResolvedField> EffectiveTitleAsync() => (await bed.GetAsync()).GetEffectiveValue(Title)!;

    private async Task<ResolvedTag?> EffectiveTagAsync(string tag) =>
        (await bed.GetAsync()).GetEffectiveTags().FirstOrDefault(resolved => resolved.Tag.Value == tag);

    /// <summary>
    /// Forwards every call to a target, except one member: a property returns a replacement, a method throws.
    /// </summary>
    /// <typeparam name="T">The interface.</typeparam>
    public class ForwardingProxy<T> : DispatchProxy
        where T : class
    {
        private T target = null!;
        private string member = string.Empty;
        private object? replacement;

        public static T Wrap(T target, string member, object? replacement)
        {
            var proxy = Create<T, ForwardingProxy<T>>();
            var forwarding = (ForwardingProxy<T>)(object)proxy;
            (forwarding.target, forwarding.member, forwarding.replacement) = (target, member, replacement);
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == "get_" + member)
            {
                return replacement;
            }

            if (targetMethod.Name == member)
            {
                throw new IOException("The library is busy.");
            }

            try
            {
                return targetMethod.Invoke(target, args);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                throw exception.InnerException;
            }
        }
    }

    private sealed class FixedSession(IOpenLibrary library) : ILibrarySession
    {
        public event EventHandler? CurrentChanged
        {
            add { }
            remove { }
        }

        public IOpenLibrary? Current => library;

        public Task SetCurrentAsync(IOpenLibrary? library) => Task.CompletedTask;
    }

    // Writes the edit, then fails as a stopped or failed bulk action does after some batches were written.
    private sealed class FailingAfterSend(MediatR.ISender inner) : MediaFileClassifier.Testing.UseCases.FakeSender
    {
        public override async Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            await inner.Send(request, cancellationToken);
            throw new InvalidOperationException("The edit stopped part-way.");
        }
    }
}

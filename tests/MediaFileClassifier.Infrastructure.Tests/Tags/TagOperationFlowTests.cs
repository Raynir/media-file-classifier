using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.Tests.LibraryPackages;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Tags.ChangeTagRules;
using MediaFileClassifier.UseCases.Tags.GetTagOperations;
using MediaFileClassifier.UseCases.Tags.GetTagUsage;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediaFileClassifier.UseCases.Tags.ResumeTagOperation;
using MediaFileClassifier.UseCases.Tags.StartTagOperation;
using MediaFileClassifier.UseCases.Tags.StopTagOperation;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.Tests.Tags;

/// <summary>
/// Tests for renaming, merging and deleting tags in the whole library (E07-S05-T02): commands, queue, job, rules, history
/// and undo on a real library.
/// </summary>
[Collection(PackageResolveLockCollection.Name)] // A held import lock refuses tag operations.
public sealed class TagOperationFlowTests : IAsyncLifetime
{
    private TagOperationBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await TagOperationBed.CreateAsync();

    public async ValueTask DisposeAsync() => await bed.DisposeAsync();

    [Fact]
    public async Task Merge_ChangesEveryItem_AndNewAnalysesFollow()
    {
        var puppy = await bed.AddAsync("puppy", "grass");
        var both = await bed.AddAsync("puppy", "dog");
        var user = await bed.AddAsync();
        await bed.ChangeAsync(user, metadata => metadata.AddTag(TagName.From("Puppy"), bed.Library.Clock.Tick()));
        var other = await bed.AddAsync("cat");

        var done = await bed.UntilAsync(await MergeAsync("dog", "puppy"), TagOperationState.Completed);
        await bed.UntilJobEndsAsync(done, ProcessingJobState.Completed);

        Assert.Equal((MetadataOperationKind.TagMerge, 3, 3), (done.Kind, done.TotalItems, done.ChangedItems));
        Assert.Equal(["dog grass", "dog", "dog", "cat"], [await bed.TagsAsync(puppy), await bed.TagsAsync(both), await bed.TagsAsync(user), await bed.TagsAsync(other)]);
        Assert.Equal(MetadataSource.User, Assert.Single((await bed.Open.Metadata.GetAsync(user.Id, Token)).GetEffectiveTags()).Source);
        Assert.Equal((0, 3), (await bed.FindAsync("puppy"), await bed.FindAsync("dog")));
        Assert.Equal(3, bed.PublishedItems());

        await bed.AnalyzeAsync(other, "puppy", "cat");
        Assert.Equal("cat dog", await bed.TagsAsync(other));

        var logged = await bed.Open.MetadataHistory.GetOperationAsync(done.OperationId, Token);
        Assert.Equal((MetadataOperationKind.TagMerge, 3), (logged!.Kind, logged.ItemCount));
        var activity = Assert.Single(await bed.ActivityAsync());
        Assert.Equal(("puppy → dog", 3L), (activity.Subject, activity.Counts[ActivityCounts.Items]));
    }

    [Fact]
    public async Task Undo_PutsTheItemsAndRulesBack_ExceptWhereATagWasChangedSince()
    {
        var item = await bed.AddAsync("puppy", "dog");
        var changed = await bed.AddAsync("puppy");
        var merged = await bed.UntilAsync(await MergeAsync("dog", "puppy"), TagOperationState.Completed);
        await bed.ChangeAsync(changed, metadata => metadata.RejectTag(TagName.From("dog"), bed.Library.Clock.Tick()));

        Assert.Equal((1, 1), Items(await bed.Sender.Send(new PreviewTagUndoQuery(merged.OperationId), Token)));
        var undone = await bed.UntilAsync(await bed.Sender.Send(new UndoTagOperationCommand(merged.OperationId), Token), TagOperationState.Undone);

        Assert.Equal((1, 1), (undone.RestoredItems, undone.SkippedItems));
        Assert.Equal(("dog puppy", string.Empty), (await bed.TagsAsync(item), await bed.TagsAsync(changed)));
        Assert.Empty((await RulesAsync()).Rules);
        await bed.AnalyzeAsync(changed, "puppy");
        Assert.Equal("puppy", await bed.TagsAsync(changed));
        await bed.UntilJobEndsAsync(undone, ProcessingJobState.Completed);
        Assert.Equal([1L, 2L], (await bed.ActivityAsync()).Select(activity => activity.Count(ActivityCounts.Items) + activity.Count(ActivityCounts.Restored)));
        Assert.Equal(TagOperationOutcome.Unavailable, (await bed.Sender.Send(new UndoTagOperationCommand(merged.OperationId), Token)).Outcome);
    }

    [Fact]
    public async Task Rename_ToANewName_OrOnlyAnotherSpelling_IsARename()
    {
        var item = await bed.AddAsync("puppy");

        var first = await bed.UntilAsync(await MergeAsync("  Dog ", "puppy"), TagOperationState.Completed);
        Assert.Equal("Dog", await bed.TagsAsync(item));
        var second = await bed.UntilAsync(await MergeAsync("dog", "Dog"), TagOperationState.Completed);
        Assert.Equal("dog", await bed.TagsAsync(item));

        Assert.Equal((MetadataOperationKind.TagRename, MetadataOperationKind.TagRename), (first.Kind, second.Kind));
        await bed.AnalyzeAsync(item, "puppy");
        Assert.Equal("dog", await bed.TagsAsync(item));
    }

    [Fact]
    public async Task Merge_WhereTheItemRejectedTheTag_LeavesItAlone_AndCountsOnlyShownItems()
    {
        await bed.AddAsync("puppy");
        var rejected = await bed.AddAsync("puppy");
        await bed.ChangeAsync(rejected, metadata => metadata.RejectTag(TagName.From("puppy"), bed.Library.Clock.Tick()));
        var excluded = await bed.AddAsync("puppy");
        excluded.ChangeStatus(MediaItemStatus.Excluded, bed.Library.Clock.Tick());
        await bed.Open.Items.UpdateAsync(excluded, Token);

        var done = await bed.UntilAsync(await MergeAsync("dog", "puppy"), TagOperationState.Completed);

        Assert.Equal((1, 1), (done.TotalItems, done.ChangedItems));
        Assert.Equal((string.Empty, "dog"), (await bed.TagsAsync(rejected), await bed.TagsAsync(excluded)));
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "blurry")]
    public async Task Delete_RemovesTheTagEverywhere_AndABlockKeepsItOut(bool block, string afterAnalysis)
    {
        var item = await bed.AddAsync("blurry", "dog");

        await bed.UntilAsync(await bed.Sender.Send(new DeleteTagsCommand([TagName.From("blurry")], block), Token), TagOperationState.Completed);

        Assert.Equal("dog", await bed.TagsAsync(item));
        await bed.AnalyzeAsync(item, "blurry");
        Assert.Equal(afterAnalysis, await bed.TagsAsync(item));
        await bed.ChangeAsync(item, metadata => metadata.AddTag(TagName.From("blurry"), bed.Library.Clock.Tick()));
        Assert.Equal("blurry", await bed.TagsAsync(item));
    }

    [Fact]
    public async Task Stop_KeepsWhatIsDoneAndDropsTheRules_AndContinueFinishes()
    {
        var items = await AddPuppiesAsync(130);
        bed.OnceWritten(progress => bed.Sender.Send(new StopTagOperationCommand(progress.OperationId), Token));

        var asked = await MergeAsync("dog", "puppy");
        var stopped = await bed.UntilAsync(asked, TagOperationState.Stopped);

        Assert.Equal((130, 100), (stopped.TotalItems, stopped.ChangedItems));
        Assert.Equal((100, 30), (await bed.FindAsync("dog"), await bed.FindAsync("puppy")));
        Assert.Empty((await RulesAsync()).Rules);
        await bed.UntilJobEndsAsync(stopped, ProcessingJobState.Completed);
        Assert.Empty(await bed.ActivityAsync());

        var done = await bed.UntilAsync(await bed.Sender.Send(new ContinueTagOperationCommand(stopped.OperationId), Token), TagOperationState.Completed);

        Assert.Equal((130, 130), (done.TotalItems, done.ChangedItems));
        Assert.Equal((130, 0), (await bed.FindAsync("dog"), await bed.FindAsync("puppy")));
        Assert.NotNull((await RulesAsync()).Find(TagName.From("puppy")));
        await bed.UntilJobEndsAsync(done, ProcessingJobState.Completed);
        Assert.Equal(130L, Assert.Single(await bed.ActivityAsync()).Counts[ActivityCounts.Items]);

        // One operation in the history, so one undo takes both parts back.
        var undone = await bed.UntilAsync(await bed.Sender.Send(new UndoTagOperationCommand(done.OperationId), Token), TagOperationState.Undone);
        Assert.Equal(130, undone.RestoredItems);
        Assert.Equal("puppy", await bed.TagsAsync(items[^1]));
    }

    [Fact]
    public async Task Stop_DuringTheUndo_CanBeUndoneToTheEnd()
    {
        await AddPuppiesAsync(130);
        var merged = await bed.UntilAsync(await MergeAsync("dog", "puppy"), TagOperationState.Completed);
        await bed.UntilJobEndsAsync(merged, ProcessingJobState.Completed);
        bed.OnceWritten(progress => bed.Sender.Send(new StopTagOperationCommand(progress.OperationId), Token));

        var stopped = await bed.UntilAsync(await bed.Sender.Send(new UndoTagOperationCommand(merged.OperationId), Token), TagOperationState.UndoStopped);

        Assert.InRange(await bed.FindAsync("puppy"), 1, 129);
        Assert.Equal(TagOperationOutcome.Unavailable, (await bed.Sender.Send(new ContinueTagOperationCommand(stopped.OperationId), Token)).Outcome);
        var undone = await bed.UntilAsync(await bed.Sender.Send(new UndoTagOperationCommand(merged.OperationId), Token), TagOperationState.Undone);
        Assert.Equal((130, 0), (undone.RestoredItems, await bed.FindAsync("dog")));
    }

    [Fact]
    public async Task PauseAndRestart_GoOnWhereTheyLeft_WithTheRulesActive()
    {
        await AddPuppiesAsync(130);
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bed.OnceWritten(async progress =>
        {
            await bed.InterruptAsync(progress.OperationId);
            paused.SetResult();
        });
        var asked = await MergeAsync("dog", "puppy");
        await paused.Task.WaitAsync(Token);
        await TestWait.UntilAsync(() => bed.Queue.Progress is null, () => "the paused job to end its work");

        var open = await bed.Open.TagOperations.FindAsync(asked.OperationId!.Value, Token);
        Assert.Equal(TagOperationState.Running, open!.State);
        Assert.Equal(100, await bed.FindAsync("dog"));
        Assert.NotNull((await RulesAsync()).Find(TagName.From("puppy")));
        await bed.RestartAsync();
        await bed.Scheduler.ResumeJobAsync(open.JobId!.Value, Token);

        var done = await bed.UntilAsync(asked, TagOperationState.Completed);
        Assert.Equal((130, 130), (done.TotalItems, done.ChangedItems));
        Assert.Equal(0, await bed.FindAsync("puppy"));
        Assert.Equal(130, (await bed.Open.MetadataHistory.GetOperationAsync(done.OperationId, Token))!.ItemCount);
    }

    [Fact]
    public async Task Stop_OfAPausedOperation_StartsTheNextOne()
    {
        await AddPuppiesAsync(130);
        await bed.AddAsync("kitten");
        var paused = new TaskCompletionSource<TagOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        bed.OnceWritten(async progress =>
        {
            var next = await MergeAsync("cat", "kitten");
            await bed.InterruptAsync(progress.OperationId);
            paused.SetResult(next);
        });
        var asked = await MergeAsync("dog", "puppy");
        var next = await paused.Task.WaitAsync(Token);
        await TestWait.UntilAsync(() => bed.Queue.Progress is null, () => "the paused job to end its work");

        Assert.True(await bed.Sender.Send(new StopTagOperationCommand(asked.OperationId!.Value), Token));

        var stopped = await bed.UntilAsync(asked, TagOperationState.Stopped);
        Assert.Equal(100, stopped.ChangedItems);
        await bed.UntilAsync(next, TagOperationState.Completed);
    }

    [Fact]
    public async Task CancellingTheJob_StopsTheOperation_AndTheNextOneRuns()
    {
        await AddPuppiesAsync(130);
        await bed.AddAsync("kitten");
        TagOperationResult? next = null;
        bed.OnceWritten(async progress =>
        {
            next = await MergeAsync("cat", "kitten");
            var running = await bed.Open.TagOperations.FindAsync(progress.OperationId, Token);
            await bed.Scheduler.CancelJobAsync(running!.JobId!.Value, Token);
        });

        var asked = await MergeAsync("dog", "puppy");
        var stopped = await bed.UntilAsync(asked, TagOperationState.Stopped);
        await bed.UntilAsync(next!, TagOperationState.Completed);

        Assert.InRange(stopped.ChangedItems, 100, 130);
        Assert.Null((await RulesAsync()).Find(TagName.From("puppy")));
        Assert.Equal(1, await bed.FindAsync("cat"));
    }

    [Fact]
    public async Task Failure_DropsTheRules_AndTryAgainFinishes()
    {
        var item = await bed.AddAsync("puppy");
        await ExecuteAsync("CREATE TRIGGER no_dogs BEFORE INSERT ON tag_assignment WHEN NEW.tag = 'dog' BEGIN SELECT RAISE(ABORT, 'no dogs'); END");
        await ExecuteAsync("CREATE TRIGGER no_dogs_either BEFORE UPDATE ON tag_assignment WHEN NEW.tag = 'dog' BEGIN SELECT RAISE(ABORT, 'no dogs'); END");

        var failed = await bed.UntilAsync(await MergeAsync("dog", "puppy"), TagOperationState.Failed);

        await bed.UntilJobEndsAsync(failed, ProcessingJobState.Failed);
        Assert.Equal("puppy", await bed.TagsAsync(item));
        Assert.Empty((await RulesAsync()).Rules);
        Assert.Equal(ActivitySeverity.Error, Assert.Single(await bed.ActivityAsync()).Severity);

        await ExecuteAsync("DROP TRIGGER no_dogs; DROP TRIGGER no_dogs_either");
        await bed.UntilAsync(await bed.Sender.Send(new ContinueTagOperationCommand(failed.OperationId), Token), TagOperationState.Completed);
        Assert.Equal("dog", await bed.TagsAsync(item));
    }

    [Fact]
    public async Task Operations_RunOneAfterAnother_SoALaterOneSeesTheEarlier()
    {
        var item = await bed.AddAsync("puppy");
        TagOperationResult first, second, dropped;
        using (await bed.Queue.HoldAsync(Token))
        {
            first = await MergeAsync("dog", "puppy");
            second = await MergeAsync("animal", "dog");
            dropped = await MergeAsync("thing", "animal");

            var waiting = await bed.Sender.Send(new GetTagOperationsQuery(), Token);
            Assert.Equal([dropped.OperationId, second.OperationId, first.OperationId], waiting.Select(operation => (Id<MetadataOperation>?)operation.OperationId));
            Assert.All(waiting, operation => Assert.Equal(TagOperationAction.Run, operation.Waiting));

            // One that never started leaves nothing behind.
            Assert.True(await bed.Sender.Send(new StopTagOperationCommand(dropped.OperationId!.Value), Token));
        }

        await bed.UntilAsync(second, TagOperationState.Completed);
        await bed.UntilAsync(first, TagOperationState.Completed);
        Assert.Equal("animal", await bed.TagsAsync(item));
        Assert.Null(await bed.Open.TagOperations.FindAsync(dropped.OperationId!.Value, Token));
        await bed.AnalyzeAsync(item, "puppy");
        Assert.Equal("animal", await bed.TagsAsync(item));
    }

    [Fact]
    public async Task Merge_WhileAnImportWaits_IsRefused()
    {
        await bed.AddAsync("puppy");
        bed.Scheduler.Pause();
        await bed.Scheduler.EnqueueJobAsync(new JobRequest(PackageImportJobs.Job, "x", JobPriority.UserAction, [new WorkItemRequest(PackageImportJobs.Stage)]), Token);

        Assert.Equal(TagOperationOutcome.ImportRunning, (await MergeAsync("dog", "puppy")).Outcome);
        Assert.Empty(await bed.Sender.Send(new GetTagOperationsQuery(), Token));
    }

    [Fact]
    public async Task BadRequests_ChangeNothing()
    {
        await bed.AddAsync("dog");

        Assert.Equal((TagOperationOutcome.InvalidName, MetadataValidationCode.TagEmpty), Outcome(await MergeAsync("  ", "dog")));
        Assert.Equal(TagOperationOutcome.NothingToDo, (await MergeAsync("dog", "dog")).Outcome);
        Assert.Equal(TagOperationOutcome.NothingToDo, (await MergeAsync("dog")).Outcome);
        Assert.Equal(TagOperationOutcome.NothingToDo, (await bed.Sender.Send(new DeleteTagsCommand([], true), Token)).Outcome);
        Assert.False(await bed.Sender.Send(new StopTagOperationCommand(Id<MetadataOperation>.New()), Token));
        Assert.Empty(await bed.Sender.Send(new GetTagOperationsQuery(), Token));
    }

    [Fact]
    public async Task Usage_NamesTheSavedSearchesThatFilterByATag()
    {
        await bed.AddAsync("puppy");
        var filters = FilterState.Empty.Set(QueryFilterIds.Tags, new IncludeExcludeValue([], ["Puppy"], matchAll: false));
        await SaveAsync("By filter", string.Empty, FilterStateSerializer.Serialize(filters));
        await SaveAsync("By operator", "beach tag:puppy", null);
        await SaveAsync("Another tag", "tag:cat", null);
        await SaveAsync("Only the word", "puppy", null);

        var usage = await bed.Sender.Send(new GetTagUsageQuery([TagName.From("puppy")]), Token);

        Assert.Equal(["By filter", "By operator"], usage.SavedSearches);
        Assert.Equal(1, usage.Counts.Items);
    }

    [Fact]
    public async Task Rules_AreAddedRemovedAndTakenBack_WithoutChangingItems()
    {
        var item = await bed.AddAsync("puppy");

        var merge = await bed.Sender.Send(new AddTagRuleCommand(" puppy ", "dog"), Token);
        var block = await bed.Sender.Send(new AddTagRuleCommand("blurry", null), Token);

        Assert.Equal((1, 1), (merge.Changes.Count, block.Changes.Count));
        Assert.Equal("puppy", await bed.TagsAsync(item));
        await bed.AnalyzeAsync(item, "puppy", "blurry", "sea");
        Assert.Equal("dog sea", await bed.TagsAsync(item));

        await bed.Sender.Send(new RevertTagRulesCommand(block.Changes), Token);
        var removed = await bed.Sender.Send(new RemoveTagRulesCommand([TagName.From("puppy")]), Token);
        Assert.Empty((await RulesAsync()).Rules);
        await bed.Sender.Send(new RevertTagRulesCommand(removed.Changes), Token);
        Assert.Equal("dog", (await RulesAsync()).Find(TagName.From("puppy"))!.Target!.Value);
        Assert.Equal(MetadataValidationCode.TagEmpty, (await bed.Sender.Send(new AddTagRuleCommand("puppy", " "), Token)).Error!.Code);
    }

    private static (int Restored, int Skipped) Items(Abstractions.Repositories.MetadataUndoCounts counts) => (counts.RestoredItems, counts.SkippedItems);

    private static (TagOperationOutcome Outcome, MetadataValidationCode? Error) Outcome(TagOperationResult result) => (result.Outcome, result.Error?.Code);

    private Task<TagOperationResult> MergeAsync(string target, params string[] sources) =>
        bed.Sender.Send(new MergeTagsCommand([.. sources.Select(TagName.From)], target), Token);

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={bed.Library.Temporary.DatabasePath};Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Token);
    }

    private Task<TagRuleSet> RulesAsync() => bed.Sender.Send(new GetTagRulesQuery(), Token);

    private Task SaveAsync(string name, string text, string? filters) =>
        bed.Open.SavedSearches.AddAsync(SavedSearch.Create(name, SavedSearchQuery.ForText(text, filters, SortMode.Relevance, true), bed.Library.Clock.Tick()), Token);

    private async Task<List<MediaItem>> AddPuppiesAsync(int count)
    {
        var items = new List<MediaItem>();
        for (var index = 0; index < count; index++)
        {
            items.Add(await bed.AddAsync("puppy"));
        }

        return items;
    }
}

using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Pruning the history (MFC-533).
/// </summary>
public sealed partial class MetadataHistoryTests
{
    [Fact]
    public async Task Prune_DeletesWholeOldOperations_AndTheRestCanStillBeUndoneAndRestored()
    {
        bed.PrunesHistory = true;
        var items = await AddItemsAsync(150);
        await BulkEditAsync(items, Set("Old"));
        bed.Clock.Advance(TimeSpan.FromDays(10));
        var cutoff = bed.Clock.GetUtcNow();
        var kept = await BulkEditAsync(items, Set("New"));

        Assert.Equal(150, await bed.Library.MetadataHistory.CountPrunableAsync(cutoff, Token));
        Assert.Equal(150, await bed.Library.MetadataHistory.PruneAsync(cutoff, Token));
        Assert.Equal(0, await bed.Library.MetadataHistory.PruneAsync(cutoff, Token));
        await bed.ReopenAsync();

        Assert.Equal(kept, Assert.Single(await OperationsAsync(MetadataOperationKind.BulkEdit)).OperationId);
        var value = Assert.Single(Assert.Single((await HistoryAsync(items[0])).Entries).Values);
        Assert.Equal(("Old", "New"), (value.Before.Value?.Text, value.After?.Value?.Text));
        Assert.Equal(new MetadataUndoCounts(150, 0, 0), await bed.Library.MetadataHistory.UndoAsync(kept, cancellationToken: Token));
        Assert.Equal("Old", Shown(await GetAsync(items[149])).Text);
    }

    [Fact]
    public async Task Prune_KeepsWhatOverlapsAKeptOperation_UntilThatIsOldToo()
    {
        bed.PrunesHistory = true;
        var item = await AddItemAsync();
        var analysis = new MetadataOperation(MetadataOperationKind.BulkEdit);
        await SetAsync(item, analysis, "Start");
        await EditAsync([item], Set("Short"));
        bed.Clock.Advance(TimeSpan.FromDays(10));
        var cutoff = bed.Clock.GetUtcNow();
        await SetAsync(item, analysis, "End");

        Assert.Equal(0, await bed.Library.MetadataHistory.PruneAsync(cutoff, Token));
        Assert.Equal(2, (await HistoryAsync(item)).Entries.Count);

        Assert.Equal(3, await bed.Library.MetadataHistory.PruneAsync(bed.Clock.GetUtcNow().AddDays(1), Token));
        Assert.Empty((await HistoryAsync(item)).Entries);
    }

    [Fact]
    public async Task Prune_KeepsAWholeChainOfOverlaps()
    {
        bed.PrunesHistory = true;
        var item = await AddItemAsync();
        var first = new MetadataOperation(MetadataOperationKind.BulkEdit);
        var second = new MetadataOperation(MetadataOperationKind.BulkEdit);
        await EditAsync([item], Set("Before all"));
        await SetAsync(item, first, "First");
        await EditAsync([item], Set("Within the first"));
        await SetAsync(item, second, "Second");
        await SetAsync(item, first, "First again");
        bed.Clock.Advance(TimeSpan.FromDays(10));
        var cutoff = bed.Clock.GetUtcNow();
        await SetAsync(item, second, "Second again");

        // The second stays for its end, the first because it ended within the second, and the edit because it's within the first.
        Assert.Equal(1, await bed.Library.MetadataHistory.CountPrunableAsync(cutoff, Token));
        Assert.Equal(1, await bed.Library.MetadataHistory.PruneAsync(cutoff, Token));
        Assert.Equal(3, (await HistoryAsync(item)).Entries.Count);
    }

    [Fact]
    public async Task Clear_DuringAnUndo_KeepsTheEntryOfTheUndoToo()
    {
        bed.PrunesHistory = true;
        var items = await AddItemsAsync(250);
        var operation = await BulkEditAsync(items, Set("New"));
        Task<int>? cleared = null;

        await bed.Library.MetadataHistory.UndoAsync(operation, _ => cleared ??= bed.Library.MetadataHistory.PruneAsync(null, Token), null, Token);

        await cleared!;
        Assert.Equal(250, Assert.Single(await OperationsAsync(MetadataOperationKind.Undo)).ItemCount);
        Assert.NotNull((await bed.Library.MetadataHistory.GetOperationAsync(operation, Token))!.UndoneAt);
    }

    [Fact]
    public async Task Prune_ThatIsStopped_HidesTheOperationAtOnce_AndGoesOnLater()
    {
        bed.PrunesHistory = true;
        var item = await AddItemAsync();
        var operation = new MetadataOperation(MetadataOperationKind.BulkEdit);
        await SetAsync(item, operation, "A");

        // As a run leaves it that stops after its first transaction.
        await using (var db = await ContextAsync())
        {
            await db.Database.ExecuteSqlAsync(
                $"""UPDATE "metadata_log_operation" SET "is_pruned" = 1, "operation_id" = lower(hex(randomblob(16)))""", Token);
        }

        Assert.Empty((await HistoryAsync(item)).Entries);
        Assert.Null(await bed.Library.MetadataHistory.GetOperationAsync(operation.Id, Token));

        // The operation goes on under its ID, as an entry of its own.
        await SetAsync(item, operation, "B");
        Assert.Equal(1, await bed.Library.MetadataHistory.PruneAsync(DateTimeOffset.UnixEpoch, Token));
        Assert.Equal("A", Assert.Single(Assert.Single((await HistoryAsync(item)).Entries).Values).Before.Value?.Text);
    }

    [Fact]
    public async Task Prune_LeavesAnOperationThatIsBeingUndone()
    {
        bed.PrunesHistory = true;
        var items = await AddItemsAsync(250);
        var operation = await BulkEditAsync(items, Set("New"));
        bed.Clock.Advance(TimeSpan.FromDays(10));
        var pruned = new List<Task<int>>();

        var counts = await bed.Library.MetadataHistory.UndoAsync(operation, _ => pruned.Add(bed.Library.MetadataHistory.PruneAsync(null, Token)), null, Token);

        await Task.WhenAll(pruned);
        Assert.Equal(new MetadataUndoCounts(250, 0, 0), counts);
        Assert.All((await bed.Library.Metadata.GetManyAsync([.. items.Select(item => item.Id)], Token)).Values, item => Assert.Null(Shown(item).Text));
        await bed.Library.MetadataHistory.PruneAsync(null, Token);
        Assert.Empty(await OperationsAsync(MetadataOperationKind.BulkEdit));
    }

    [Theory]
    [InlineData(TagOperationState.Completed, null, false)]
    [InlineData(TagOperationState.Stopped, null, false)]
    [InlineData(TagOperationState.UndoStopped, null, false)]
    [InlineData(TagOperationState.Stopped, TagOperationAction.Run, true)]
    [InlineData(TagOperationState.Running, null, true)]
    [InlineData(TagOperationState.Undoing, null, true)]
    public async Task Prune_DeletesTagOperationsWithTheirHistory_UnlessTheyRun(TagOperationState state, TagOperationAction? waiting, bool stays)
    {
        bed.PrunesHistory = true;
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat]);
        var logged = await MergeAsync([item], Cat, Dog);
        var now = bed.Clock.GetUtcNow();
        foreach (var id in new[] { logged, Id<MetadataOperation>.New() })
        {
            // The second one changed no item, so it isn't in the log.
            await bed.Library.TagOperations.AddAsync(
                new TagOperation
                {
                    OperationId = id, Kind = MetadataOperationKind.TagMerge, Sources = [Cat], Target = Dog, State = state, Waiting = waiting, CreatedAt = now, ChangedAt = now,
                },
                Token);
        }

        await bed.Library.MetadataHistory.PruneAsync(now.AddDays(1), Token);

        Assert.Equal(stays ? 2 : 0, (await bed.Library.TagOperations.GetAsync(0, 10, Token)).Count);
        Assert.Equal(stays, await bed.Library.MetadataHistory.GetOperationAsync(logged, Token) is not null);
    }

    [Fact]
    public async Task Clear_LeavesOnlyWhatRuns_AndAGapShowsNoNewValue()
    {
        bed.PrunesHistory = true;
        bed.ChecksHistory = false; // Clearing during an operation is the one way to leave a gap.
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat]);
        var running = await MergeAsync([item], Cat, Dog);
        var now = bed.Clock.GetUtcNow();
        await bed.Library.TagOperations.AddAsync(
            new TagOperation { OperationId = running, Kind = MetadataOperationKind.TagMerge, Sources = [Cat], Target = Dog, State = TagOperationState.Running, CreatedAt = now, ChangedAt = now },
            Token);
        await EditAsync([item], new MetadataEdit.RejectTag(Dog), Set("Later"));

        await bed.Library.MetadataHistory.PruneAsync(null, Token);

        var entry = Assert.Single((await HistoryAsync(item)).Entries);
        Assert.Equal(running, entry.Operation.OperationId);
        Assert.Null(entry.Values.Single(value => value.Key == MetadataKey.Of(Dog)).After);
        Assert.Equal(HistoryRestoreState.Available, entry.Values.Single(value => value.Key == MetadataKey.Of(Cat)).Restore);
    }

    [Fact]
    public async Task Prune_BetweenTwoAnalyzersOfAFirstAnalysis_LeavesTheSecondOneLogged()
    {
        bed.PrunesHistory = true;
        var item = await AddItemAsync();
        var job = Id<ProcessingJob>.New();
        await AnalyzeAsync(item, "Sofa", [], job);
        await bed.Library.MetadataHistory.PruneAsync(null, Token);

        await AnalyzeAsync(item, "Couch", [Cat], job, "tagger");

        Assert.False(Assert.Single((await HistoryAsync(item)).Entries).IsFirstValues);
        Assert.True(await bed.Library.MetadataHistory.GetSizeAsync(Token) > 0);
    }

    private static MetadataEdit.SetField Set(string title) => new(DescriptiveField.Title, Text(title));

    private Task SetAsync(MediaItem item, MetadataOperation operation, string title) => bed.Library.Metadata.UpdateManyAsync(
        [item.Id],
        operation,
        metadata =>
        {
            metadata.EditValue(DescriptiveField.Title, Text(title), bed.Clock.Tick());
            return true;
        },
        cancellationToken: Token);
}

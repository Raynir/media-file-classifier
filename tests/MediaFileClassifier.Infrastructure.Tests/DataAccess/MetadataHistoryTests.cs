using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.UndoBulkEdit;
using MediaFileClassifier.UseCases.Review.ResolveSuggestions;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// The edit history in a real library (E07-S07): what each write logs (MFC-527) and the undo of a logged operation
/// (MFC-1226). That no write path is left out is checked by <see cref="HistoryCheck"/> after every test of the project
/// and by <see cref="MetadataWritePathTests"/>.
/// </summary>
public sealed partial class MetadataHistoryTests : IAsyncLifetime
{
    private static readonly TagName Cat = TagName.From("cat");
    private static readonly TagName Dog = TagName.From("dog");
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public async ValueTask DisposeAsync() => await bed.DisposeAsync();

    [Fact]
    public async Task Edit_LogsTheOldValuesAndTheirSources()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "A cat", [Cat]);
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("Murka")), new MetadataEdit.RejectTag(Cat), new MetadataEdit.AddTag("Pet"));

        var changes = await ChangesAsync(MetadataOperationKind.Edit);
        Assert.Equal(
            [
                (MetadataKey.Of(DescriptiveField.Title), new MetadataState(MetadataChangeSource.AI, Text("A cat"))),
                (MetadataKey.Of(Cat), new MetadataState(MetadataChangeSource.AI, Text("cat"))),
                (MetadataKey.Of(TagName.From("pet")), MetadataState.None),
            ],
            changes.OrderBy(change => change.Key.Value, StringComparer.Ordinal).Select(change => (change.Key, change.Before)));
        Assert.Equal(1, (await OperationsAsync(MetadataOperationKind.Edit)).Single().ItemCount);
    }

    [Fact]
    public async Task Edit_ThatChangesNothingVisible_LeavesNoEntry()
    {
        var item = await AddItemAsync();
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("Same")));
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("Same")));

        Assert.Single(await OperationsAsync(MetadataOperationKind.Edit));
    }

    [Fact]
    public async Task FirstAnalysis_IsOneLineWithoutValues_ForAllAnalyzersOfTheJob()
    {
        var item = await AddItemAsync();
        var job = Id<ProcessingJob>.New();
        await AnalyzeAsync(item, "A cat", [Cat], job);
        await AnalyzeAsync(item, "A cat on a sofa", [Dog], job, AnalyzerKeys.Ocr);

        var change = Assert.Single(await ChangesAsync(MetadataOperationKind.Analysis));
        Assert.Equal((MetadataKey.FirstValues, MetadataState.None), (change.Key, change.Before));
    }

    [Fact]
    public async Task LaterAnalysis_LogsWhatItReplaced_ButNothingBehindAUserValue()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "A cat", [Cat]);
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Description, Text("Mine")));
        var job = Id<ProcessingJob>.New();
        await AnalyzeAsync(item, "A dog", [Dog], job, description: "Hidden");

        var operation = (await OperationsAsync(MetadataOperationKind.Analysis))[0];
        Assert.Equal((job, AnalyzerKeys.Describer, bed.Model.Id.ToString()), (operation.JobId, operation.Detail?.Analyzer, operation.Detail?.ModelId));
        Assert.Equal(
            [(MetadataKey.Of(DescriptiveField.Title), "A cat"), (MetadataKey.Of(Cat), "cat"), (MetadataKey.Of(Dog), null)],
            (await ChangesAsync(operation)).OrderBy(change => change.Key.Value, StringComparer.Ordinal).Select(change => (change.Key, change.OldValue?.Text)));
    }

    [Fact]
    public async Task FirstAnalysis_LogsAFieldThatHasAHistory_SoTheValueAfterEachChangeIsKnown()
    {
        var item = await AddItemAsync();
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("Mine")));
        await EditAsync([item], new MetadataEdit.RevertField(DescriptiveField.Title));
        await AnalyzeAsync(item, "A cat", [Cat]);

        Assert.Equal(
            [MetadataKey.FirstValues, MetadataKey.Of(DescriptiveField.Title)],
            (await ChangesAsync(MetadataOperationKind.Analysis)).Select(change => change.Key));
    }

    [Fact]
    public async Task BulkEdit_OfSeveralBatches_IsOneOperation()
    {
        var items = await AddItemsAsync(250);
        await EditAsync(items, new MetadataEdit.AddTag("trip"));

        Assert.Equal(250, Assert.Single(await OperationsAsync(MetadataOperationKind.BulkEdit)).ItemCount);
        Assert.Equal(250, (await ChangesAsync(MetadataOperationKind.BulkEdit)).Count);
    }

    [Fact]
    public async Task BulkEdit_CancelledBetweenBatches_LogsExactlyWhatWasWritten()
    {
        var items = await AddItemsAsync(250);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bed.Library.Metadata.UpdateManyAsync(
            [.. items.Select(item => item.Id)],
            MetadataOperation.Edit(items.Count),
            metadata =>
            {
                metadata.AddTag(Cat, bed.Clock.GetUtcNow());
                return true;
            },
            _ => cancel.Cancel(),
            cancel.Token));

        await AssertLoggedAsWrittenAsync(items, 100);
    }

    [Fact]
    public async Task BulkEdit_FailingInsideABatch_LogsNothingOfThatBatch()
    {
        var items = await AddItemsAsync(150);
        var written = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => bed.Library.Metadata.UpdateManyAsync(
            [.. items.Select(item => item.Id)],
            MetadataOperation.Edit(items.Count),
            metadata =>
            {
                metadata.AddTag(Cat, bed.Clock.GetUtcNow());
                return ++written <= 120 ? true : throw new InvalidOperationException("failed");
            },
            cancellationToken: Token));

        await AssertLoggedAsWrittenAsync(items, 100);
    }

    [Fact]
    public async Task ReviewAndSessionUndos_AreOperationsOfTheirOwn()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "A cat", [Cat]);
        var session = new TestSession(bed.Library);
        using var stack = new ReviewUndoStack(session);
        using var store = new BulkUndoStore(session);
        await new EditMetadataCommandHandler(session, bed.Clock, new FakePublisher(), reviewUndo: stack)
            .Handle(new EditMetadataCommand([item.Id], [new MetadataEdit.ConfirmField(DescriptiveField.Title)]) { Review = ReviewOutcome.Accepted }, Token);
        await new UndoReviewActionCommandHandler(session, stack, new FakePublisher()).Handle(new UndoReviewActionCommand(), Token);
        await new EditMetadataCommandHandler(session, bed.Clock, new FakePublisher(), store)
            .Handle(new EditMetadataCommand([item.Id], [new MetadataEdit.AddTag("pet")]) { CaptureUndo = true }, Token);
        await new UndoBulkEditCommandHandler(session, store, new FakePublisher()).Handle(new UndoBulkEditCommand(), Token);

        Assert.Equal(
            [(MetadataOperationKind.Undo, MetadataOperationKind.BulkEdit), (MetadataOperationKind.Undo, MetadataOperationKind.Review)],
            (await OperationsAsync(MetadataOperationKind.Undo)).Select(operation => (operation.Kind, operation.Detail!.UndoneKind!.Value)));
        Assert.Equal(MetadataChangeSource.AI, Assert.Single(await ChangesAsync(MetadataOperationKind.Review)).OldSource);
    }

    [Fact]
    public async Task RemoveAiResults_LogsWhatWasShown_ButARemovedItemLosesItsHistory()
    {
        var items = await AddItemsAsync(2);
        await AnalyzeAsync(items[0], "A cat", [Cat]);
        await AnalyzeAsync(items[1], "A dog", [Dog]);
        await bed.Library.Items.ExcludeAsync([items[1].Id], "removed", bed.Clock.GetUtcNow(), Token);
        await bed.Library.Metadata.RemoveAiResultsAsync([items[0].Id, items[1].Id], new MetadataOperation(MetadataOperationKind.AiResultsRemoved), Token);

        Assert.Equal(["A cat", "cat"], (await ChangesAsync(MetadataOperationKind.AiResultsRemoved)).Select(change => change.OldValue?.Text).Order(StringComparer.Ordinal));
        await using var db = await ContextAsync();
        Assert.False(await db.MetadataLogChanges.AnyAsync(change => change.ItemId == items[1].Id, Token));
    }

    [Fact]
    public async Task DeletingAnItem_DeletesItsChanges()
    {
        var item = await AddItemAsync();
        await EditAsync([item], new MetadataEdit.AddTag("pet"));
        await bed.Library.Items.DeleteAsync(item.Id, Token);

        Assert.Empty(await ChangesAsync(MetadataOperationKind.Edit));
    }

    [Fact]
    public async Task Upgrade_FromSchema33_KeepsTheMetadata_AndStartsAnEmptyHistory()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "A cat", [Cat]);
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Notes, Text("kept")), new MetadataEdit.AddTag("pet"));
        await bed.Library.DisposeAsync();
        await using (var db = await ContextAsync())
        {
            var migrations = db.Database.GetMigrations().ToList();
            Assert.Equal(34, migrations.FindIndex(name => name.EndsWith("_MetadataLog", StringComparison.Ordinal)) + 1);
            await db.GetService<IMigrator>().MigrateAsync(migrations[32], cancellationToken: Token);
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""SELECT count(*) AS "Value" FROM "sqlite_master" WHERE "name" LIKE '%metadata_log%'""").SingleAsync(Token));
        }

        bed.ReleaseConnections();
        await bed.OpenAgainAsync();

        // The migration takes the real time, not the test clock's.
        Assert.InRange(bed.Library.Library.HistoryStartedAt, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), DateTimeOffset.MaxValue);
        Assert.NotEqual(bed.Library.Library.CreatedAt, bed.Library.Library.HistoryStartedAt);
        Assert.Empty(await OperationsAsync(Enum.GetValues<MetadataOperationKind>()));
        var metadata = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal(("A cat", "kept"), (metadata.GetEffectiveValue(DescriptiveField.Title)?.Value.Text, metadata.GetEffectiveValue(DescriptiveField.Notes)?.Value.Text));
        Assert.Equal(2, metadata.GetEffectiveTags().Count);

        // The next change logs what was there before the upgrade.
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Notes, Text("new")));
        Assert.Equal("kept", Assert.Single(await ChangesAsync(MetadataOperationKind.Edit)).OldValue?.Text);
    }

    [Fact]
    public void NewLibrary_HistoryStartsWhenItWasCreated() => Assert.Equal(bed.Library.Library.CreatedAt, bed.Library.Library.HistoryStartedAt);

    [Fact]
    public async Task ARunStagedForReview_IsLoggedOnlyWhenItsApproved_AsTheFirstAnalysis()
    {
        var item = await AddItemAsync();
        var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Describer, bed.Model, null, bed.Clock.Tick());
        run.Complete(bed.Clock.Tick());
        var now = bed.Clock.GetUtcNow();
        await bed.Library.AnalyzerStates.StageRunAsync(
            run, [AiFieldValue.For(run, DescriptiveField.Title, Text("Staged"), null, now)], [], AnalyzerState.Done(item.Id, AnalyzerKeys.Describer, run.Id, now), Token);
        Assert.Empty(await OperationsAsync(Enum.GetValues<MetadataOperationKind>()));

        await new ResolveSuggestionsCommandHandler(new TestSession(bed.Library), new EditSender(bed), bed.Clock)
            .Handle(new ResolveSuggestionsCommand([item.Id], SuggestionBulkAction.ApproveStaged), Token);

        Assert.Equal("Staged", (await bed.Library.Metadata.GetAsync(item.Id, Token)).GetEffectiveValue(DescriptiveField.Title)?.Value.Text);
        Assert.Equal(MetadataKey.FirstValues, Assert.Single(await ChangesAsync(MetadataOperationKind.Review)).Key);
    }

    private static FieldValue Text(string text) => FieldValue.FromText(text);

    private async Task AssertLoggedAsWrittenAsync(IReadOnlyList<MediaItem> items, int count)
    {
        var tagged = (await bed.Library.Metadata.GetManyAsync([.. items.Select(item => item.Id)], Token)).Values
            .Where(metadata => metadata.GetEffectiveTags().Count > 0).Select(metadata => metadata.ItemId).ToHashSet();
        Assert.Equal(count, tagged.Count);
        Assert.Equal(count, Assert.Single(await OperationsAsync(MetadataOperationKind.BulkEdit)).ItemCount);
        Assert.Equal(tagged, (await ChangesAsync(MetadataOperationKind.BulkEdit)).Select(change => change.ItemId).ToHashSet());
    }

    private async Task<MediaItem> AddItemAsync() => (await AddItemsAsync(1))[0];

    private async Task<IReadOnlyList<MediaItem>> AddItemsAsync(int count)
    {
        List<MediaItem> items = [.. Enumerable.Range(1, count).Select(bed.NewItem)];
        await bed.Library.Items.AddRangeAsync(items, Token);
        return items;
    }

    private Task EditAsync(IReadOnlyList<MediaItem> items, params MetadataEdit[] edits) =>
        new EditMetadataCommandHandler(new TestSession(bed.Library), bed.Clock, new FakePublisher())
            .Handle(new EditMetadataCommand([.. items.Select(item => item.Id)], edits), Token);

    private async Task AnalyzeAsync(
        MediaItem item,
        string title,
        IReadOnlyList<TagName> tags,
        Id<ProcessingJob>? job = null,
        string analyzer = AnalyzerKeys.Describer,
        string? description = null)
    {
        var run = AnalysisRun.Start(item.Id, analyzer, bed.Model, null, bed.Clock.Tick());
        run.Complete(bed.Clock.Tick());
        var now = bed.Clock.GetUtcNow();
        List<AiFieldValue> values = [AiFieldValue.For(run, DescriptiveField.Title, Text(title), null, now)];
        if (description is not null)
        {
            values.Add(AiFieldValue.For(run, DescriptiveField.Description, Text(description), null, now));
        }

        await bed.Library.AnalyzerStates.ApplyRunAsync(
            run, values, [.. tags.Select(tag => TagAssignment.Ai(run, tag, 0.5, now))], 1, AnalyzerState.Done(item.Id, analyzer, run.Id, now), job, Token);
    }

    private Task<LibraryDbContext> ContextAsync() => new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token);

    private Task<IReadOnlyList<MetadataLogOperation>> OperationsAsync(params MetadataOperationKind[] kinds) =>
        bed.Library.MetadataHistory.GetOperationsAsync(kinds, 0, 100, Token);

    private async Task<IReadOnlyList<MetadataLogChange>> ChangesAsync(MetadataOperationKind kind)
    {
        List<MetadataLogChange> changes = [];
        foreach (var operation in await OperationsAsync(kind))
        {
            changes.AddRange(await ChangesAsync(operation));
        }

        return changes;
    }

    private async Task<IReadOnlyList<MetadataLogChange>> ChangesAsync(MetadataLogOperation operation)
    {
        await using var db = await ContextAsync();
        return await db.MetadataLogChanges.AsNoTracking().Where(change => change.OperationRowId == operation.Id).OrderBy(change => change.Id).ToListAsync(Token);
    }

    private sealed class EditSender(LibraryTestBed bed) : FakeSender
    {
        public override async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            (TResponse)(object)await new EditMetadataCommandHandler(new TestSession(bed.Library), bed.Clock, new FakePublisher())
                .Handle((EditMetadataCommand)(object)request, cancellationToken);
    }
}

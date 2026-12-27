using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.UndoOperation;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// The undo of a logged operation (MFC-1226).
/// </summary>
public sealed partial class MetadataHistoryTests
{
    [Fact]
    public async Task Undo_OfManyItems_AfterReopening_PutsBackWhatIsUnchanged_AndSkipsTheRest()
    {
        var items = await AddItemsAsync(250);
        await EditAsync(items, new MetadataEdit.SetField(DescriptiveField.Title, Text("Old")), new MetadataEdit.AddTag("old"));
        var operation = await BulkEditAsync(items, new MetadataEdit.SetField(DescriptiveField.Title, Text("New")), new MetadataEdit.RemoveTag(TagName.From("old")));
        await EditAsync([items[3]], new MetadataEdit.SetField(DescriptiveField.Title, Text("Later")));
        await bed.ReopenAsync();

        Assert.Equal(new MetadataUndoCounts(250, 1, 1), await bed.Library.MetadataHistory.PreviewUndoAsync(operation, Token));
        var publisher = new FakePublisher();
        var progress = new List<int>();
        var counts = await new UndoMetadataOperationCommandHandler(new TestSession(bed.Library), publisher)
            .Handle(new UndoMetadataOperationCommand(operation, new Reporter(progress.Add)), Token);

        Assert.Equal(new MetadataUndoCounts(250, 1, 1), counts);
        Assert.Equal([100, 200, 250], progress);
        Assert.Equal(250, Assert.Single(publisher.Of<ItemsMetadataChanged>()).ItemIds.Count);
        var metadata = await bed.Library.Metadata.GetManyAsync([.. items.Select(item => item.Id)], Token);
        Assert.All(items, item => Assert.Equal(item == items[3] ? "Later" : "Old", metadata[item.Id].GetEffectiveValue(DescriptiveField.Title)?.Value.Text));
        Assert.All(metadata.Values, item => Assert.Equal("old", Assert.Single(item.GetEffectiveTags()).Tag.Value));

        var undo = (await OperationsAsync(MetadataOperationKind.Undo)).Single();
        Assert.Equal((operation, 250, MetadataOperationKind.BulkEdit), (undo.Undoes, undo.ItemCount, undo.Detail?.UndoneKind));
        Assert.NotNull((await bed.Library.MetadataHistory.GetOperationAsync(operation, Token))?.UndoneAt);
        Assert.Equal(MetadataUndoCounts.None, await bed.Library.MetadataHistory.UndoAsync(operation, cancellationToken: Token));
    }

    [Fact]
    public async Task Undo_ThatIsCancelled_GoesOnWhereItStopped_AlsoAfterAnEditOfWhatItPutBack()
    {
        var items = await AddItemsAsync(250);
        var operation = await BulkEditAsync(items, new MetadataEdit.AddTag("trip"));
        using var cancel = new CancellationTokenSource();
        List<Id<MediaItem>> first = [];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bed.Library.MetadataHistory.UndoAsync(
            operation,
            batch =>
            {
                first.AddRange(batch);
                cancel.Cancel();
            },
            null,
            cancel.Token));

        Assert.Equal(100, first.Count);
        Assert.Null((await bed.Library.MetadataHistory.GetOperationAsync(operation, Token))?.UndoneAt);
        Assert.Equal(100, (await OperationsAsync(MetadataOperationKind.Undo)).Single().ItemCount);

        // The user adds the tag again to an item that is done: the rest of the undo leaves it.
        await bed.Library.Metadata.AddTagAsync([first[0]], new MetadataOperation(MetadataOperationKind.Edit), TagName.From("trip"), Token);
        await bed.ReopenAsync();
        Assert.Equal(new MetadataUndoCounts(150, 0, 0), await bed.Library.MetadataHistory.UndoAsync(operation, cancellationToken: Token));

        var metadata = await bed.Library.Metadata.GetManyAsync([.. items.Select(item => item.Id)], Token);
        Assert.Equal([first[0]], metadata.Values.Where(item => item.GetEffectiveTags().Count > 0).Select(item => item.ItemId));
        Assert.Equal(250, (await OperationsAsync(MetadataOperationKind.Undo)).Single().ItemCount);
    }

    [Fact]
    public async Task Undo_OfATagMerge_GivesEachLayerItsTagsBack()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "One", [Cat]);
        await AnalyzeAsync(item, "Two", [Cat, Dog]);
        await EditAsync([item], new MetadataEdit.ConfirmTag(Cat));
        var before = await bed.Library.Metadata.GetAsync(item.Id, Token);
        var operation = await MergeAsync([item], Cat, Dog);
        Assert.Equal(Dog, Assert.Single((await bed.Library.Metadata.GetAsync(item.Id, Token)).GetEffectiveTags()).Tag);
        await bed.ReopenAsync();

        Assert.Equal(new MetadataUndoCounts(1, 0, 0), await bed.Library.MetadataHistory.UndoAsync(operation, cancellationToken: Token));

        var after = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal(Rows(before), Rows(after));
        Assert.Equal(3, after.Tags.Count(tag => tag.Tag == Cat));
    }

    [Fact]
    public async Task Undo_OfATagMerge_AfterANewAnalysis_MovesTheTagToTheNewRun()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "One", [Cat]);
        var operation = await MergeAsync([item], Cat, Dog);
        await AnalyzeAsync(item, "Two", [Dog]);

        Assert.Equal(new MetadataUndoCounts(1, 0, 0), await bed.Library.MetadataHistory.UndoAsync(operation, cancellationToken: Token));

        var after = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal((Cat, MetadataSource.AI), Assert.Single(after.GetEffectiveTags().Select(tag => (tag.Tag, tag.Source))));
        Assert.DoesNotContain(after.Tags, tag => tag.Tag == Dog);
    }

    [Fact]
    public async Task Undo_OfATagMerge_LeavesAnItemWhoseNewTagWasRemovedSince_AsItIs()
    {
        var items = await AddItemsAsync(2);
        await EditAsync(items, new MetadataEdit.AddTag("cat"));
        var operation = await MergeAsync(items, Cat, Dog);
        await EditAsync([items[0]], new MetadataEdit.RemoveTag(Dog));

        // The old tag alone is as the merge left it, but it doesn't come back without the new one (D1172).
        Assert.Equal(new MetadataUndoCounts(1, 1, 2), await bed.Library.MetadataHistory.UndoAsync(operation, cancellationToken: Token));

        Assert.Empty((await bed.Library.Metadata.GetAsync(items[0].Id, Token)).GetEffectiveTags());
        Assert.Equal(Cat, Assert.Single((await bed.Library.Metadata.GetAsync(items[1].Id, Token)).GetEffectiveTags()).Tag);
    }

    [Fact]
    public async Task Undo_ThatIsCancelled_StillTellsWhatItChanged()
    {
        var items = await AddItemsAsync(150);
        var operation = await BulkEditAsync(items, new MetadataEdit.AddTag("trip"));
        using var cancel = new CancellationTokenSource();
        var publisher = new FakePublisher();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new UndoMetadataOperationCommandHandler(new TestSession(bed.Library), publisher)
            .Handle(new UndoMetadataOperationCommand(operation, new Reporter(_ => cancel.Cancel())), cancel.Token));

        Assert.Equal(100, Assert.Single(publisher.Of<ItemsMetadataChanged>()).ItemIds.Count);
    }

    [Fact]
    public async Task Undo_OfAnOperationThatWentOnAfterItsUndo_PutsBackWhatItChangedSince()
    {
        var items = await AddItemsAsync(3);
        var operation = new MetadataOperation(MetadataOperationKind.BulkEdit);
        await bed.Library.Metadata.AddTagAsync([items[0].Id, items[1].Id], operation, Cat, Token);
        Assert.Equal(new MetadataUndoCounts(2, 0, 0), await bed.Library.MetadataHistory.UndoAsync(operation.Id, cancellationToken: Token));

        await bed.Library.Metadata.AddTagAsync([items[1].Id, items[2].Id], operation, Cat, Token);
        Assert.Null((await bed.Library.MetadataHistory.GetOperationAsync(operation.Id, Token))?.UndoneAt);
        Assert.Equal(new MetadataUndoCounts(2, 0, 0), await bed.Library.MetadataHistory.UndoAsync(operation.Id, cancellationToken: Token));

        var metadata = await bed.Library.Metadata.GetManyAsync([.. items.Select(item => item.Id)], Token);
        Assert.All(metadata.Values, item => Assert.Empty(item.GetEffectiveTags()));
    }

    [Fact]
    public async Task Undo_OfAnUndo_DoesNothing()
    {
        var items = await AddItemsAsync(2);
        var operation = await BulkEditAsync(items, new MetadataEdit.AddTag("trip"));
        await bed.Library.MetadataHistory.UndoAsync(operation, cancellationToken: Token);
        var undo = (await OperationsAsync(MetadataOperationKind.Undo)).Single();

        Assert.Equal(MetadataUndoCounts.None, await bed.Library.MetadataHistory.PreviewUndoAsync(undo.OperationId, Token));
        Assert.Equal(MetadataUndoCounts.None, await bed.Library.MetadataHistory.UndoAsync(undo.OperationId, cancellationToken: Token));
    }

    [Fact]
    public async Task Undo_OfAFirstImport_SaysThatItPutsNothingBack()
    {
        var item = await AddItemAsync();
        var import = new MetadataOperation(MetadataOperationKind.Import);
        await bed.Library.Metadata.AddTagAsync([item.Id], import, Cat, Token);

        // Two items of a package can be merged into the same item: both belong to its first values.
        await bed.Library.Metadata.AddTagAsync([item.Id], import, Dog, Token);

        Assert.Equal(MetadataKey.FirstValues, Assert.Single(await ChangesAsync(MetadataOperationKind.Import)).Key);
        Assert.Equal(new MetadataUndoCounts(0, 1, 1), await bed.Library.MetadataHistory.UndoAsync(import.Id, cancellationToken: Token));
        Assert.Null((await bed.Library.MetadataHistory.GetOperationAsync(import.Id, Token))?.UndoneAt);
        Assert.Equal(2, (await bed.Library.Metadata.GetAsync(item.Id, Token)).GetEffectiveTags().Count);
    }

    [Fact]
    public async Task Undo_OfATagMerge_GivesNoTagToANewerRunThatDidntFindIt()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "One", [Cat]);
        await EditAsync([item], new MetadataEdit.ConfirmTag(Cat));
        var operation = await MergeAsync([item], Cat, Dog);
        await AnalyzeAsync(item, "Two", []);

        Assert.Equal(new MetadataUndoCounts(1, 0, 0), await bed.Library.MetadataHistory.UndoAsync(operation, cancellationToken: Token));

        var after = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal(Cat, Assert.Single(after.GetEffectiveTags()).Tag);
        Assert.DoesNotContain(after.Tags, tag => tag.RunId == after.GetActiveRun(AnalyzerKeys.Describer)!.Id);
    }

    [Fact]
    public async Task Undo_OfAnUnknownOperation_DoesNothing()
    {
        Assert.Equal(MetadataUndoCounts.None, await bed.Library.MetadataHistory.UndoAsync(Id<MetadataOperation>.New(), cancellationToken: Token));
        Assert.Empty(await OperationsAsync(MetadataOperationKind.Undo));
    }

    // As stored: which layer and run has which tag, without what a read fills in.
    private static IEnumerable<string> Rows(ItemMetadata metadata) => metadata.Tags
        .Select(tag => $"{tag.Tag} {tag.Source} {tag.RunId} {tag.Confidence} {tag.Origin} {tag.AcceptedFrom} {tag.OtherForm} {tag.IsOtherFormDerived} {tag.CreatedAt:o}")
        .Order(StringComparer.Ordinal);

    private async Task<Id<MetadataOperation>> BulkEditAsync(IReadOnlyList<MediaItem> items, params MetadataEdit[] edits)
    {
        await EditAsync(items, edits);
        return (await OperationsAsync(MetadataOperationKind.BulkEdit))[0].OperationId;
    }

    // What the merge of tag management (MFC-203) will do: every row of a tag gets another name in its own layer.
    private async Task<Id<MetadataOperation>> MergeAsync(IReadOnlyList<MediaItem> items, TagName from, TagName to)
    {
        var operation = new MetadataOperation(MetadataOperationKind.TagMerge) { Detail = new MetadataOperationDetail { Name = from.Value, NewName = to.Value } };
        await bed.Library.Metadata.UpdateManyAsync(
            [.. items.Select(item => item.Id)],
            operation,
            metadata =>
            {
                var layers = metadata.CaptureTagLayers();
                var old = layers[MetadataKey.Of(from)];
                var kept = layers.GetValueOrDefault(MetadataKey.Of(to))?.Assignments ?? [];
                metadata.RestoreTagLayers(MetadataKey.Of(from), null);
                metadata.RestoreTagLayers(
                    MetadataKey.Of(to),
                    new TagLayers(
                        [.. kept, .. old.Assignments.Where(tag => kept.All(other => other.Assignment.RunId != tag.Assignment.RunId)).Select(tag => tag with { Assignment = Renamed(tag.Assignment, to) })],
                        null,
                        null));
                return true;
            },
            cancellationToken: Token);
        return operation.Id;
    }

    private static TagAssignment Renamed(TagAssignment tag, TagName name) => new(
        tag.ItemId, name, tag.Source, tag.RunId, tag.ModelId, tag.Confidence, tag.Origin, tag.AcceptedFrom, tag.CreatedAt, tag.OtherForm, tag.IsOtherFormDerived);

    private sealed class Reporter(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}

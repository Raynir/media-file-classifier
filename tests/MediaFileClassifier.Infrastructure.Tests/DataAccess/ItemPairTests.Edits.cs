using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Collections.AddToCollection;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.RemoveFromCollection;
using MediaFileClassifier.UseCases.Duplicates.MergeMetadata;
using MediaFileClassifier.UseCases.Duplicates.Resolution.UndoDuplicateResolution;
using MediaFileClassifier.UseCases.Duplicates;
using MediaFileClassifier.UseCases.Favorites.ToggleFavorite;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.UndoBulkEdit;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Edits, undo and collection order around a pair that is made or ends in between (MFC-675).
/// </summary>
public sealed partial class ItemPairTests
{
    [Fact]
    public async Task UndoBulkEdit_MadeBeforeTheJpegArrived_AlsoRevertsTheJpeg()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        await Library.Metadata.UpdateAsync(raw.Id, metadata => metadata.AddTag(TagName.From("old"), bed.Library.Clock.Tick()), Token);
        var session = new TestSession(Library);
        using var store = new BulkUndoStore();
        await EditAsync([raw.Id], [new MetadataEdit.SetField(DescriptiveField.Title, FieldValue.FromText("New")), new MetadataEdit.AddTag("new"), new MetadataEdit.RemoveTag(TagName.From("old"))], store);
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);
        Assert.Equal(["new"], await UserTagsAsync(jpeg));

        await new UndoBulkEditCommandHandler(session, store, new FakePublisher()).Handle(new UndoBulkEditCommand(), Token);

        Assert.Equal(["old"], await UserTagsAsync(jpeg));
        Assert.Null(await TitleAsync(jpeg));
    }

    [Fact]
    public async Task Edit_SavedWithTheHiddenRawsId_LandsOnTheJpeg()
    {
        var (raw, jpeg) = await AddPairAsync();

        await EditAsync([raw.Id], [new MetadataEdit.SetField(DescriptiveField.Title, FieldValue.FromText("New")), new MetadataEdit.AddTag("new")]);

        Assert.Equal("New", await TitleAsync(jpeg));
        Assert.Equal(["new"], await UserTagsAsync(jpeg));
    }

    [Fact]
    public async Task UndoDuplicateMerge_AfterThePairEnded_AlsoRevertsTheJpegItWentTo()
    {
        var (raw, jpeg) = await AddPairAsync();
        var copy = await AddAsync("b/copy.CR3");
        await Library.Metadata.UpdateAsync(copy.Id, metadata => metadata.AddTag(TagName.From("merged"), bed.Library.Clock.Tick()), Token);
        var session = new TestSession(Library);
        var merged = await new MergeMetadataCommandHandler(session, bed.Library.Clock, new FakePublisher()).Handle(new MergeMetadataCommand(raw.Id, [copy.Id]), Token);
        Assert.Equal(["merged"], await UserTagsAsync(jpeg));
        var resolution = await RecordResolutionAsync(raw, copy, merged.Record);
        await MoveAsync(jpeg, "a/other.jpg");
        await updater.UpdateAsync(Library, [], Token);
        Assert.Equal(["merged"], await UserTagsAsync(raw));

        await new UndoDuplicateResolutionCommandHandler(session, new FakeSender(), new FakePublisher(), bed.Library.Clock, NullLogger<UndoDuplicateResolutionCommandHandler>.Instance)
            .Handle(new UndoDuplicateResolutionCommand(resolution.Id), Token);

        Assert.Empty(await UserTagsAsync(raw));
        Assert.Empty(await UserTagsAsync(jpeg));
    }

    [Fact]
    public async Task Jpeg_TakesTheRawsPlaceInACollection()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var last = await AddAsync("a/last.jpg");
        var collection = Collection.Create("Trip", bed.Library.Clock.Tick());
        await Library.Collections.AddAsync(collection, Token);
        await Library.Collections.AddMembershipsAsync([new(collection.Id, raw.Id), new(collection.Id, last.Id)], bed.Library.Clock.Tick(), Token);

        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal([jpeg.Id, last.Id], await ShownOrderAsync(collection, raw));
    }

    // Makes the two items a group of exact copies and records that it was resolved.
    private async Task<DuplicateResolution> RecordResolutionAsync(MediaItem keeper, MediaItem copy, MetadataMergeRecord? merge)
    {
        foreach (var id in new[] { keeper.Id, copy.Id })
        {
            var stored = (await Library.Items.GetAsync(id, Token))!;
            stored.SetHashes(new FileHashes { ContentHash = 77 });
            await Library.Items.UpdateAsync(stored, Token);
        }

        while ((await Library.Duplicates.ReconcileAsync(DuplicateGroupMaintainer.BatchSize, bed.Library.Clock.Tick(), Token)).Hashes > 0)
        {
        }

        Id<DuplicateGroup> groupId;
        await using (var db = await new LibraryConnectionFactory(bed.Library.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            groupId = await db.DuplicateGroups.Select(group => group.Id).SingleAsync(Token);
        }

        var group = (await Library.Duplicates.GetAsync(groupId, Token))!;
        var resolution = DuplicateResolution.Resolved(group, keeper.Id, DuplicateResolutionOptions.Default, merge, bed.Library.Clock.Tick());
        Assert.True(await Library.DuplicateResolutions.AddAsync(resolution, [], DuplicateGroupState.Resolved, Token));
        return resolution;
    }

    [Fact]
    public async Task UndoBulkEdit_OfAJpeg_AlsoRevertsTheRawThatIsShownSince()
    {
        var (raw, jpeg) = await AddPairAsync();
        using var store = new BulkUndoStore();
        await EditAsync([jpeg.Id], [new MetadataEdit.AddTag("new")], store);
        await MoveAsync(jpeg, "a/other.jpg");
        await updater.UpdateAsync(Library, [], Token);
        Assert.Equal(["new"], await UserTagsAsync(raw));

        var result = await new UndoBulkEditCommandHandler(new TestSession(Library), store, new FakePublisher()).Handle(new UndoBulkEditCommand(), Token);

        Assert.Equal([jpeg.Id], result.RestoredItemIds);
        Assert.Empty(await UserTagsAsync(jpeg));
        Assert.Empty(await UserTagsAsync(raw));
    }

    [Fact]
    public async Task UndoBulkEdit_SavedWithTheHiddenRawsId_GivesTheJpegItsOwnValuesBack()
    {
        var (raw, jpeg) = await AddPairAsync();
        await EditAsync([jpeg.Id], [new MetadataEdit.AddTag("own")]);
        using var store = new BulkUndoStore();

        var edited = await EditAsync([raw.Id], [new MetadataEdit.AddTag("new")], store);
        Assert.Equal([jpeg.Id], edited.ChangedItemIds);
        Assert.Equal(1, store.Count);
        await new UndoBulkEditCommandHandler(new TestSession(Library), store, new FakePublisher()).Handle(new UndoBulkEditCommand(), Token);

        Assert.Equal(["own"], await UserTagsAsync(jpeg));
    }

    [Fact]
    public async Task Edit_OfBothFiles_CountsThePairOnce()
    {
        var (raw, jpeg) = await AddPairAsync();

        var result = await EditAsync([raw.Id, jpeg.Id], [new MetadataEdit.AddTag("new")]);

        Assert.Equal([jpeg.Id], result.ChangedItemIds);
        Assert.Equal(["new"], await UserTagsAsync(jpeg));
    }

    [Fact]
    public async Task Edit_OfTheHiddenRaw_WithANewChoice_GivesItToTheJpeg()
    {
        var (raw, jpeg) = await AddPairAsync();
        var field = new CustomField { Id = Id<CustomField>.New(), Name = "Event", Type = CustomFieldType.Choice };
        await Library.CustomFields.AddAsync(field, [], Token);

        await EditAsync([raw.Id], [new MetadataEdit.SetCustomChoice(field.Id, "Trip")]);

        Assert.Equal("Trip", (await Library.Metadata.GetAsync(jpeg.Id, Token)).GetCustomValue(field.Id)?.ChoiceName);
    }

    [Fact]
    public async Task Edit_ThatPutsTheJpegOverTheTagLimit_WritesNothing()
    {
        var (raw, jpeg) = await AddPairAsync();
        await Library.Metadata.UpdateAsync(
            jpeg.Id,
            metadata =>
            {
                for (var i = 0; i < MetadataLimits.UserTagsPerItem; i++)
                {
                    metadata.AddTag(TagName.From($"tag{i}"), LibraryTestBed.Start);
                }
            },
            Token);

        var field = new CustomField { Id = Id<CustomField>.New(), Name = "Event", Type = CustomFieldType.Choice };
        await Library.CustomFields.AddAsync(field, [], Token);

        var result = await EditAsync([raw.Id], [new MetadataEdit.AddTag("new"), new MetadataEdit.SetCustomChoice(field.Id, "Trip")]);

        Assert.Equal(MetadataValidationCode.TooManyTags, result.Error?.Code);
        Assert.Empty(Assert.Single(await Library.CustomFields.GetAllAsync(cancellationToken: Token)).Choices);
        Assert.Empty(await UserTagsAsync(raw));
    }

    [Fact]
    public async Task Accept_OnTheHiddenRaw_GivesTheJpegTheValuesButLeavesItUnreviewed_AndUndoTakesThemBack()
    {
        var (raw, jpeg) = await AddPairAsync();
        await EditAsync([jpeg.Id], [new MetadataEdit.AddTag("own")]);
        var run = AnalysisRun.Start(raw.Id, "caption", bed.Library.Model, "p1", bed.Library.Clock.Tick());
        run.Complete(bed.Library.Clock.Tick());
        await Library.Metadata.UpdateAsync(
            raw.Id,
            metadata => metadata.ApplyRun(
                run,
                [AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText("A cat"), 0.9, bed.Library.Clock.Tick())],
                [TagAssignment.Ai(run, TagName.From("cat"), null, bed.Library.Clock.Tick())],
                1),
            Token);
        var session = new TestSession(Library);
        using var stack = new ReviewUndoStack(session);

        await new EditMetadataCommandHandler(session, bed.Library.Clock, new FakePublisher(), reviewUndo: stack)
            .Handle(new EditMetadataCommand([raw.Id], [new MetadataEdit.AcceptAiResults()], Review: ReviewOutcome.Accepted), Token);

        Assert.Equal("A cat", await TitleAsync(jpeg));
        Assert.Equal(["cat", "own"], (await UserTagsAsync(jpeg)).Order());
        Assert.Equal(ReviewStatus.Reviewed, (await Library.Items.GetAsync(raw.Id, Token))!.ReviewStatus);
        Assert.Equal(ReviewStatus.Unreviewed, (await Library.Items.GetAsync(jpeg.Id, Token))!.ReviewStatus);

        await new UndoReviewActionCommandHandler(session, stack, new FakePublisher()).Handle(new UndoReviewActionCommand(), Token);

        Assert.Null(await TitleAsync(jpeg));
        Assert.Equal(["own"], await UserTagsAsync(jpeg));
        Assert.Equal(ReviewStatus.Unreviewed, (await Library.Items.GetAsync(raw.Id, Token))!.ReviewStatus);
    }

    [Fact]
    public async Task UndoReview_OfAnUnchangedPair_LeavesTheJpegAlone()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        await EditAsync([raw.Id], [new MetadataEdit.AddTag("old")]);
        var run = AnalysisRun.Start(raw.Id, "caption", bed.Library.Model, "p1", bed.Library.Clock.Tick());
        run.Complete(bed.Library.Clock.Tick());
        await Library.Metadata.UpdateAsync(raw.Id, metadata => metadata.ApplyRun(run, [], [], 1), Token);
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);
        await EditAsync([jpeg.Id], [new MetadataEdit.AddTag("later")]);
        var session = new TestSession(Library);
        using var stack = new ReviewUndoStack(session);

        await new EditMetadataCommandHandler(session, bed.Library.Clock, new FakePublisher(), reviewUndo: stack)
            .Handle(new EditMetadataCommand([raw.Id], [new MetadataEdit.RejectAiResults()], Review: ReviewOutcome.Rejected), Token);
        await new UndoReviewActionCommandHandler(session, stack, new FakePublisher()).Handle(new UndoReviewActionCommand(), Token);

        Assert.Equal(["later", "old"], (await UserTagsAsync(jpeg)).Order());
    }

    [Fact]
    public async Task Edit_ThatChangesNoJpeg_KeepsTheEarlierUndo()
    {
        var (raw, jpeg) = await AddPairAsync();
        using var store = new BulkUndoStore();
        await EditAsync([jpeg.Id], [new MetadataEdit.AddTag("new")], store);

        await EditAsync([raw.Id], [new MetadataEdit.AddTag("new")], store);

        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task UndoOfAReorder_AfterTheJpegArrived_KeepsItInTheRawsPlace()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var last = await AddAsync("a/last.jpg");
        var collection = Collection.Create("Trip", bed.Library.Clock.Tick());
        await Library.Collections.AddAsync(collection, Token);
        await Library.Collections.AddMembershipsAsync([new(collection.Id, raw.Id), new(collection.Id, last.Id)], bed.Library.Clock.Tick(), Token);
        var order = await Library.Collections.MoveInOrderAsync(collection.Id, [raw.Id], null, Token);
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);

        await Library.Collections.SetOrderAsync(collection.Id, order!, Token);

        Assert.Equal([jpeg.Id, last.Id], await ShownOrderAsync(collection, raw));
    }

    [Fact]
    public async Task FavoriteAndCollections_SentWithTheHiddenRawsId_GoToTheJpeg()
    {
        var (raw, jpeg) = await AddPairAsync();
        var session = new TestSession(Library);
        var publisher = new FakePublisher();

        await new ToggleFavoriteCommandHandler(session, publisher, bed.Library.Clock).Handle(new ToggleFavoriteCommand([raw.Id]), Token);
        var created = await new CreateCollectionCommandHandler(session, bed.Library.Clock, publisher).Handle(new CreateCollectionCommand("Trip", ItemIds: [raw.Id]), Token);
        var other = Collection.Create("Other", bed.Library.Clock.Tick());
        await Library.Collections.AddAsync(other, Token);
        var added = await new AddToCollectionCommandHandler(session, bed.Library.Clock, publisher).Handle(new AddToCollectionCommand(other.Id, [raw.Id]), Token);

        Assert.True((await Library.Items.GetAsync(jpeg.Id, Token))!.IsFavorite);
        Assert.Equal([jpeg.Id], created.AddedItemIds);
        Assert.Equal([jpeg.Id], added);
        Assert.Equal([jpeg.Id], await new RemoveFromCollectionCommandHandler(session, publisher).Handle(new RemoveFromCollectionCommand(other.Id, [raw.Id]), Token));
    }

    [Fact]
    public async Task RawShownAgain_TakesThePlaceTheJpegWasMovedTo()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var first = await AddAsync("a/first.jpg");
        var last = await AddAsync("a/last.jpg");
        var collection = Collection.Create("Trip", bed.Library.Clock.Tick());
        await Library.Collections.AddAsync(collection, Token);
        await Library.Collections.AddMembershipsAsync([.. new[] { raw, first, last }.Select(item => new MembershipKey(collection.Id, item.Id))], bed.Library.Clock.Tick(), Token);
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);

        await Library.Collections.MoveInOrderAsync(collection.Id, [jpeg.Id], last.Id, Token);
        Assert.Equal([first.Id, jpeg.Id, last.Id], await ShownOrderAsync(collection, raw));
        await SetStatusAsync(jpeg, MediaItemStatus.Missing);
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal([first.Id, raw.Id, last.Id], await ShownOrderAsync(collection, jpeg));
    }

    private Task<EditMetadataResult> EditAsync(IReadOnlyCollection<Id<MediaItem>> ids, IReadOnlyList<MetadataEdit> edits, BulkUndoStore? store = null) =>
        new EditMetadataCommandHandler(new TestSession(Library), bed.Library.Clock, new FakePublisher(), store).Handle(new EditMetadataCommand(ids, edits, store is not null), Token);

    private async Task<IEnumerable<string>> UserTagsAsync(MediaItem item) =>
        (await Library.Metadata.GetAsync(item.Id, Token)).CaptureUserLayer().UserTags.Select(tag => tag.Tag.Value);

    private async Task<string?> TitleAsync(MediaItem item) =>
        (await Library.Metadata.GetAsync(item.Id, Token)).GetUserValue(DescriptiveField.Title)?.Value.Text;

    // The collection's items in manual order, without the hidden RAW file.
    private async Task<IEnumerable<Id<MediaItem>>> ShownOrderAsync(Collection collection, MediaItem hidden)
    {
        var all = (await Library.Items.GetPageAsync(0, 100, Token)).Select(item => item.Id).ToList();
        return (await Library.Collections.GetMembershipsAsync(all, Token))
            .Where(membership => membership.CollectionId == collection.Id && membership.ItemId != hidden.Id)
            .OrderBy(membership => membership.Position)
            .Select(membership => membership.ItemId);
    }
}

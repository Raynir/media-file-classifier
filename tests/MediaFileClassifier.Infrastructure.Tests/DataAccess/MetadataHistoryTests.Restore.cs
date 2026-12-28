using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.History.GetItemHistory;
using MediaFileClassifier.UseCases.Metadata.History.RestoreFromHistory;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// An item's history and restoring from it (MFC-530).
/// </summary>
public sealed partial class MetadataHistoryTests
{
    private static readonly MetadataKey Title = MetadataKey.Of(DescriptiveField.Title);

    [Fact]
    public async Task ItemHistory_ShowsOldAndNewValues_NewestFirst_WithTheFirstAnalysisAsOneLine()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat], description: "A cat");
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("Murka")));
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("Murka asleep")), new MetadataEdit.AddTag("dog"), new MetadataEdit.RejectTag(Cat));

        var page = await HistoryAsync(item);

        Assert.Null(page.Next);
        Assert.Equal([MetadataOperationKind.Edit, MetadataOperationKind.Edit, MetadataOperationKind.Analysis], page.Entries.Select(entry => entry.Operation.Kind));
        var (last, first, analysis) = (page.Entries[0], page.Entries[1], page.Entries[2]);
        Assert.Equal([Title, MetadataKey.Of(Cat), MetadataKey.Of(Dog)], last.Values.Select(value => value.Key).OrderBy(key => key.Value).OrderBy(key => key.Tag is not null));
        Assert.Equal((Title, "Murka", "Murka asleep"), (last.Values[0].Key, last.Values[0].Before.Value?.Text, last.Values[0].After?.Value?.Text));
        var cat = last.Values.Single(value => value.Key == MetadataKey.Of(Cat));
        Assert.Equal((MetadataChangeSource.AI, MetadataChangeSource.Rejected), (cat.Before.Source, cat.After!.Source));

        var title = Assert.Single(first.Values);
        Assert.Equal(new MetadataState(MetadataChangeSource.AI, Text("Sofa")), title.Before);
        Assert.Equal(new MetadataState(MetadataChangeSource.Edited, Text("Murka")), title.After);
        Assert.Equal(HistoryRestoreState.Available, title.Restore);

        Assert.True(analysis.IsFirstValues);
        Assert.Empty(analysis.Values);
        Assert.False(analysis.CanRestore);
        Assert.Equal(bed.Model.ModelName, analysis.ModelName);
    }

    [Fact]
    public async Task ItemHistory_IsPaged_AndEveryPageKnowsTheNewValues()
    {
        var item = await AddItemAsync();
        for (var i = 1; i <= 7; i++)
        {
            await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text($"T{i}")));
        }

        List<string?> shown = [];
        List<int> sizes = [];
        long? before = null;
        do
        {
            var page = await HistoryAsync(item, before, 3);
            sizes.Add(page.Entries.Count);
            shown.AddRange(page.Entries.Select(entry => entry.Values.Single().After?.Value?.Text));
            before = page.Next;
        }
        while (before is not null);

        Assert.Equal([3, 3, 1], sizes);
        Assert.Equal(["T7", "T6", "T5", "T4", "T3", "T2", "T1"], shown);
        Assert.Empty((await HistoryAsync((await AddItemsWithOffsetAsync(50))[0])).Entries);
    }

    [Fact]
    public async Task ItemHistory_MarksWhatTheItemShowsNow_AsCurrent()
    {
        var item = await AddItemAsync();
        foreach (var title in new[] { "A", "B", "A" })
        {
            await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text(title)));
        }

        var states = (await HistoryAsync(item)).Entries.Select(entry => entry.Values.Single().Restore);

        Assert.Equal([HistoryRestoreState.Available, HistoryRestoreState.Current, HistoryRestoreState.Available], states);
    }

    [Fact]
    public async Task Restore_OfAField_ThatTheAiStillGives_FollowsItAgain_AndItsUndoPutsTheEditBack()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", []);
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("Murka")));
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("Murka asleep")));
        var entry = (await HistoryAsync(item)).Entries[1];

        var preview = await PreviewAsync(item, entry, HistoryRestoreTarget.Of(Title));
        var value = Assert.Single(preview!.Values);
        Assert.Equal((new MetadataState(MetadataChangeSource.Edited, Text("Murka asleep")), new MetadataState(MetadataChangeSource.AI, Text("Sofa")), true), (value.Now, value.After, value.ChangedSince));
        Assert.Equal((1, 0, entry.ChangedAt), (preview.ChangedSince, preview.Unavailable, preview.ChangedAt));
        Assert.Equal("Murka asleep", (await GetAsync(item)).GetEffectiveValue(DescriptiveField.Title)?.Value.Text);

        var publisher = new FakePublisher();
        var result = await new RestoreFromHistoryHandlers(new TestSession(bed.Library), publisher)
            .Handle(new RestoreFromHistoryCommand(item.Id, entry.Operation.OperationId, HistoryRestoreTarget.Of(Title)), Token);

        Assert.Equal([Title], result!.Keys);
        var changed = Assert.Single(publisher.Of<ItemsMetadataChanged>());
        Assert.Equal((ItemMetadataChange.Fields, DescriptiveField.Title), (changed.Change, Assert.Single(changed.Fields)));
        Assert.Equal((MetadataSource.AI, "Sofa"), Shown(await GetAsync(item)));
        var newest = (await HistoryAsync(item)).Entries[0];
        Assert.Equal((MetadataOperationKind.Restore, result.OperationId), (newest.Operation.Kind, newest.Operation.OperationId));

        await bed.ReopenAsync();
        await bed.Library.MetadataHistory.UndoAsync(result.OperationId, cancellationToken: Token);
        Assert.Equal((MetadataSource.User, "Murka asleep"), Shown(await GetAsync(item)));
    }

    [Fact]
    public async Task Restore_OfAField_ThatTheAiNoLongerGives_BecomesTheUsersOwn_AlsoWhenItWasEmpty()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", []);
        await AnalyzeAsync(item, "Couch", [], description: "New");
        var entry = (await HistoryAsync(item)).Entries[0];

        var result = await RestoreAsync(item, entry, HistoryRestoreTarget.All);

        Assert.Equal(2, result!.Keys.Count);
        var metadata = await GetAsync(item);
        Assert.Equal((MetadataSource.User, "Sofa"), Shown(metadata));
        Assert.Equal(string.Empty, metadata.GetEffectiveValue(DescriptiveField.Description)?.Value.Text);
    }

    [Fact]
    public async Task Restore_OfTags_TouchesOnlyTheTagsOfTheChange()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat]);
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("Mine")), new MetadataEdit.AddTag("dog"), new MetadataEdit.RejectTag(Cat));
        await EditAsync([item], new MetadataEdit.AddTag("trip"));
        var entry = (await HistoryAsync(item)).Entries[1];

        await RestoreAsync(item, entry, HistoryRestoreTarget.Tags);

        var metadata = await GetAsync(item);
        Assert.Equal(["cat", "trip"], metadata.GetEffectiveTags().Select(tag => tag.Tag.Value).Order());
        Assert.Equal(MetadataSource.AI, metadata.GetEffectiveTags().Single(tag => tag.Tag == Cat).Source);
        Assert.Empty(metadata.Rejections);
        Assert.Equal("Mine", Shown(metadata).Text);
    }

    [Fact]
    public async Task Restore_OfATagOperation_PutsTheAiTagBack_AndItsUndoMergesAgain()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat]);
        await MergeAsync([item], Cat, Dog);
        var entry = (await HistoryAsync(item)).Entries[0];
        Assert.Equal("dog", entry.Operation.Detail?.NewName);

        var preview = await PreviewAsync(item, entry, HistoryRestoreTarget.Tags);
        Assert.Equal(2, preview!.Values.Count);
        var result = await RestoreAsync(item, entry, HistoryRestoreTarget.All);

        var metadata = await GetAsync(item);
        Assert.Equal((Cat, MetadataSource.AI), (Assert.Single(metadata.GetEffectiveTags()).Tag, metadata.GetEffectiveTags()[0].Source));
        Assert.Empty(metadata.Rejections);

        await bed.Library.MetadataHistory.UndoAsync(result!.OperationId, cancellationToken: Token);
        metadata = await GetAsync(item);
        Assert.Equal((Dog, MetadataSource.AI), (Assert.Single(metadata.GetEffectiveTags()).Tag, metadata.GetEffectiveTags()[0].Source));
    }

    [Fact]
    public async Task Restore_OfATagOperation_WhoseRunIsGone_GivesTheTagToTheUser()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat]);
        await MergeAsync([item], Cat, Dog);
        var entry = (await HistoryAsync(item)).Entries[0];
        await bed.Library.Metadata.RemoveAiResultsAsync([item.Id], new MetadataOperation(MetadataOperationKind.AiResultsRemoved), Token);

        await RestoreAsync(item, entry, HistoryRestoreTarget.All);

        var tag = Assert.Single((await GetAsync(item)).GetEffectiveTags());
        Assert.Equal((Cat, MetadataSource.User), (tag.Tag, tag.Source));
    }

    [Fact]
    public async Task Restore_OfATagOperation_AfterAnAnalysisWithNeitherTag_GivesTheTagToTheUser()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat]);
        await MergeAsync([item], Cat, Dog);
        var entry = (await HistoryAsync(item)).Entries[0];
        await AnalyzeAsync(item, "Sofa", []);

        await RestoreAsync(item, entry, HistoryRestoreTarget.All);

        var tag = Assert.Single((await GetAsync(item)).GetEffectiveTags());
        Assert.Equal((Cat, MetadataSource.User), (tag.Tag, tag.Source));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreAndUndo_OfAMergeIntoATagTheItemHad_CreditNoAnalysisThatFoundNeither(bool undo)
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat, Dog]);
        var operation = await MergeAsync([item], Cat, Dog);
        var entry = (await HistoryAsync(item)).Entries[0];
        await AnalyzeAsync(item, "Sofa", []);

        if (undo)
        {
            await bed.Library.MetadataHistory.UndoAsync(operation, cancellationToken: Token);
        }
        else
        {
            await RestoreAsync(item, entry, HistoryRestoreTarget.All);
        }

        // The user asked for the tag only with the restore.
        var tags = (await GetAsync(item)).GetEffectiveTags().Select(tag => (tag.Tag, tag.Source));
        Assert.Equal(undo ? [] : [(Cat, MetadataSource.User)], tags);
    }

    [Fact]
    public async Task Restore_OfAMerge_WhoseTagWasRejectedSince_LeavesTheOldTagToTheAnalysisThatFoundIt()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat]);
        await MergeAsync([item], Cat, Dog);
        var entry = (await HistoryAsync(item)).Entries[0];
        await AnalyzeAsync(item, "Sofa", [Dog]);
        await ChangeAsync(item, MetadataOperationKind.Edit, metadata => metadata.RejectTag(Dog, bed.Clock.Tick()));

        await RestoreAsync(item, entry, HistoryRestoreTarget.All);

        var tag = Assert.Single((await GetAsync(item)).GetEffectiveTags());
        Assert.Equal((Cat, MetadataSource.AI), (tag.Tag, tag.Source));
    }

    [Fact]
    public async Task Restore_OfADeletion_WithARejectedTag_LeavesTheOtherTagToTheAnalysis()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", [Cat, Dog]);
        await ChangeAsync(item, MetadataOperationKind.Edit, metadata => metadata.RejectTag(Dog, bed.Clock.Tick()));
        await ChangeAsync(item, MetadataOperationKind.TagDelete, metadata => metadata.DeleteTags([Cat, Dog]));
        var entry = (await HistoryAsync(item)).Entries[0];
        await AnalyzeAsync(item, "Sofa", []);

        await RestoreAsync(item, entry, HistoryRestoreTarget.All);

        var tag = Assert.Single((await GetAsync(item)).GetEffectiveTags());
        Assert.Equal((Cat, MetadataSource.AI), (tag.Tag, tag.Source));
    }

    [Fact]
    public async Task Restore_OfAnItemThatIsHiddenBehindAPictureByNow_IsRefused_AndNamesThePicture()
    {
        var items = await AddItemsAsync(2);
        var (raw, picture) = (items[0], items[1]);
        await EditAsync([raw], Set("Old"));
        await EditAsync([raw], Set("New"));
        var entry = (await HistoryAsync(raw)).Entries[0];
        await using (var db = await ContextAsync())
        {
            db.ItemPairs.Add(new ItemPair(raw.Id, picture.Id, bed.Clock.GetUtcNow()));
            await db.SaveChangesAsync(Token);
        }

        var result = await RestoreAsync(raw, entry, HistoryRestoreTarget.All);

        Assert.Equal((picture.Id, 0), (result!.HiddenBehind, result.Keys.Count));
        Assert.Equal("New", Shown(await GetAsync(raw)).Text);
        Assert.Null(Shown(await GetAsync(picture)).Text);
        Assert.Empty(await OperationsAsync(MetadataOperationKind.Restore));
    }

    [Fact]
    public async Task Restore_WithNothingToChange_OrAnUnknownEntry_WritesNothing()
    {
        var item = await AddItemAsync();
        await AnalyzeAsync(item, "Sofa", []);
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("A")));
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("B")));
        await EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, Text("A")));
        var entries = (await HistoryAsync(item)).Entries;

        Assert.Empty((await RestoreAsync(item, entries[1], HistoryRestoreTarget.All))!.Keys);
        Assert.Empty((await RestoreAsync(item, entries[^1], HistoryRestoreTarget.All))!.Keys);
        Assert.Null(await bed.Library.MetadataHistory.RestoreAsync(item.Id, Id<MetadataOperation>.New(), HistoryRestoreTarget.All, Token));
        Assert.Null(await bed.Library.MetadataHistory.PreviewRestoreAsync(Id<MediaItem>.New(), entries[1].Operation.OperationId, HistoryRestoreTarget.All, Token));
        Assert.Empty(await OperationsAsync(MetadataOperationKind.Restore));
    }

    private static (MetadataSource? Source, string? Text) Shown(ItemMetadata metadata)
    {
        var title = metadata.GetEffectiveValue(DescriptiveField.Title);
        return (title?.Source, title?.Value.Text);
    }

    private async Task<ItemMetadata> GetAsync(MediaItem item) => (await bed.Library.Metadata.GetManyAsync([item.Id], Token))[item.Id];

    private Task<ItemHistoryPage> HistoryAsync(MediaItem item, long? before = null, int limit = 50) =>
        new GetItemHistoryQueryHandler(new TestSession(bed.Library)).Handle(new GetItemHistoryQuery(item.Id, before, limit), Token);

    private Task<HistoryRestorePreview?> PreviewAsync(MediaItem item, ItemHistoryEntry entry, HistoryRestoreTarget target) =>
        bed.Library.MetadataHistory.PreviewRestoreAsync(item.Id, entry.Operation.OperationId, target, Token);

    private Task<HistoryRestoreResult?> RestoreAsync(MediaItem item, ItemHistoryEntry entry, HistoryRestoreTarget target) =>
        bed.Library.MetadataHistory.RestoreAsync(item.Id, entry.Operation.OperationId, target, Token);

    private Task ChangeAsync(MediaItem item, MetadataOperationKind kind, Action<ItemMetadata> change) => bed.Library.Metadata.UpdateManyAsync(
        [item.Id],
        new MetadataOperation(kind),
        metadata =>
        {
            change(metadata);
            return true;
        },
        cancellationToken: Token);

    private async Task<IReadOnlyList<MediaItem>> AddItemsWithOffsetAsync(int number)
    {
        var item = bed.NewItem(number);
        await bed.Library.Items.AddRangeAsync([item], Token);
        return [item];
    }
}

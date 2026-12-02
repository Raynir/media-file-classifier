using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using MediaFileClassifier.Infrastructure.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for <see cref="MediaItemRepository"/>, <see cref="FolderRepository"/> and
/// <see cref="ModelRegistrationRepository"/> against a real library database (E01-S03-T06).
/// </summary>
public sealed class MediaItemRepositoryTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task AddAsync_ThenGetAsync_ReturnsEqualItem()
    {
        var item = bed.NewItem(7);

        await bed.Library.Items.AddAsync(item, Token);
        var loaded = await bed.Library.Items.GetAsync(item.Id, Token);

        Assert.NotNull(loaded);
        Assert.Equivalent(item, loaded);
    }

    [Fact]
    public async Task UpdateFilesAsync_ItemsThatSwapPaths_AreStoredAtTheirNewPaths()
    {
        var (a, b, c) = (bed.NewItem(1), bed.NewItem(2), bed.NewItem(3));
        await bed.Library.Items.AddRangeAsync([a, b, c], Token);
        var (pathA, pathB) = (a.Path, b.Path);

        // A and B swap; C moves to a free path and is written on its own.
        a.Relocate(a.FolderId, pathB);
        b.Relocate(b.FolderId, pathA);
        c.Relocate(c.FolderId, RelativePath.From("other/IMG_00003.jpg"));
        await bed.Library.Items.UpdateFilesAsync([a, b, c], Token);

        Assert.Equal(b.Id, (await bed.Library.Items.FindByPathAsync(bed.Folder.Id, pathA, Token))?.Id);
        Assert.Equal(a.Id, (await bed.Library.Items.FindByPathAsync(bed.Folder.Id, pathB, Token))?.Id);
        Assert.Equal("other/IMG_00003.jpg", (await bed.Library.Items.GetAsync(c.Id, Token))!.Path.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateFilesAsync_UserEditMadeAfterTheRead_IsKept(bool swap)
    {
        // A stage read the items, then the user marked them (MFC-1053); the swap goes through the parked-path write.
        var (a, b) = (bed.NewItem(1), bed.NewItem(2));
        await bed.Library.Items.AddRangeAsync([a, b], Token);
        var (pathA, pathB) = (a.Path, b.Path);
        await bed.Library.Items.SetFavoriteAsync([a.Id, b.Id], true, LibraryTestBed.Start, Token);

        a.Relocate(a.FolderId, swap ? pathB : RelativePath.From("moved/a.jpg"));
        b.Relocate(b.FolderId, swap ? pathA : RelativePath.From("moved/b.jpg"));
        a.ChangeStatus(MediaItemStatus.Missing, LibraryTestBed.Start);
        await bed.Library.Items.UpdateFilesAsync([a, b], Token);

        var (storedA, storedB) = ((await bed.Library.Items.GetAsync(a.Id, Token))!, (await bed.Library.Items.GetAsync(b.Id, Token))!);
        Assert.True(storedA.IsFavorite && storedB.IsFavorite);
        Assert.Equal(LibraryTestBed.Start, storedA.FavoriteChangedAt);
        Assert.Equal(MediaItemStatus.Missing, storedA.Status);
        Assert.Equal(swap ? pathB : RelativePath.From("moved/a.jpg"), storedA.Path);
    }

    [Fact]
    public async Task UpdateFilesAsync_ItemExcludedAfterTheRead_StaysExcludedAndFollowsItsFile()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        await bed.Library.Items.ExcludeAsync([item.Id], "Removed by the user", LibraryTestBed.Start, Token);

        item.Relocate(item.FolderId, RelativePath.From("moved/a.jpg"));
        item.ChangeStatus(MediaItemStatus.Missing, LibraryTestBed.Start);
        await bed.Library.Items.UpdateFilesAsync([item], Token);

        var stored = (await bed.Library.Items.GetAsync(item.Id, Token))!;
        Assert.Equal((MediaItemStatus.Excluded, "Removed by the user"), (stored.Status, stored.StatusReason));
        Assert.Equal("moved/a.jpg", stored.Path.Value);
    }

    [Fact]
    public async Task UpdateFilesAsync_ItemRestoredWhileItsExcludedCopyMoves_KeepsTheRestore()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        await bed.Library.Items.ExcludeAsync([item.Id], "Removed by the user", LibraryTestBed.Start, Token);
        var excluded = (await bed.Library.Items.GetAsync(item.Id, Token))!;
        var restored = (await bed.Library.Items.GetAsync(item.Id, Token))!;
        restored.ChangeExclusionReason("Restore requested by the user.");
        await bed.Library.Items.UpdateRangeAsync([restored], Token);

        excluded.Relocate(excluded.FolderId, RelativePath.From("moved/a.jpg"));
        await bed.Library.Items.UpdateFilesAsync([excluded], Token);

        var stored = (await bed.Library.Items.GetAsync(item.Id, Token))!;
        Assert.Equal(("Restore requested by the user.", "moved/a.jpg"), (stored.StatusReason, stored.Path.Value));
    }

    [Fact]
    public async Task UpdateFilesAsync_ItemDeletedAfterTheRead_IsSkippedAndTheOthersWritten()
    {
        var (a, b) = (bed.NewItem(1), bed.NewItem(2));
        await bed.Library.Items.AddRangeAsync([a, b], Token);
        await bed.Library.Items.DeleteAsync(a.Id, Token);

        a.ChangeStatus(MediaItemStatus.Missing, LibraryTestBed.Start);
        b.ChangeStatus(MediaItemStatus.Missing, LibraryTestBed.Start);
        await bed.Library.Items.UpdateFilesAsync([a, b], Token);

        Assert.Null(await bed.Library.Items.GetAsync(a.Id, Token));
        Assert.Equal(MediaItemStatus.Missing, (await bed.Library.Items.GetAsync(b.Id, Token))!.Status);
    }

    [Fact]
    public async Task UpdateAsyncWithMetadata_FavoriteSetAfterTheRead_IsKept()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        await bed.Library.Items.SetFavoriteAsync([item.Id], true, LibraryTestBed.Start, Token);

        await bed.Library.Items.UpdateAsync(item, new TechnicalMetadata { ItemId = item.Id, Width = 640, ExtractedAt = LibraryTestBed.Start }, Token);

        Assert.True((await bed.Library.Items.GetAsync(item.Id, Token))!.IsFavorite);
    }

    [Fact]
    public async Task GetUnderAsync_ReturnsTheItemsUnderThePathIgnoringCase_WhateverTheirStatus()
    {
        var items = new[] { "Trip/a.jpg", "trip/sub/b.jpg", "trip.jpg", "trips/c.jpg", "other/trip/d.jpg" }
            .Select((path, index) =>
            {
                var item = bed.NewItem(index + 1);
                item.Relocate(item.FolderId, RelativePath.From(path));
                return item;
            })
            .ToList();
        await bed.Library.Items.AddRangeAsync(items, Token);
        await bed.Library.Items.ExcludeAsync([items[1].Id], "Removed by the user", LibraryTestBed.Start, Token);

        var under = await bed.Library.Items.GetUnderAsync(bed.Folder.Id, RelativePath.From("trip"), Token);

        Assert.Equal(["Trip/a.jpg", "trip/sub/b.jpg"], under.Select(item => item.Path.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task UpdateFilesAsync_ChainOfMovesWrittenFirstToLast_IsStored()
    {
        var (a, b, c) = (bed.NewItem(1), bed.NewItem(2), bed.NewItem(3));
        await bed.Library.Items.AddRangeAsync([a, b, c], Token);
        var (pathA, pathB, pathC) = (a.Path, b.Path, c.Path);

        // A takes B's path and B takes C's, while C goes to a free path.
        a.Relocate(a.FolderId, pathB);
        b.Relocate(b.FolderId, pathC);
        c.Relocate(c.FolderId, RelativePath.From("free.jpg"));
        await bed.Library.Items.UpdateFilesAsync([a, b, c], Token);

        Assert.Equal(a.Id, (await bed.Library.Items.FindByPathAsync(bed.Folder.Id, pathB, Token))?.Id);
        Assert.Equal(b.Id, (await bed.Library.Items.FindByPathAsync(bed.Folder.Id, pathC, Token))?.Id);
        Assert.Equal(c.Id, (await bed.Library.Items.FindByPathAsync(bed.Folder.Id, RelativePath.From("free.jpg"), Token))?.Id);
        Assert.Null(await bed.Library.Items.FindByPathAsync(bed.Folder.Id, pathA, Token));
    }

    [Fact]
    public async Task UpdateFilesAsync_PathOfAnItemThatStays_FailsWithoutMovingAnything()
    {
        var (a, b) = (bed.NewItem(1), bed.NewItem(2));
        await bed.Library.Items.AddRangeAsync([a, b], Token);
        var (pathA, pathB) = (a.Path, b.Path);

        b.Relocate(b.FolderId, pathA);

        await Assert.ThrowsAsync<DbUpdateException>(() => bed.Library.Items.UpdateFilesAsync([b], Token));
        Assert.Equal(a.Id, (await bed.Library.Items.FindByPathAsync(bed.Folder.Id, pathA, Token))?.Id);
        Assert.Equal(b.Id, (await bed.Library.Items.FindByPathAsync(bed.Folder.Id, pathB, Token))?.Id);
    }

    [Fact]
    public async Task Changed_ListenerThatThrows_DoesNotFailTheWrite_AndTheOthersStillHearIt()
    {
        // MFC-1002: listeners run on the writing job's thread, so one that threw failed the import that added the items.
        var heard = 0;
        bed.Library.Items.Changed += (_, _) => throw new ArgumentException("Simulated listener failure.");
        bed.Library.Items.Changed += (_, _) => heard++;

        await bed.Library.Items.AddRangeAsync([bed.NewItem(1), bed.NewItem(2)], Token);

        Assert.Equal(1, heard);
        Assert.Equal(2, await bed.Library.Items.CountAsync(Token));
    }

    [Fact]
    public async Task Changed_ListenerThatThrows_IsLoggedOnce()
    {
        var loggers = new RecordingLoggerFactory();
        await using var logged = await LibraryTestBed.CreateAsync(loggers);
        var failure = new ArgumentException("Simulated listener failure.");
        logged.Library.Items.Changed += (_, _) => throw failure;

        await logged.Library.Items.AddAsync(logged.NewItem(1), Token);
        await logged.Library.Items.AddAsync(logged.NewItem(2), Token);

        // Once: a listener that fails on every change mustn't log an error per import batch.
        var error = Assert.Single(loggers.Errors);
        Assert.Equal(typeof(MediaItemRepository).FullName, error.Category);
        Assert.Same(failure, error.Exception);
    }

    [Fact]
    public async Task GetAsync_UnknownId_ReturnsNull()
    {
        Assert.Null(await bed.Library.Items.GetAsync(Id<MediaItem>.New(), Token));
    }

    [Fact]
    public async Task FindByPathAsync_FindsItemInFolder()
    {
        var item = bed.NewItem(3);
        await bed.Library.Items.AddAsync(item, Token);

        var found = await bed.Library.Items.FindByPathAsync(bed.Folder.Id, RelativePath.From("album/IMG_00003.jpg"), Token);

        Assert.Equal(item.Id, found?.Id);
        Assert.Null(await bed.Library.Items.FindByPathAsync(bed.Folder.Id, RelativePath.From("album/other.jpg"), Token));
    }

    [Fact]
    public async Task AddAsync_SamePathTwice_Fails()
    {
        await bed.Library.Items.AddAsync(bed.NewItem(1), Token);

        await Assert.ThrowsAsync<DbUpdateException>(() => bed.Library.Items.AddAsync(bed.NewItem(1), Token));
    }

    [Fact]
    public async Task AddRangeAsync_StoresEveryItemAcrossBatches()
    {
        var items = Enumerable.Range(0, (MediaItemRepository.BatchSize * 2) + 37).Select(bed.NewItem).ToList();

        await bed.Library.Items.AddRangeAsync(items, Token);

        Assert.Equal(items.Count, await bed.Library.Items.CountAsync(Token));
    }

    [Fact]
    public async Task GetPageAsync_PagesInIdOrder()
    {
        var items = Enumerable.Range(0, 30).Select(bed.NewItem).ToList();
        await bed.Library.Items.AddRangeAsync(items, Token);

        var page = await bed.Library.Items.GetPageAsync(10, 5, Token);

        var expected = items.Select(item => item.Id.ToString()).Order(StringComparer.Ordinal).Skip(10).Take(5);
        Assert.Equal(expected, page.Select(item => item.Id.ToString()));
    }

    [Fact]
    public async Task UpdateAsync_StoresChanges()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);

        item.ChangeStatus(MediaItemStatus.Pending, bed.Clock.Tick());
        item.SetFavorite(true, bed.Clock.Tick());
        item.SetHashes(new FileHashes { Fingerprint = 1, ContentHash = 2, PerceptualHash = 3 });
        item.Relocate(bed.Folder.Id, RelativePath.From("moved/IMG_00001.jpg"));
        await bed.Library.Items.UpdateAsync(item, Token);

        Assert.Equivalent(item, await bed.Library.Items.GetAsync(item.Id, Token));
    }

    [Fact]
    public async Task UpdateAsync_AndUpdateRangeAsync_LeaveTheStoredReviewState()
    {
        // A stage that loaded the item before it was reviewed must not undo the review (E08-S01).
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        var reviewedAt = bed.Clock.Tick();
        await bed.Library.Items.SetReviewAsync([item.Id], ReviewOutcome.Edited, reviewedAt, Token);

        item.ChangeStatus(MediaItemStatus.Pending, bed.Clock.Tick());
        await bed.Library.Items.UpdateAsync(item, Token);
        await bed.Library.Items.UpdateRangeAsync([item], Token);

        var stored = await bed.Library.Items.GetAsync(item.Id, Token);
        Assert.NotNull(stored);
        Assert.Equal(MediaItemStatus.Pending, stored.Status);
        Assert.Equal(ReviewStatus.Reviewed, stored.ReviewStatus);
        Assert.Equal(ReviewOutcome.Edited, stored.ReviewOutcome);
        Assert.Equal(reviewedAt, stored.ReviewStatusChangedAt);
    }

    [Fact]
    public async Task SetReviewAsync_ChangesOnlyItemsWithAnotherState()
    {
        var first = bed.NewItem(1);
        var second = bed.NewItem(2);
        await bed.Library.Items.AddRangeAsync([first, second], Token);
        var acceptedAt = bed.Clock.Tick();
        await bed.Library.Items.SetReviewAsync([first.Id], ReviewOutcome.Accepted, acceptedAt, Token);

        var changed = await bed.Library.Items.SetReviewAsync([first.Id, second.Id, Id<MediaItem>.New()], ReviewOutcome.Accepted, bed.Clock.Tick(), Token);
        var rejectedAt = bed.Clock.Tick();
        var rejected = await bed.Library.Items.SetReviewAsync([first.Id], ReviewOutcome.Rejected, rejectedAt, Token);
        var unreviewedAt = bed.Clock.Tick();
        var unreviewed = await bed.Library.Items.SetReviewAsync([first.Id, first.Id], null, unreviewedAt, Token);

        Assert.Equal([second.Id], changed);
        Assert.Equal([first.Id], rejected);
        Assert.Equal([first.Id], unreviewed);
        var stored = await bed.Library.Items.GetAsync(first.Id, Token);
        Assert.NotNull(stored);
        Assert.Equal(ReviewStatus.Unreviewed, stored.ReviewStatus);
        Assert.Null(stored.ReviewOutcome);
        Assert.Equal(unreviewedAt, stored.ReviewStatusChangedAt);
        Assert.Empty(await bed.Library.Items.SetReviewAsync([first.Id], null, bed.Clock.Tick(), Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => bed.Library.Items.SetReviewAsync([first.Id], (ReviewOutcome)9, bed.Clock.Tick(), Token));
    }

    [Fact]
    public async Task DeleteAsync_RemovesItem()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);

        Assert.True(await bed.Library.Items.DeleteAsync(item.Id, Token));
        Assert.False(await bed.Library.Items.DeleteAsync(item.Id, Token));
        Assert.Null(await bed.Library.Items.GetAsync(item.Id, Token));
    }

    [Fact]
    public async Task Folders_UpdateAsync_StoresRulesAndRelink()
    {
        var folder = await bed.Library.Folders.GetAsync(bed.Folder.Id, Token);
        Assert.NotNull(folder);
        folder.ChangeRules(new FolderRules { IncludeSubfolders = false, ExcludePatterns = ["**/.thumbnails/**"], IncludeHidden = true, IncludeCloudPlaceholders = true });
        folder.Relink(@"E:\Photos", @"E:\Photos", bed.Clock.Tick());
        folder.MarkOffline(bed.Clock.Tick());

        await bed.Library.Folders.UpdateAsync(folder, Token);

        var loaded = Assert.Single(await bed.Library.Folders.GetAllAsync(Token));
        Assert.Equivalent(folder, loaded);
    }

    [Fact]
    public async Task GetFileStatesAsync_ReturnsTheFolderItemsFileFacts()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        var otherFolder = IndexedFolder.Create(bed.Library.Library.Id, @"E:\Other", @"E:\Other", bed.Clock.Tick());
        await bed.Library.Folders.AddAsync(otherFolder, Token);
        await bed.Library.Items.AddAsync(
            MediaItem.Discover(otherFolder.Id, item.Path, MediaType.Image, 1, bed.Clock.Tick(), bed.Clock.Tick(), null, bed.Clock.Tick()),
            Token);

        var states = await bed.Library.Items.GetFileStatesAsync(bed.Folder.Id, Token);

        Assert.Equal([new MediaItemFileState(item.Path, item.SizeBytes, item.FileModifiedAt)], states);
    }

    [Fact]
    public async Task GetByStatusAsync_FiltersByStatusAndFolder()
    {
        var other = IndexedFolder.Create(bed.Library.Library.Id, @"E:\Other", @"E:\Other", LibraryTestBed.Start);
        await bed.Library.Folders.AddAsync(other, Token);
        var discovered = bed.NewItem(1);
        var pending = bed.NewItem(2);
        pending.ChangeStatus(MediaItemStatus.Pending, LibraryTestBed.Start);
        var elsewhere = MediaItem.Discover(other.Id, RelativePath.From("a.jpg"), MediaType.Image, 1, LibraryTestBed.Start, LibraryTestBed.Start, null, LibraryTestBed.Start);
        await bed.Library.Items.AddRangeAsync([discovered, pending, elsewhere], Token);

        var inFolder = await bed.Library.Items.GetByStatusAsync(MediaItemStatus.Discovered, bed.Folder.Id, Token);
        var everywhere = await bed.Library.Items.GetByStatusAsync(MediaItemStatus.Discovered, cancellationToken: Token);

        Assert.Equal([discovered.Id], inFolder.Select(item => item.Id));
        Assert.Equal(new[] { discovered.Id, elsewhere.Id }.Select(id => id.ToString()).Order(StringComparer.Ordinal), everywhere.Select(item => item.Id.ToString()));
    }

    [Fact]
    public async Task GetExactDuplicatesAsync_GroupsItemsThatShareAContentHash()
    {
        var items = Enumerable.Range(1, 5).Select(bed.NewItem).ToList();
        UInt128?[] hashes = [10, 10, 20, 10, null];
        for (var i = 0; i < items.Count; i++)
        {
            items[i].SetHashes(items[i].Hashes with { ContentHash = hashes[i] });
        }

        await bed.Library.Items.AddRangeAsync(items, Token);

        var group = Assert.Single(await bed.Library.Items.GetExactDuplicatesAsync(Token));

        Assert.Equal((UInt128)10, group.ContentHash);
        Assert.Equal(new[] { items[0].Id, items[1].Id, items[3].Id }.Select(id => id.ToString()).Order(StringComparer.Ordinal), group.ItemIds.Select(id => id.ToString()));
    }

    [Fact]
    public async Task GetExactDuplicatesAsync_NoSharedHash_ReturnsNothing()
    {
        await bed.Library.Items.AddAsync(bed.NewItem(1), Token);

        Assert.Empty(await bed.Library.Items.GetExactDuplicatesAsync(Token));
    }

    [Fact]
    public async Task UpdateAsync_WithMetadata_StoresBothAndReplacesOlderMetadata()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        Assert.Null(await bed.Library.Items.GetTechnicalMetadataAsync(item.Id, Token));

        item.ChangeStatus(MediaItemStatus.Pending, LibraryTestBed.Start);
        await bed.Library.Items.UpdateAsync(item, new TechnicalMetadata { ItemId = item.Id, Width = 640, ExtractedAt = LibraryTestBed.Start }, Token);
        await bed.Library.Items.UpdateAsync(
            item,
            new TechnicalMetadata { ItemId = item.Id, Width = 800, Warnings = [new ExtractionWarning("ThumbnailFailed", "bad")], ExtractedAt = LibraryTestBed.Start },
            Token);

        Assert.Equal(MediaItemStatus.Pending, (await bed.Library.Items.GetAsync(item.Id, Token))!.Status);
        var stored = await bed.Library.Items.GetTechnicalMetadataAsync(item.Id, Token);
        Assert.Equal(800, stored!.Width);
        Assert.Equal([new ExtractionWarning("ThumbnailFailed", "bad")], stored.Warnings);
        await Assert.ThrowsAsync<ArgumentException>(() => bed.Library.Items.UpdateAsync(item, new TechnicalMetadata { ItemId = Id<MediaItem>.New(), ExtractedAt = LibraryTestBed.Start }, Token));
    }

    [Fact]
    public async Task UpdateAsync_FailedItem_StoresTheErrorUntilTheStatusChanges()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);

        item.MarkFailed(new MediaItemError("import.media", nameof(IOException), IsPermanent: false), "Locked", LibraryTestBed.Start);
        await bed.Library.Items.UpdateAsync(item, Token);
        var failed = await bed.Library.Items.GetAsync(item.Id, Token);
        var storedError = failed!.Error;
        failed.ChangeStatus(MediaItemStatus.Pending, LibraryTestBed.Start);
        await bed.Library.Items.UpdateAsync(failed, Token);

        Assert.Equal(new MediaItemError("import.media", nameof(IOException), false), storedError);
        Assert.Equal("Locked", item.StatusReason);
        Assert.Null((await bed.Library.Items.GetAsync(item.Id, Token))!.Error);
    }

    [Fact]
    public void FolderRules_StoredBeforeHiddenSetting_ReadAsDefaults()
    {
        var converter = new FolderRulesConverter();

        var rules = (FolderRules)converter.ConvertFromProvider("""{"includeSubfolders":true,"includePatterns":[],"excludePatterns":["raw"]}""")!;

        Assert.False(rules.IncludeHidden);
        Assert.False(rules.IncludeCloudPlaceholders);
        Assert.Equal(["raw"], rules.ExcludePatterns);
    }

    [Fact]
    public async Task Models_GetAllAsync_ReturnsRegistrationsInOrder()
    {
        var second = ModelRegistration.Create("local", "qwen-vl", "2.5", "abc", null, bed.Clock.Tick());
        await bed.Library.Models.AddAsync(second, Token);

        var models = await bed.Library.Models.GetAllAsync(Token);

        Assert.Equal([bed.Model.Id, second.Id], models.Select(model => model.Id));
    }
}

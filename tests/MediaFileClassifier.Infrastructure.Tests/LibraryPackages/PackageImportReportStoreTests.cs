using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// The stored report of the last metadata import (library schema 32, E07-S09, D935).
/// </summary>
public sealed class PackageImportReportStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = LibraryTestBed.Start;
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IPackageImportReportStore Store => bed.Library.ImportReport;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task UpgradeFrom31_AddsAnEmptyReport()
    {
        await bed.Library.DisposeAsync();
        await using (var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            var migrations = db.Database.GetMigrations().ToList();
            await db.GetService<IMigrator>().MigrateAsync(migrations[30], cancellationToken: Token);
        }

        bed.ReleaseConnections();
        await bed.OpenAgainAsync();

        Assert.Equal(Library.CurrentSchemaVersion, bed.Library.Library.SchemaVersion);
        Assert.Null(await Store.GetAsync(Token));
        var item = Item(1, PackageMatchOutcome.Matched);
        var conflict = Conflict(item) with
        {
            Kind = PackageConflictKind.Tag,
            Tag = TagName.From("zzyzx"),
            IncomingFlag = true,
            IncomingOtherForm = "зызыкс",
            IncomingIsOtherFormDerived = true,
        };
        await Store.ReplaceAsync(Report([item], [Match(item)], [conflict]), Token);
        Assert.Equal(1, (await Store.GetAsync(Token))!.MatchedCount);
        Assert.Equal(conflict, (await Store.GetConflictsAsync(Token)).Single() with { Id = 0 });
    }

    [Fact]
    public async Task Report_IsReadBackAfterReopening()
    {
        var item = Item(1, PackageMatchOutcome.Matched) with { Kind = PackageMatchKind.ContentHash };
        var match = Match(item) with
        {
            Changes = PackageItemChangeKinds.UserValues | PackageItemChangeKinds.Tags | PackageItemChangeKinds.ReturnedToReview,
            Fields = [DescriptiveField.Title, DescriptiveField.Description],
            TagsAdded = 3,
            CollectionsAdded = 1,
        };
        var value = Conflict(item) with
        {
            Kind = PackageConflictKind.UserValue,
            Field = DescriptiveField.Description,
            Incoming = FieldValue.FromText("Sunset at the beach"),
            IncomingChangedAt = T0.AddDays(-3),
        };
        var tag = Conflict(item) with { Kind = PackageConflictKind.Tag, Tag = TagName.From("beach"), IncomingFlag = false };
        var formTag = Conflict(item) with
        {
            Kind = PackageConflictKind.Tag,
            Tag = TagName.From("zzyzx"),
            IncomingFlag = true,
            IncomingOtherForm = "зызыкс",
            IncomingIsOtherFormDerived = false,
        };
        var review = Conflict(item) with { Kind = PackageConflictKind.ReviewStatus, IncomingFlag = true, IncomingOutcome = ReviewOutcome.Accepted };
        var report = Report([item], [match], [value, tag, formTag, review]);
        await Store.ReplaceAsync(report, Token);

        await bed.ReopenAsync();

        var overview = (await Store.GetAsync(Token))!;
        Assert.Equal(report.Import with { Summary = overview.Import.Summary }, overview.Import);
        Assert.Equal(["clip-large 2"], overview.Import.Summary.UnavailableModels);
        Assert.Equal(report.Import.Summary.LibraryData, overview.Import.Summary.LibraryData);
        Assert.Equal((12, 7, "clip 1"), (overview.Import.Summary.SkippedRows, overview.Import.Summary.QueuedToEmbed, overview.Import.Summary.SearchModel));
        Assert.Equal((1, 1, 4), (overview.MatchedCount, overview.ReturnedToReview, overview.OpenConflictCount));
        var entry = Assert.Single(await Store.GetItemsAsync(new PackageImportItemFilter(PackageImportTab.Matched), 0, 10, Token));
        Assert.Equal(item, entry.Item);
        var storedMatch = Assert.Single(entry.Matches);
        Assert.Equal(match.Fields, storedMatch.Fields);
        Assert.Equal(match with { Fields = storedMatch.Fields }, storedMatch);
        var conflicts = await Store.GetConflictsAsync(Token);
        Assert.Equal([value, tag, formTag, review], conflicts.OrderBy(conflict => conflict.Id).Select(conflict => conflict with { Id = 0 }));
        var storedForm = conflicts.Single(conflict => conflict.IncomingOtherForm is not null).ToMergeConflict();
        Assert.Equal(("зызыкс", false), (storedForm.IncomingOtherForm, storedForm.IncomingIsOtherFormDerived));
        Assert.Equal(value, PackageImportConflict.From(conflicts.Single(conflict => conflict.Kind == PackageConflictKind.UserValue).ToMergeConflict()));
    }

    [Fact]
    public async Task ReplaceAsync_RemovesThePreviousReport()
    {
        var old = Item(1, PackageMatchOutcome.Matched);
        await Store.ReplaceAsync(Report([old], [Match(old)], [Conflict(old)]), Token);

        await Store.ReplaceAsync(Report(Item(1, PackageMatchOutcome.Unmatched), Item(2, PackageMatchOutcome.Unmatched)), Token);

        var overview = (await Store.GetAsync(Token))!;
        Assert.Equal((0, 2, 0), (overview.MatchedCount, overview.UnmatchedCount, overview.OpenConflictCount));
        Assert.Empty(await Store.GetConflictsAsync(Token));
        Assert.All(await Store.GetItemsAsync([Item(1, PackageMatchOutcome.Matched).PackageItemId], Token), entry => Assert.Empty(entry.Matches));
    }

    [Fact]
    public async Task ReplaceAsync_WhenItFails_KeepsThePreviousReport()
    {
        await Store.ReplaceAsync(Report(Item(1, PackageMatchOutcome.Unmatched)), Token);
        var twice = Item(2, PackageMatchOutcome.Unmatched);

        await Assert.ThrowsAnyAsync<Exception>(() => Store.ReplaceAsync(Report(twice, twice), Token));

        Assert.Equal(1, (await Store.GetAsync(Token))!.ItemCount);
        Assert.Single(await Store.GetItemsAsync([Item(1, PackageMatchOutcome.Unmatched).PackageItemId], Token));
    }

    [Fact]
    public async Task Items_AreFilteredAndOrderedByTab()
    {
        var changed = Item(1, PackageMatchOutcome.Matched) with { Kind = PackageMatchKind.ContentHash };
        var unchanged = Item(2, PackageMatchOutcome.Matched) with { Kind = PackageMatchKind.Fingerprint };
        var name = Item(3, PackageMatchOutcome.NeedsReview) with { Kind = PackageMatchKind.NameAndMetadata };
        var alike = Item(4, PackageMatchOutcome.NeedsReview) with { Kind = PackageMatchKind.LookAlike, Similarity = 90 };
        var closer = Item(5, PackageMatchOutcome.NeedsReview) with { Kind = PackageMatchKind.LookAlike, Similarity = 98 };
        var missing = Item(6, PackageMatchOutcome.Unmatched) with { Reason = PackageUnmatchedReason.NotFound };
        var folder = Item(7, PackageMatchOutcome.Unmatched) with { Reason = PackageUnmatchedReason.FolderNotInLibrary };
        var unknown = Item(8, PackageMatchOutcome.UnknownType) with { MediaType = null };
        await Store.ReplaceAsync(
            Report(
                [unknown, folder, missing, closer, alike, name, unchanged, changed],
                [Match(changed) with { Changes = PackageItemChangeKinds.Favorite }, Match(unchanged), Match(closer), Match(alike), Match(name)],
                []),
            Token);

        Assert.Equal([changed, unchanged], await ItemsAsync(new(PackageImportTab.Matched)));
        Assert.Equal([changed], await ItemsAsync(new(PackageImportTab.Matched, Changed: true)));
        Assert.Equal([unchanged], await ItemsAsync(new(PackageImportTab.Matched, Changed: false)));
        Assert.Equal([closer, alike, name], await ItemsAsync(new(PackageImportTab.NeedsReview)));
        Assert.Equal([name], await ItemsAsync(new(PackageImportTab.NeedsReview, PackageMatchKind.NameAndMetadata)));
        Assert.Equal([missing, folder], await ItemsAsync(new(PackageImportTab.Unmatched)));
        Assert.Equal([folder], await ItemsAsync(new(PackageImportTab.Unmatched, Reason: PackageUnmatchedReason.FolderNotInLibrary)));
        Assert.Equal([alike], (await Store.GetItemsAsync(new PackageImportItemFilter(PackageImportTab.NeedsReview), 1, 1, Token)).Select(entry => entry.Item));
        Assert.Equal(3, await Store.CountItemsAsync(new PackageImportItemFilter(PackageImportTab.NeedsReview), Token));
        var overview = (await Store.GetAsync(Token))!;
        Assert.Equal((2, 3, 2, 1, 8), (overview.MatchedCount, overview.NeedsReviewCount, overview.UnmatchedCount, overview.UnknownTypeCount, overview.ItemCount));
    }

    [Fact]
    public async Task DecideItems_MovesThemBetweenTabs()
    {
        var merged = Item(1, PackageMatchOutcome.NeedsReview) with { Kind = PackageMatchKind.LookAlike };
        var skipped = Item(2, PackageMatchOutcome.NeedsReview) with { Kind = PackageMatchKind.LookAlike };
        var automatic = Item(3, PackageMatchOutcome.Matched);
        await Store.ReplaceAsync(Report([merged, skipped, automatic], [Match(merged), Match(skipped), Match(automatic)], []), Token);
        var raised = 0;
        Store.Changed += (_, _) => raised++;

        var target = Match(merged).ItemId;
        var change = new PackageItemChange(merged.PackageItemId, target, PackageItemChangeKinds.Tags, [], TagsAdded: 2);
        var conflict = new PackageMergeConflict(target, merged.PackageItemId, PackageConflictKind.Favorite, IncomingFlag: true);
        await Store.DecideItemsAsync([merged.PackageItemId], PackageItemDecision.Merge, T0.AddHours(1), new PackageMergeResult(1, [change], [conflict], 0), Token);
        await Store.DecideItemsAsync([merged.PackageItemId, skipped.PackageItemId, automatic.PackageItemId], PackageItemDecision.Skip, T0.AddHours(2), cancellationToken: Token);

        Assert.Equal(2, raised);
        var entry = (await Store.GetItemsAsync([merged.PackageItemId], Token)).Single();
        Assert.Equal((PackageItemDecision.Merge, T0.AddHours(1)), (entry.Item.Decision, entry.Item.DecidedAt));
        Assert.Equal((PackageItemChangeKinds.Tags, 2), (entry.Matches.Single().Changes, entry.Matches.Single().TagsAdded));
        Assert.Equal(PackageConflictKind.Favorite, (await Store.GetConflictsAsync(Token)).Single().Kind);
        Assert.Equal([merged.PackageItemId, automatic.PackageItemId], (await ItemsAsync(new(PackageImportTab.Matched))).Select(item => item.PackageItemId));
        Assert.Equal([skipped.PackageItemId], (await ItemsAsync(new(PackageImportTab.Unmatched, Skipped: true))).Select(item => item.PackageItemId));

        await Store.DecideItemsAsync([skipped.PackageItemId], PackageItemDecision.None, T0.AddHours(3), cancellationToken: Token);

        Assert.Equal([skipped], await ItemsAsync(new(PackageImportTab.NeedsReview)));
    }

    [Fact]
    public async Task DecideConflicts_StoresTheChoice()
    {
        var item = Item(1, PackageMatchOutcome.Matched);
        await Store.ReplaceAsync(Report([item], [Match(item)], [Conflict(item), Conflict(item)]), Token);
        var first = (await Store.GetConflictsAsync(Token))[0];

        await Store.DecideConflictsAsync([first.Id], PackageConflictDecision.TakeIncoming, T0.AddHours(1), Token);

        var stored = await Store.GetConflictsAsync(Token);
        Assert.Equal((PackageConflictDecision.TakeIncoming, T0.AddHours(1)), (stored[0].Decision, stored[0].DecidedAt));
        Assert.Equal((PackageConflictDecision.None, null), (stored[1].Decision, stored[1].DecidedAt));
        Assert.Equal(1, (await Store.GetAsync(Token))!.OpenConflictCount);
    }

    [Fact]
    public async Task DecideItems_RepeatedMerge_KeepsTheFirstResult()
    {
        var review = Item(1, PackageMatchOutcome.NeedsReview);
        var automatic = Item(2, PackageMatchOutcome.Matched);
        await Store.ReplaceAsync(Report([review, automatic], [Match(review), Match(automatic)], []), Token);
        Guid[] ids = [review.PackageItemId, automatic.PackageItemId];
        var conflict = new PackageMergeConflict(Match(review).ItemId, review.PackageItemId, PackageConflictKind.Favorite, IncomingFlag: true);
        var changed = new PackageItemChange(review.PackageItemId, Match(review).ItemId, PackageItemChangeKinds.Tags, [], TagsAdded: 2);
        var other = new PackageItemChange(automatic.PackageItemId, Match(automatic).ItemId, PackageItemChangeKinds.Favorite, []);
        await Store.DecideItemsAsync(ids, PackageItemDecision.Merge, T0, new PackageMergeResult(2, [changed, other], [conflict], 0), Token);

        var nothing = changed with { Kinds = PackageItemChangeKinds.None, TagsAdded = 0 };
        await Store.DecideItemsAsync(ids, PackageItemDecision.Merge, T0.AddHours(1), new PackageMergeResult(1, [nothing], [conflict], 0), Token);

        var entries = (await Store.GetItemsAsync(ids, Token)).ToDictionary(entry => entry.Item.PackageItemId);
        Assert.Equal((PackageItemChangeKinds.Tags, 2), (entries[ids[0]].Matches[0].Changes, entries[ids[0]].Matches[0].TagsAdded));
        Assert.Equal(T0, entries[ids[0]].Item.DecidedAt);
        Assert.Equal(PackageItemChangeKinds.None, entries[ids[1]].Matches[0].Changes);
        Assert.Single(await Store.GetConflictsAsync(Token));
    }

    [Fact]
    public async Task DecideConflicts_TakenValue_KeepsItsChoice()
    {
        var item = Item(1, PackageMatchOutcome.Matched);
        await Store.ReplaceAsync(Report([item], [Match(item)], [Conflict(item)]), Token);
        var id = (await Store.GetConflictsAsync(Token))[0].Id;
        await Store.DecideConflictsAsync([id], PackageConflictDecision.TakeIncoming, T0, Token);

        await Store.DecideConflictsAsync([id], PackageConflictDecision.KeepLibrary, T0.AddHours(1), Token);

        Assert.Equal(PackageConflictDecision.TakeIncoming, (await Store.GetConflictsAsync(Token))[0].Decision);
    }

    [Fact]
    public async Task Decisions_ForMoreIdsThanSqliteTakesParameters_AreStored()
    {
        // Only the first and last ids name stored items, so the first and last batches both write and the test stays cheap.
        const int Count = 33_000;
        const int Stored = 100;
        var items = Enumerable.Range(1, Stored).Select(number => Item(number, PackageMatchOutcome.NeedsReview)).ToList();
        await Store.ReplaceAsync(Report(items, [.. items.Select(Match)], [Conflict(items[0])]), Token);
        List<Guid> ids =
        [
            .. items.Take(Stored / 2).Select(item => item.PackageItemId),
            .. Enumerable.Range(Stored + 1, Count - Stored).Select(number => Item(number, PackageMatchOutcome.NeedsReview).PackageItemId),
            .. items.Skip(Stored / 2).Select(item => item.PackageItemId),
        ];

        await Store.DecideItemsAsync(ids, PackageItemDecision.Skip, T0, cancellationToken: Token);
        await Store.DecideConflictsAsync([.. Enumerable.Range(1, Count).Select(id => (long)id)], PackageConflictDecision.KeepLibrary, T0, Token);

        Assert.Equal(Stored, (await Store.GetAsync(Token))!.UnmatchedCount);
        Assert.Equal(PackageConflictDecision.KeepLibrary, (await Store.GetConflictsAsync(Token)).Single().Decision);
        var entries = await Store.GetItemsAsync(ids, Token);
        Assert.Equal(Stored, entries.Count);
        Assert.All(entries, entry => Assert.Single(entry.Matches));
    }

    [Fact]
    public async Task GetAsync_WhileAnotherConnectionWrites_DoesNotWait()
    {
        await Store.ReplaceAsync(Report(Item(1, PackageMatchOutcome.Unmatched)), Token);
        await using var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token);
        await using var write = await db.Database.BeginTransactionAsync(Token);
        await db.PackageImports.ExecuteDeleteAsync(Token);

        // A read that needed the write lock would throw "database is locked" here.
        Assert.Equal(1, (await Store.GetAsync(Token))!.UnmatchedCount);
    }

    [Fact]
    public async Task ForgetBackup_EndsUndoAndKeepsTheReport()
    {
        await Store.ReplaceAsync(Report(Item(1, PackageMatchOutcome.Unmatched)), Token);

        await Store.ForgetBackupAsync(Token);

        var overview = (await Store.GetAsync(Token))!;
        Assert.Null(overview.Import.BackupFileName);
        Assert.Equal(1, overview.ItemCount);
    }

    private static PackageImportReport Report(params PackageImportItem[] items) => Report(items, [], []);

    private static PackageImportReport Report(
        IReadOnlyList<PackageImportItem> items,
        IReadOnlyList<PackageImportMatch> matches,
        IReadOnlyList<PackageImportConflict> conflicts) =>
        new(
            new PackageImport
            {
                Id = Guid.CreateVersion7(),
                PackageName = "Photos-metadata.mfcpkg",
                PackageSize = 1234,
                PackageCreatedAt = T0.AddDays(-1),
                StartedAt = T0,
                FinishedAt = T0.AddMinutes(1),
                BackupFileName = "library-v32-20261030-120000-000.db",
                Summary = new PackageImportSummary
                {
                    SkippedRows = 12,
                    LibraryData = new PackageLibraryDataResult { CollectionsAdded = 2, SavedSearchesRenamed = 1 },
                    UnavailableModels = ["clip-large 2"],
                    QueuedToEmbed = 7,
                    SearchModel = "clip 1",
                },
            },
            items,
            matches,
            conflicts);

    private static PackageImportItem Item(int number, PackageMatchOutcome outcome) => new()
    {
        PackageItemId = new Guid(number, 0, 0, new byte[8]),
        FolderLabel = "Photos",
        RelativePath = $"2024/IMG_{number:D4}.jpg",
        MediaType = MediaType.Image,
        SizeBytes = 1000 + number,
        FileCreatedAt = T0.AddDays(-number),
        FileModifiedAt = T0.AddDays(-number).AddHours(1),
        Outcome = outcome,
        Kind = PackageMatchKind.None,
    };

    private static PackageImportMatch Match(PackageImportItem item) => new()
    {
        PackageItemId = item.PackageItemId,
        ItemId = new Id<MediaItem>(new Guid(1, 2, 3, item.PackageItemId.ToByteArray()[..8])),
        Rank = 0,
        Similarity = item.Similarity,
    };

    private static PackageImportConflict Conflict(PackageImportItem item) => new()
    {
        PackageItemId = item.PackageItemId,
        ItemId = Match(item).ItemId,
        Kind = PackageConflictKind.Favorite,
    };

    private async Task<IEnumerable<PackageImportItem>> ItemsAsync(PackageImportItemFilter filter) =>
        (await Store.GetItemsAsync(filter, 0, 100, Token)).Select(entry => entry.Item);
}

using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using MediaFileClassifier.UseCases.Metadata;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

// Resolving the matches and conflicts of an import's report (E07-S09-T04), on a real import of the test set.
public sealed partial class ImportPackageStageTests
{
    private Guid Package(string path) => set.SourceIds["Photos:album/" + path];

    private MediaItem Target(string name) => set.TargetItems[name];

    private Task<PackageResolveResult> MergeAsync(params (string Package, string Target)[] pairs) =>
        Resolver().Handle(new MergePackageMatchesCommand([.. pairs.Select(pair => new PackageMergePair(Package(pair.Package), Target(pair.Target).Id))]), Token);

    private ResolvePackageImportHandler Resolver() =>
        new(CreateSupport(), set.Target.Clock, NullLogger<ResolvePackageImportHandler>.Instance, new CurrentJobSystem(scheduler), set.Reader());

    private async Task<PackageImportOverview> OverviewAsync() => (await Library.ImportReport.GetAsync(Token))!;

    private async Task<bool> IsFavoriteAsync(string name) => (await Library.Items.GetAsync(Target(name).Id, Token))!.IsFavorite;

    // Both sides never changed the mark: a conflict, and the library's value stays.
    private Task ConflictOnFavoriteInPackageAsync(string path) =>
        ExecuteAsync(set.PackagePath, FormattableString.Invariant($"UPDATE items SET is_favorite = 1, favorite_changed_at = NULL WHERE path = 'album/{path}'"));

    [Fact]
    public async Task Resolve_ConfirmedPair_MergesStoresTheDecisionAndAnnounces()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await RunAsync();
        var before = await OverviewAsync();
        publisher.Notifications.Clear();

        var result = await MergeAsync(("name.jpg", "name"));

        Assert.Equal(PackageResolveOutcome.Done, result.Outcome);
        Assert.Equal(1, result.MergedCount);
        Assert.True(await IsFavoriteAsync("name"));
        var entry = Assert.Single(await Library.ImportReport.GetItemsAsync([Package("name.jpg")], Token));
        Assert.Equal(PackageItemDecision.Merge, entry.Item.Decision);
        Assert.True(Assert.Single(entry.Matches).Changes.HasFlag(PackageItemChangeKinds.Favorite));
        var after = await OverviewAsync();
        Assert.Equal(before.NeedsReviewCount - 1, after.NeedsReviewCount);
        Assert.Equal(before.MatchedCount + 1, after.MatchedCount);
        var announced = Assert.Single(publisher.Of<ItemsMetadataChanged>());
        Assert.Contains(Target("name").Id, announced.ItemIds);
    }

    [Fact]
    public async Task Resolve_ItemWithSeveralMatches_MergesOnlyTheChosenOne()
    {
        await FavoriteInPackageAsync("album/multi.jpg");
        await RunAsync();

        var result = await MergeAsync(("multi.jpg", "multi-far"));

        Assert.Equal(PackageResolveOutcome.Done, result.Outcome);
        Assert.True(await IsFavoriteAsync("multi-far"));
        Assert.False(await IsFavoriteAsync("multi-near"));
    }

    [Fact]
    public async Task Resolve_SameChoiceAgain_ChangesNothing()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await RunAsync();
        await MergeAsync(("name.jpg", "name"));
        var stored = Assert.Single(await Library.ImportReport.GetItemsAsync([Package("name.jpg")], Token));
        await ExecuteAsync("UPDATE media_item SET is_favorite = 0 WHERE is_favorite = 1 AND id IN (SELECT item_id FROM package_import_match)");
        publisher.Notifications.Clear();

        var result = await MergeAsync(("name.jpg", "name"));

        Assert.Equal((PackageResolveOutcome.Done, 0), (result.Outcome, result.MergedCount));
        Assert.False(await IsFavoriteAsync("name"));
        Assert.Empty(publisher.Of<ItemsMetadataChanged>());
        var again = Assert.Single(await Library.ImportReport.GetItemsAsync([Package("name.jpg")], Token));
        Assert.Equal(stored.Item.DecidedAt, again.Item.DecidedAt);
        Assert.Equal(stored.Matches.Select(match => match.Changes), again.Matches.Select(match => match.Changes));
    }

    [Fact]
    public async Task Resolve_SkipAndReviewAgain_OnlyStoreTheChoice()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await RunAsync();
        var before = await OverviewAsync();
        var ids = new[] { Package("name.jpg"), Package("look.jpg") };

        var skipped = await Resolver().Handle(new DecidePackageMatchesCommand(ids, PackageItemDecision.Skip), Token);

        Assert.Equal(PackageResolveOutcome.Done, skipped.Outcome);
        var afterSkip = await OverviewAsync();
        Assert.Equal((before.NeedsReviewCount - 2, before.UnmatchedCount + 2), (afterSkip.NeedsReviewCount, afterSkip.UnmatchedCount));
        Assert.False(await IsFavoriteAsync("name"));

        var again = await Resolver().Handle(new DecidePackageMatchesCommand(ids, PackageItemDecision.None), Token);

        Assert.Equal(PackageResolveOutcome.Done, again.Outcome);
        Assert.Equal(before.NeedsReviewCount, (await OverviewAsync()).NeedsReviewCount);

        // A skipped item can still be merged after the user changes their mind.
        await Resolver().Handle(new DecidePackageMatchesCommand(ids, PackageItemDecision.Skip), Token);
        Assert.Equal(PackageResolveOutcome.Done, (await MergeAsync(("name.jpg", "name"))).Outcome);
        Assert.True(await IsFavoriteAsync("name"));
    }

    [Fact]
    public async Task Resolve_MatchedOrUnknownItems_AreRefused()
    {
        await RunAsync();

        // Automatic matches, a pair that isn't a candidate, and a package item that isn't in the report.
        Assert.Equal(PackageResolveOutcome.UnknownChoice, (await MergeAsync(("beach.jpg", "beach"))).Outcome);
        Assert.Equal(PackageResolveOutcome.UnknownChoice, (await MergeAsync(("name.jpg", "look"))).Outcome);
        var stranger = await Resolver().Handle(new MergePackageMatchesCommand([new PackageMergePair(Guid.NewGuid(), Target("name").Id)]), Token);
        Assert.Equal(PackageResolveOutcome.UnknownChoice, stranger.Outcome);
        var skip = await Resolver().Handle(new DecidePackageMatchesCommand([Package("beach.jpg")], PackageItemDecision.Skip), Token);
        Assert.Equal(PackageResolveOutcome.UnknownChoice, skip.Outcome);
        await Assert.ThrowsAsync<ArgumentException>(() => Resolver().Handle(new DecidePackageMatchesCommand([Package("name.jpg")], PackageItemDecision.Merge), Token));
    }

    [Fact]
    public async Task Resolve_WithoutAReport_SaysSo()
    {
        var merge = await MergeAsync(("name.jpg", "name"));
        var conflicts = await Resolver().Handle(new ResolvePackageConflictsCommand([1], PackageConflictDecision.TakeIncoming), Token);
        var skip = await Resolver().Handle(new DecidePackageMatchesCommand([Package("name.jpg")], PackageItemDecision.Skip), Token);

        Assert.All([merge, conflicts, skip], result => Assert.Equal(PackageResolveOutcome.NoReport, result.Outcome));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resolve_PackageCopyMissingOrNotTheReportsOwn_ChangesNothing(bool changed)
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await RunAsync();
        if (changed)
        {
            await File.AppendAllTextAsync(Layout.ImportedPackagePath, "x", Token);
        }
        else
        {
            File.Delete(Layout.ImportedPackagePath);
        }

        var result = await MergeAsync(("name.jpg", "name"));

        Assert.Equal(changed ? PackageResolveOutcome.PackageCopyChanged : PackageResolveOutcome.PackageCopyMissing, result.Outcome);
        Assert.False(result.LibraryChanged);
        Assert.False(await IsFavoriteAsync("name"));
        Assert.Equal(PackageItemDecision.None, Assert.Single(await Library.ImportReport.GetItemsAsync([Package("name.jpg")], Token)).Item.Decision);

        // Skipping needs no copy.
        var skip = await Resolver().Handle(new DecidePackageMatchesCommand([Package("name.jpg")], PackageItemDecision.Skip), Token);
        Assert.Equal(PackageResolveOutcome.Done, skip.Outcome);
    }

    [Fact]
    public async Task Resolve_PackageCopyIsNotAPackage_IsRefusedAsChanged()
    {
        await RunAsync();
        var size = new FileInfo(Layout.ImportedPackagePath).Length;
        await File.WriteAllBytesAsync(Layout.ImportedPackagePath, new byte[size], Token);

        Assert.Equal(PackageResolveOutcome.PackageCopyChanged, (await MergeAsync(("name.jpg", "name"))).Outcome);
    }

    [Fact]
    public async Task Resolve_ConflictOfAGoneLibraryItem_TakesNothing()
    {
        await ConflictOnFavoriteInPackageAsync("beach.jpg");
        await RunAsync();
        var gone = await RemoveAsync("beach");
        var open = (await Library.ImportReport.GetConflictsAsync(Token)).Select(entry => entry.Id).ToList();

        var result = await Resolver().Handle(new ResolvePackageConflictsCommand(open, PackageConflictDecision.TakeIncoming), Token);

        Assert.Equal(PackageResolveOutcome.ItemGone, result.Outcome);
        Assert.Equal([gone], result.GoneItemIds);
        Assert.False(result.LibraryChanged);
        Assert.All(await Library.ImportReport.GetConflictsAsync(Token), entry => Assert.Equal(PackageConflictDecision.None, entry.Decision));
    }

    [Fact]
    public async Task Resolve_PairOfAGoneLibraryItem_LetsTheOthersMerge()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await FavoriteInPackageAsync("album/look.jpg");
        await RunAsync();
        var gone = await RemoveAsync("name");

        var result = await MergeAsync(("name.jpg", "name"), ("look.jpg", "look"));

        Assert.Equal((PackageResolveOutcome.ItemGone, 1), (result.Outcome, result.MergedCount));
        Assert.Equal([gone], result.GoneItemIds);
        Assert.True(await IsFavoriteAsync("look"));
        Assert.Equal(PackageItemDecision.None, await DecisionAsync("name.jpg"));
        Assert.Equal(PackageItemDecision.Merge, await DecisionAsync("look.jpg"));
    }

    [Fact]
    public async Task Resolve_EveryPairsLibraryItemGone_ChangesNothing()
    {
        await RunAsync();
        var gone = await RemoveAsync("name");

        var result = await MergeAsync(("name.jpg", "name"));

        Assert.Equal((PackageResolveOutcome.ItemGone, false), (result.Outcome, result.LibraryChanged));
        Assert.Equal([gone], result.GoneItemIds);
        Assert.Equal(PackageItemDecision.None, await DecisionAsync("name.jpg"));
    }

    [Fact]
    public async Task Resolve_SeveralPackageItems_MergeWithTheCopyOpenedOnce()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await FavoriteInPackageAsync("album/look.jpg");
        await RunAsync();
        var reader = new CountingReader(set.Reader());
        var handler = new ResolvePackageImportHandler(CreateSupport(), set.Target.Clock, NullLogger<ResolvePackageImportHandler>.Instance, new CurrentJobSystem(scheduler), reader);

        var result = await handler.Handle(
            new MergePackageMatchesCommand([new(Package("name.jpg"), Target("name").Id), new(Package("look.jpg"), Target("look").Id)]),
            Token);

        Assert.Equal((PackageResolveOutcome.Done, 2, 1), (result.Outcome, result.MergedCount, reader.Opened));
        Assert.True(await IsFavoriteAsync("name"));
        Assert.True(await IsFavoriteAsync("look"));
        Assert.Equal(PackageItemDecision.Merge, await DecisionAsync("name.jpg"));
        Assert.Equal(PackageItemDecision.Merge, await DecisionAsync("look.jpg"));
    }

    [Fact]
    public async Task Resolve_MergeThatFailsPartWay_AppliesNoneOfThePairs()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await FavoriteInPackageAsync("album/look.jpg");
        await RunAsync();
        await ExecuteAsync(FormattableString.Invariant(
            $"CREATE TRIGGER fail_second BEFORE UPDATE ON media_item WHEN upper(OLD.id) = upper('{Target("look").Id.Value}') BEGIN SELECT RAISE(ABORT, 'Simulated failure.'); END"));

        await Assert.ThrowsAnyAsync<Exception>(() => MergeAsync(("name.jpg", "name"), ("look.jpg", "look")));

        Assert.False(await IsFavoriteAsync("name"));
        Assert.Equal(PackageItemDecision.None, await DecisionAsync("name.jpg"));
        Assert.Equal(PackageItemDecision.None, await DecisionAsync("look.jpg"));
    }

    private async Task<PackageItemDecision> DecisionAsync(string path) =>
        Assert.Single(await Library.ImportReport.GetItemsAsync([Package(path)], Token)).Item.Decision;

    private async Task<Id<MediaItem>> RemoveAsync(string name)
    {
        var item = (await Library.Items.GetAsync(Target(name).Id, Token))!;
        item.ChangeStatus(MediaItemStatus.Excluded, set.Target.Clock.GetUtcNow(), "Removed by the user");
        await Library.Items.UpdateAsync(item, Token);
        return item.Id;
    }

    private sealed class CountingReader(ILibraryPackageReader inner) : ILibraryPackageReader
    {
        public int Opened { get; private set; }

        public Task<LibraryPackageOpenResult> OpenAsync(string packagePath, CancellationToken cancellationToken = default)
        {
            Opened++;
            return inner.OpenAsync(packagePath, cancellationToken);
        }

        public Task<IReadOnlyDictionary<Guid, PackageItemDetails>?> ReadItemDetailsAsync(
            string packagePath,
            PackageImport import,
            IReadOnlyCollection<Guid> packageItemIds,
            CancellationToken cancellationToken = default) => inner.ReadItemDetailsAsync(packagePath, import, packageItemIds, cancellationToken);
    }

    [Fact]
    public async Task Resolve_WhileAnImportIsUnfinished_IsRefused()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await RunAsync();
        await StartWithStageAsync();
        await EnqueueImportAsync();

        var result = await MergeAsync(("name.jpg", "name"));

        Assert.Equal(PackageResolveOutcome.ImportRunning, result.Outcome);
        Assert.False(await IsFavoriteAsync("name"));
        Assert.Equal(
            PackageResolveOutcome.ImportRunning,
            (await Resolver().Handle(new DecidePackageMatchesCommand([Package("name.jpg")], PackageItemDecision.Skip), Token)).Outcome);
    }

    [Fact]
    public async Task Resolve_DecisionCannotBeStoredAfterTheMerge_TellsTheLibraryChangedAndTheChoiceCanBeRepeated()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await RunAsync();
        await ExecuteAsync("CREATE TRIGGER fail_decision BEFORE UPDATE ON package_import_item BEGIN SELECT RAISE(ABORT, 'Simulated failure.'); END");
        publisher.Notifications.Clear();

        var result = await MergeAsync(("name.jpg", "name"));

        Assert.Equal(PackageResolveOutcome.DecisionNotStored, result.Outcome);
        Assert.True(result.LibraryChanged);
        Assert.True(await IsFavoriteAsync("name"));
        Assert.Single(publisher.Of<ItemsMetadataChanged>());
        Assert.Equal(PackageItemDecision.None, Assert.Single(await Library.ImportReport.GetItemsAsync([Package("name.jpg")], Token)).Item.Decision);

        await ExecuteAsync("DROP TRIGGER fail_decision");
        var again = await MergeAsync(("name.jpg", "name"));

        Assert.Equal(PackageResolveOutcome.Done, again.Outcome);
        Assert.True(await IsFavoriteAsync("name"));
        Assert.Equal(PackageItemDecision.Merge, Assert.Single(await Library.ImportReport.GetItemsAsync([Package("name.jpg")], Token)).Item.Decision);
    }

    [Fact]
    public async Task Resolve_TakeIncoming_ChangesTheItemOnceAndStoresTheChoice()
    {
        await ConflictOnFavoriteInPackageAsync("beach.jpg");
        await RunAsync();
        var conflict = Assert.Single(await Library.ImportReport.GetConflictsAsync(Token));
        Assert.False(await IsFavoriteAsync("beach"));
        publisher.Notifications.Clear();

        var taken = await Resolver().Handle(new ResolvePackageConflictsCommand([conflict.Id], PackageConflictDecision.TakeIncoming), Token);

        Assert.Equal((PackageResolveOutcome.Done, 1), (taken.Outcome, taken.MergedCount));
        Assert.True(await IsFavoriteAsync("beach"));
        Assert.Equal(PackageConflictDecision.TakeIncoming, Assert.Single(await Library.ImportReport.GetConflictsAsync(Token)).Decision);
        Assert.Contains(Target("beach").Id, Assert.Single(publisher.Of<ItemsMetadataChanged>()).ItemIds);

        // The user unmarks it; choosing the same again doesn't take the value again.
        await ExecuteAsync("UPDATE media_item SET is_favorite = 0");
        var again = await Resolver().Handle(new ResolvePackageConflictsCommand([conflict.Id], PackageConflictDecision.TakeIncoming), Token);
        Assert.Equal((PackageResolveOutcome.Done, 0), (again.Outcome, again.MergedCount));
        Assert.False(await IsFavoriteAsync("beach"));
    }

    [Fact]
    public async Task Resolve_KeepLibraryOrDecideLater_OnlyStoresTheChoice()
    {
        await ConflictOnFavoriteInPackageAsync("beach.jpg");
        await RunAsync();
        var id = Assert.Single(await Library.ImportReport.GetConflictsAsync(Token)).Id;
        publisher.Notifications.Clear();

        var kept = await Resolver().Handle(new ResolvePackageConflictsCommand([id], PackageConflictDecision.KeepLibrary), Token);

        Assert.Equal((PackageResolveOutcome.Done, 0), (kept.Outcome, kept.MergedCount));
        Assert.Equal(PackageConflictDecision.KeepLibrary, Assert.Single(await Library.ImportReport.GetConflictsAsync(Token)).Decision);
        Assert.False(await IsFavoriteAsync("beach"));
        Assert.Empty(publisher.Of<ItemsMetadataChanged>());

        await Resolver().Handle(new ResolvePackageConflictsCommand([id], PackageConflictDecision.None), Token);
        Assert.Equal(PackageConflictDecision.None, Assert.Single(await Library.ImportReport.GetConflictsAsync(Token)).Decision);
        Assert.Equal(PackageResolveOutcome.UnknownChoice, (await Resolver().Handle(new ResolvePackageConflictsCommand([id + 1000], PackageConflictDecision.KeepLibrary), Token)).Outcome);
    }

    [Fact]
    public async Task Resolve_ChoiceCannotBeStoredAfterTakingTheValue_TellsTheLibraryChanged()
    {
        await ConflictOnFavoriteInPackageAsync("beach.jpg");
        await RunAsync();
        var id = Assert.Single(await Library.ImportReport.GetConflictsAsync(Token)).Id;
        await ExecuteAsync("CREATE TRIGGER fail_choice BEFORE UPDATE ON package_import_conflict BEGIN SELECT RAISE(ABORT, 'Simulated failure.'); END");

        var result = await Resolver().Handle(new ResolvePackageConflictsCommand([id], PackageConflictDecision.TakeIncoming), Token);

        Assert.Equal(PackageResolveOutcome.DecisionNotStored, result.Outcome);
        Assert.True(result.LibraryChanged);
        Assert.True(await IsFavoriteAsync("beach"));
        Assert.Equal(PackageConflictDecision.None, Assert.Single(await Library.ImportReport.GetConflictsAsync(Token)).Decision);
    }

    [Fact]
    public async Task Resolve_SecondLibraryItemOfAnItemMergedBefore_IsCountedAsIgnored()
    {
        await FavoriteInPackageAsync("album/multi.jpg");
        await RunAsync();
        await MergeAsync(("multi.jpg", "multi-far"));

        var result = await MergeAsync(("multi.jpg", "multi-far"), ("multi.jpg", "multi-near"));

        Assert.Equal((PackageResolveOutcome.Done, 0, 2), (result.Outcome, result.MergedCount, result.IgnoredCount));
        Assert.False(await IsFavoriteAsync("multi-near"));
    }

    [Fact]
    public async Task Import_WhileMatchesAreBeingResolved_IsBusy()
    {
        await RunAsync();
        await StartWithStageAsync();
        scheduler.Pause();
        var handler = new ImportPackageCommandHandler(imports, set.Reader(), NullLogger<ImportPackageCommandHandler>.Instance, new CurrentJobSystem(scheduler));
        await PackageResolveLock.Gate.WaitAsync(Token);
        try
        {
            Assert.Equal(ImportPackageOutcome.Busy, (await handler.Handle(new ImportPackageCommand(set.PackagePath), Token)).Outcome);
        }
        finally
        {
            PackageResolveLock.Gate.Release();
        }

        // The lock is free again, and a refused import didn't keep it.
        Assert.Equal(ImportPackageOutcome.Started, (await handler.Handle(new ImportPackageCommand(set.PackagePath), Token)).Outcome);
    }

    [Fact]
    public async Task Handle_PreviousBackupCannotBeDeleted_StaysOnTheRecordForTheNextImport()
    {
        await RunAsync();
        var previous = Path.Combine(Layout.BackupsDirectory, Assert.Single(Backups())!);
        sender.Tick();
        FileStream locked = new(previous, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            await RunAsync();
            Assert.True(File.Exists(previous));
            Assert.Equal([Path.GetFileName(previous)], Pending());
        }
        finally
        {
            await locked.DisposeAsync();
        }

        sender.Tick();
        await RunAsync();

        Assert.Equal([(await Library.ImportReport.GetAsync(Token))!.Import.BackupFileName], Backups());
        Assert.False(File.Exists(Layout.PendingImportBackupsPath));
    }

    [Fact]
    public async Task Resolve_WithoutAnOpenLibrary_IsUnavailable()
    {
        var handler = new ResolvePackageImportHandler(CreateSupport(), set.Target.Clock, NullLogger<ResolvePackageImportHandler>.Instance, new CurrentJobSystem(scheduler));

        var result = await handler.Handle(new DecidePackageMatchesCommand([Package("name.jpg")], PackageItemDecision.Skip), Token);

        Assert.Equal(PackageResolveOutcome.Unavailable, result.Outcome);
    }

    private sealed class CurrentJobSystem(IJobScheduler current) : IJobSystem
    {
        public IJobScheduler? Current => current;

        public Task<IJobScheduler> StartAsync(IOpenLibrary library, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task StopAsync() => throw new NotSupportedException();

        public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}

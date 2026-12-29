using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.FlatExport;
using MediaFileClassifier.UseCases.Pairs;
using MediaFileClassifier.UseCases.Search.FindSimilar;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MediaFileClassifier.UseCases.Duplicates.Review;
using MediaFileClassifier.UseCases.Libraries.GetLibraryStatistics;
using MediaFileClassifier.UseCases.Pairs.GetPairedFiles;
using MediaFileClassifier.UseCases.Pairs.HasPairedFiles;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// RAW and JPEG pairs in a real library (E03-S08-T06): the triggers of library schema 33, <see cref="ItemPairUpdater"/>, and
/// the lists, counts and searches that show a pair once.
/// </summary>
public sealed partial class ItemPairTests : IAsyncLifetime
{
    private static readonly DateTime Shot = new(2026, 5, 6, 7, 8, 9);

    private SearchTestBed bed = null!;
    private ItemPairUpdater updater = null!;
    private int number;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => bed.Library.Library;

    public async ValueTask InitializeAsync()
    {
        bed = await SearchTestBed.CreateAsync();
        updater = new ItemPairUpdater(new FakePublisher(), bed.Library.Clock);
    }

    public async ValueTask DisposeAsync()
    {
        updater.Dispose();
        await bed.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pair_IsMade_WhicheverFileIsImportedFirst(bool rawFirst)
    {
        var first = await AddAsync(rawFirst ? "a/IMG_1.CR3" : "a/img_1.jpg");
        await updater.UpdateAsync(Library, [], Token);
        var second = await AddAsync(rawFirst ? "a/img_1.jpg" : "a/IMG_1.CR3");
        await updater.UpdateAsync(Library, [], Token);

        var (raw, jpeg) = rawFirst ? (first, second) : (second, first);
        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
        Assert.Null(await MainOfAsync(jpeg));
        Assert.Empty(await Library.Pairs.GetQueuedAsync(10, Token));
    }

    [Fact]
    public async Task Pair_IsShownAndCountedOnce_Everywhere()
    {
        var raw = await AddAsync("a/IMG_1.CR3", title: "beach", vector: [1, 0, 0, 0]);
        var jpeg = await AddAsync("a/IMG_1.jpg", title: "beach", vector: [1, 0, 0, 0]);
        var other = await AddAsync("a/IMG_2.CR3", title: "beach", vector: [1, 0, 0, 0]);
        var collection = Collection.Create("Trip", bed.Library.Clock.Tick());
        await Library.Collections.AddAsync(collection, Token);
        await Library.Collections.AddMembershipsAsync([new(collection.Id, raw.Id), new(collection.Id, jpeg.Id)], bed.Library.Clock.Tick(), Token);
        foreach (var item in new[] { raw, jpeg })
        {
            await Library.Metadata.UpdateAsync(item.Id, metadata => metadata.AddTag(TagName.From("sea"), bed.Library.Clock.Tick()), Token);
        }

        var changed = 0;
        Library.Items.Changed += (_, _) => Interlocked.Increment(ref changed);

        await updater.UpdateAsync(Library, [], Token);

        Assert.NotEqual(0, changed);
        Id<MediaItem>[] shown = [other.Id, jpeg.Id];
        Assert.Equal(shown.ToHashSet(), (await Library.Items.GetFilteredIdsAsync(MediaItemFilter.All, Token)).ToHashSet());
        Assert.Equal(2, await Library.Items.CountAsync(MediaItemFilter.All, Token));
        Assert.Equal(shown.ToHashSet(), await SearchAsync(new SearchQuery { Text = "beach" }));
        Assert.Equal(shown.ToHashSet(), await SearchAsync(new SearchQuery { Vector = bed.Vector(1, 0, 0, 0) }));
        Assert.Equal(shown.ToHashSet(), await SearchAsync(new SearchQuery { Text = "beach", Vector = bed.Vector(1, 0, 0, 0) }));
        Assert.Equal(1, Assert.Single(await Library.Collections.GetAllAsync(Token)).ItemCount);
        Assert.Equal(1, (await Library.Collections.GetTotalItemCountsAsync(Token))[collection.Id]);
        Assert.Equal(1, Assert.Single(await Library.Metadata.GetEffectiveTagsAsync("se", 10, Token)).ItemCount);

        var statistics = await Library.Items.CountByTypeAndStatusAsync(Token);
        Assert.Equal(2, statistics.Sum(row => row.Count));
        Assert.Equal(raw.SizeBytes + jpeg.SizeBytes + other.SizeBytes, statistics.Sum(row => row.SizeBytes));
        var folder = Assert.Single(await Library.Items.CountByFolderAsync(Token));
        Assert.Equal((3, 1), (folder.Count, folder.Hidden));

        // The export and the library's own upkeep still see every file.
        Assert.Equal(3, (await Library.Items.GetPageAsync(0, 10, Token)).Count);
    }

    // What the UI reads to say that a RAW file exists (MFC-675).
    [Fact]
    public async Task Pair_IsReportedOnTheJpeg_InSummariesDialogsAndStatistics()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var jpeg = await AddAsync("a/IMG_1.jpg");
        var alone = await AddAsync("a/IMG_2.jpg");
        var statistics = new GetLibraryStatisticsQueryHandler(bed.Session);
        Assert.False((await statistics.Handle(new GetLibraryStatisticsQuery(), Token))!.IncludesPairedRaw);

        await updater.UpdateAsync(Library, [], Token);

        var summaries = (await Library.Items.GetSummariesByIdsAsync([raw.Id, jpeg.Id, alone.Id], Token)).ToDictionary(summary => summary.Id);
        Assert.True(summaries[jpeg.Id].HasPairedRaw);
        Assert.False(summaries[raw.Id].HasPairedRaw);
        Assert.False(summaries[alone.Id].HasPairedRaw);
        var handler = new HasPairedFilesQueryHandler(bed.Session);
        Assert.True(await handler.Handle(new HasPairedFilesQuery([alone.Id, jpeg.Id]), Token));
        Assert.False(await handler.Handle(new HasPairedFilesQuery([alone.Id]), Token));
        Assert.True((await statistics.Handle(new GetLibraryStatisticsQuery(), Token))!.IncludesPairedRaw);

        // A Missing RAW still goes along on remove, but its size isn't counted.
        await SetStatusAsync(raw, MediaItemStatus.Missing);
        await updater.UpdateAsync(Library, [], Token);
        Assert.True(await handler.Handle(new HasPairedFilesQuery([jpeg.Id]), Token));
        Assert.False((await statistics.Handle(new GetLibraryStatisticsQuery(), Token))!.IncludesPairedRaw);
    }

    // A RAW removed by itself (a resolved duplicate) keeps its pair, but the UI no longer names it.
    [Fact]
    public async Task Pair_WithAnExcludedRaw_IsNotReported()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);
        await SetStatusAsync(raw, MediaItemStatus.Excluded);
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
        Assert.False(Assert.Single(await Library.Items.GetSummariesByIdsAsync([jpeg.Id], Token)).HasPairedRaw);
        Assert.False(await new HasPairedFilesQueryHandler(bed.Session).Handle(new HasPairedFilesQuery([jpeg.Id]), Token));
        Assert.Empty(await new GetPairedFilesQueryHandler(bed.Session).Handle(new GetPairedFilesQuery(jpeg.Id), Token));
    }

    [Fact]
    public async Task DuplicateMember_OfAHiddenRaw_NamesItsJpeg()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var jpeg = await AddAsync("a/IMG_1.jpg");
        var copy = await AddAsync("b/COPY.CR3");
        foreach (var item in new[] { raw, copy })
        {
            var stored = (await Library.Items.GetAsync(item.Id, Token))!;
            stored.SetHashes(stored.Hashes with { ContentHash = 77 });
            await Library.Items.UpdateAsync(stored, Token);
        }

        await updater.UpdateAsync(Library, [], Token);
        while (await Library.Duplicates.ReconcileAsync(100, bed.Library.Clock.Tick(), Token) is { Hashes: > 0 })
        {
        }

        var group = Assert.Single(await Library.Duplicates.GetGroupsAsync(null, 0, 10, Token));
        var detail = await new GetDuplicateGroupQueryHandler(bed.Session).Handle(new GetDuplicateGroupQuery(group.Id), Token);

        var members = detail!.Members.ToDictionary(member => member.ItemId);
        Assert.Equal("IMG_1.jpg", members[raw.Id].PairedWith);
        Assert.Null(members[copy.Id].PairedWith);
        Assert.False(members[raw.Id].HasPairedRaw);
        Assert.False(members.ContainsKey(jpeg.Id));
    }

    [Fact]
    public async Task FindSimilar_LeavesOutTheHiddenRaw_AlsoWhenItsJpegIsTheSource()
    {
        var raw = await AddAsync("a/IMG_1.CR3", vector: [1, 0.1f, 0, 0]);
        var jpeg = await AddAsync("a/IMG_1.jpg", vector: [1, 0.1f, 0, 0]);
        var other = await AddAsync("a/IMG_2.jpg", vector: [1, 0.2f, 0, 0]);
        var handler = new FindSimilarQueryHandler(bed.Index, bed.Session, SearchTestBed.Filters);
        Assert.Contains(raw.Id, (await handler.Handle(new FindSimilarQuery(jpeg.Id), Token)).Hits.Select(hit => hit.ItemId));

        await updater.UpdateAsync(Library, [], Token);

        var fromJpeg = await handler.Handle(new FindSimilarQuery(jpeg.Id), Token);
        Assert.Equal((other.Id, 1), (Assert.Single(fromJpeg.Hits).ItemId, fromJpeg.TotalCount));
        var fromOther = await handler.Handle(new FindSimilarQuery(other.Id), Token);
        Assert.Equal((jpeg.Id, 1), (Assert.Single(fromOther.Hits).ItemId, fromOther.TotalCount));
    }

    [Fact]
    public async Task Pair_StaysOutOfTheSearch_AfterStatusChangesAndARebuild()
    {
        var (raw, jpeg) = await AddPairAsync();

        foreach (var status in new[] { MediaItemStatus.Excluded, MediaItemStatus.Pending })
        {
            var stored = (await Library.Items.GetAsync(raw.Id, Token))!;
            stored.ChangeStatus(status, bed.Library.Clock.Tick());
            await Library.Items.UpdateAsync(stored, Token);
            await updater.UpdateAsync(Library, [], Token);
            Assert.Equal([jpeg.Id], await SearchAsync(new SearchQuery { Text = "IMG" }));
        }

        await Library.Search.RebuildAsync(cancellationToken: Token);

        Assert.Equal([jpeg.Id], await SearchAsync(new SearchQuery { Text = "IMG" }));
        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
    }

    [Fact]
    public async Task RawEditedBeforeItsJpegArrives_ItsMetadataMovesToTheJpeg()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        await EditAsync(raw, "keep");
        var jpeg = await AddAsync("a/IMG_1.jpg");

        await updater.UpdateAsync(Library, [], Token);

        await AssertEditedAsync(jpeg, "keep");
    }

    [Fact]
    public async Task MissingJpeg_ShowsTheRawWithACopyOfItsMetadata_AndTheirReturnPairsThemAgain()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        await EditAsync(raw, "removed later");
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);
        await Library.Metadata.UpdateAsync(jpeg.Id, metadata => metadata.RemoveTag(TagName.From("removed later")), Token);
        await EditAsync(jpeg, "added later");

        await SetStatusAsync(jpeg, MediaItemStatus.Missing);
        var toAnalyze = new List<Id<MediaItem>>();
        await updater.UpdateAsync(Library, toAnalyze, Token);

        Assert.Equal([raw.Id], toAnalyze);
        Assert.Null(await MainOfAsync(raw));
        await AssertEditedAsync(raw, "added later");
        Assert.Contains(raw.Id, await SearchAsync(new SearchQuery { Text = "IMG" }));

        await SetStatusAsync(jpeg, MediaItemStatus.Pending);
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
        await AssertEditedAsync(jpeg, "added later");
    }

    [Fact]
    public async Task CustomValues_MoveToTheJpeg_AndBackToTheRaw_WhenThePairEnds()
    {
        var note = new CustomField { Id = Id<CustomField>.New(), Name = "Note", Type = CustomFieldType.Text };
        var stars = new CustomField { Id = Id<CustomField>.New(), Name = "Stars", Type = CustomFieldType.Rating };
        await Library.CustomFields.AddAsync(note, [], Token);
        await Library.CustomFields.AddAsync(stars, [], Token);
        var raw = await AddAsync("a/IMG_1.CR3");
        await SetAsync(raw, note, CustomFieldValue.FromText("lighthouse"));
        await SetAsync(raw, stars, CustomFieldValue.FromRating(2));
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal("lighthouse", await NoteAsync(jpeg));
        Assert.Equal([jpeg.Id], await SearchAsync(new SearchQuery { Text = "lighthouse" }));

        await SetAsync(jpeg, note, CustomFieldValue.FromText("harbour"));
        await SetAsync(jpeg, stars, null);
        await SetStatusAsync(jpeg, MediaItemStatus.Missing);
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal("harbour", await NoteAsync(raw));
        Assert.Null((await Library.Metadata.GetAsync(raw.Id, Token)).GetCustomValue(stars.Id));
        Assert.Contains(raw.Id, await SearchAsync(new SearchQuery { Text = "harbour" }));

        Task SetAsync(MediaItem item, CustomField field, CustomFieldValue? value) =>
            Library.Metadata.UpdateAsync(item.Id, metadata => metadata.SetCustomValue(field.Id, value, bed.Library.Clock.Tick()), Token);

        async Task<string?> NoteAsync(MediaItem item) => (await Library.Metadata.GetAsync(item.Id, Token)).GetCustomValue(note.Id)?.Text;
    }

    [Fact]
    public async Task BothMissing_StayAPair()
    {
        var (raw, jpeg) = await AddPairAsync();

        await SetStatusAsync(jpeg, MediaItemStatus.Missing);
        await SetStatusAsync(raw, MediaItemStatus.Missing);
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
        Assert.Equal(1, await Library.Items.CountAsync(new MediaItemFilter { Status = MediaItemStatus.Missing }, Token));
    }

    [Fact]
    public async Task BothMissing_BeforeTheyWerePaired_AreOneMissingItem()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await SetStatusAsync(jpeg, MediaItemStatus.Missing);
        await updater.UpdateAsync(Library, [], Token);
        Assert.Null(await MainOfAsync(raw));

        await SetStatusAsync(raw, MediaItemStatus.Missing);
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
    }

    [Fact]
    public async Task RejectedTags_StayRejectedOnTheRaw_WhenThePairEnds()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        await Library.Metadata.UpdateAsync(raw.Id, metadata => metadata.RejectTag(TagName.From("dog"), bed.Library.Clock.Tick()), Token);
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);
        await Library.Metadata.UpdateAsync(jpeg.Id, metadata => metadata.RejectTag(TagName.From("cat"), bed.Library.Clock.Tick()), Token);

        await SetStatusAsync(jpeg, MediaItemStatus.Missing);
        await updater.UpdateAsync(Library, [], Token);

        var rejections = (await Library.Metadata.GetAsync(raw.Id, Token)).CaptureUserLayer().Rejections;
        Assert.Equal(["cat", "dog"], rejections.Select(rejection => rejection.Tag.Value).Order());
        Assert.All(rejections, rejection => Assert.Equal(raw.Id, rejection.ItemId));
    }

    [Fact]
    public async Task IndexedRaw_ThatLostItsVectorsWhileHidden_IsAnalyzedAgain()
    {
        var (raw, jpeg) = await AddPairAsync();
        await SetStatusAsync(raw, MediaItemStatus.Indexed);
        await Library.UpdateSettingsAsync(settings => settings with { ActiveSearchModelId = bed.Library.Model.Id }, Token);

        await SetStatusAsync(jpeg, MediaItemStatus.Missing);
        var toAnalyze = new List<Id<MediaItem>>();
        await updater.UpdateAsync(Library, toAnalyze, Token);

        Assert.Equal([raw.Id], toAnalyze);
    }

    [Fact]
    public async Task HiddenRaw_IsNeitherOutdatedNorWaitingForAModelChange()
    {
        var raw = await AddAsync("a/IMG_1.CR3", vector: [1, 0, 0, 0]);
        var jpeg = await AddAsync("a/IMG_1.jpg", vector: [1, 0, 0, 0]);
        AnalyzerProvenance[] current = [new(AnalyzerKeys.Embedding, "other", "newer", null, null)];
        Assert.Equal(2, (await Library.AnalyzerStates.GetOutdatedAsync(current, Token)).ItemIds.Count);

        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
        Assert.Equal([jpeg.Id], (await Library.AnalyzerStates.GetOutdatedAsync(current, Token)).ItemIds);
        Assert.Equal(1, (await Library.Embeddings.GetMigrationProgressAsync(bed.Library.Model.Id, [], Token)).ItemsWithOldModel);
    }

    [Fact]
    public async Task PinnedCover_OfAHiddenRaw_IsItsPicture()
    {
        var first = await AddAsync("a/IMG_0.jpg");
        var raw = await AddAsync("a/IMG_1.CR3");
        var collection = Collection.Create("Trip", bed.Library.Clock.Tick());
        await Library.Collections.AddAsync(collection, Token);
        await Library.Collections.AddMembershipsAsync([new(collection.Id, first.Id), new(collection.Id, raw.Id)], bed.Library.Clock.Tick(), Token);
        await Library.Collections.SetCoverItemAsync(collection.Id, raw.Id, Token);

        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);

        var cover = (await Library.Collections.GetCoversAsync(Token))[collection.Id];
        Assert.Equal((jpeg.Id, true), (cover.ItemId, cover.IsPinned));
    }

    [Fact]
    public async Task ExportOfASelection_HasARowForTheHiddenRawToo()
    {
        var (_, jpeg) = await AddPairAsync();
        await AddAsync("a/IMG_2.jpg");
        var destination = Path.Combine(bed.Library.Temporary.LibraryDirectory, "export.csv");

        await FlatExportWriter.WriteAsync(Library, ExportFormat.Csv, new LibraryPackageOptions(PackageScope.Selection, ItemIds: [jpeg.Id]), destination, null, Token);

        var text = await File.ReadAllTextAsync(destination, Token);
        Assert.Contains("IMG_1.CR3", text, StringComparison.Ordinal);
        Assert.Contains("IMG_1.jpg", text, StringComparison.Ordinal);
        Assert.DoesNotContain("IMG_2", text, StringComparison.Ordinal);

        var package = await Library.PackageWriter.WriteAsync(new LibraryPackageOptions(PackageScope.Selection, ItemIds: [jpeg.Id]), Path.Combine(bed.Library.Temporary.LibraryDirectory, "export.mfcpkg"), cancellationToken: Token);
        Assert.Equal(2, package.ItemCount);
    }

    [Fact]
    public async Task RenamedJpeg_EndsThePair_AndRenamingTheRawTooMakesItAgain()
    {
        var (raw, jpeg) = await AddPairAsync();

        await MoveAsync(jpeg, "b/Sunset.jpg");
        await updater.UpdateAsync(Library, [], Token);
        Assert.Null(await MainOfAsync(raw));

        await MoveAsync(raw, "b/sunset.CR3");
        await updater.UpdateAsync(Library, [], Token);
        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
    }

    [Fact]
    public async Task DeletedJpeg_ShowsTheRaw_AndADeletedRawLeavesNothingBehind()
    {
        var (raw, jpeg) = await AddPairAsync();

        await Library.Items.DeleteAsync(jpeg.Id, Token);
        await updater.UpdateAsync(Library, [], Token);
        Assert.Equal([raw.Id], await SearchAsync(new SearchQuery { Text = "IMG" }));

        await Library.Items.DeleteAsync(raw.Id, Token);
        await updater.UpdateAsync(Library, [], Token);
        Assert.Empty(await Library.Pairs.GetQueuedAsync(10, Token));
    }

    [Fact]
    public async Task HeicPair_SwitchesToTheJpegThatArrivesLater()
    {
        var raw = await AddAsync("a/IMG_1.DNG");
        var second = await AddAsync("a/IMG_1.CR3");
        var heic = await AddAsync("a/IMG_1.HEIC");
        await updater.UpdateAsync(Library, [], Token);
        Assert.Equal(heic.Id, await MainOfAsync(raw));

        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
        Assert.Equal(jpeg.Id, await MainOfAsync(second));
        Assert.Equal(2, (await Library.Pairs.GetPairsAsync([jpeg.Id, heic.Id], Token)).Count);
        Assert.Equal(2, await Library.Items.CountAsync(MediaItemFilter.All, Token));
    }

    [Fact]
    public async Task ChangedCaptureDate_EndsThePair()
    {
        var (raw, jpeg) = await AddPairAsync();

        await Library.Items.ReplaceTechnicalMetadataAsync(Metadata(jpeg, "jpeg", Shot.AddHours(1)), Token);
        await updater.UpdateAsync(Library, [], Token);

        Assert.Null(await MainOfAsync(raw));
    }

    [Fact]
    public async Task FileModifiedDate_IsNoCaptureDate()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var jpeg = await AddAsync("a/IMG_1.jpg", capturedAt: Shot.AddDays(3), source: DateTakenSource.FileModified);

        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
    }

    [Fact]
    public async Task Apply_AChangeThatIsOutOfDate_IsNotWrittenAndStaysQueued()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var jpeg = await AddAsync("a/IMG_1.jpg");
        var read = await Library.Pairs.GetQueuedAsync(10, Token);
        await MoveAsync(jpeg, "a/other.jpg");

        Assert.Empty(await Library.Pairs.ApplyAsync(read, bed.Library.Clock.Tick(), Token));

        Assert.Null(await MainOfAsync(raw));
        Assert.Equal(new ItemPairChange(raw.Id, null, null), Assert.Single(await Library.Pairs.GetQueuedAsync(10, Token)));
    }

    [Fact]
    public async Task Duplicates_AHiddenRawCountsOnlyAsAnExactCopy()
    {
        var (raw, jpeg) = await AddPairAsync();
        var copy = await AddAsync("copy/IMG_1.CR3");
        foreach (var item in new[] { raw, copy })
        {
            var stored = (await Library.Items.GetAsync(item.Id, Token))!;
            stored.SetHashes(new FileHashes { ContentHash = 42 });
            await Library.Items.UpdateAsync(stored, Token);
        }

        await Library.Duplicates.ReconcileAsync(10, bed.Library.Clock.Tick(), Token);

        var group = Assert.Single(await Library.Duplicates.GetGroupsAsync(DuplicateGroupState.Open, 0, 10, Token));
        Assert.Equal(new[] { raw.Id, copy.Id }.ToHashSet(), (await Library.Duplicates.GetMembersAsync(group.Id, Token)).Select(member => member.ItemId).ToHashSet());
        var candidates = (await Library.VisualDuplicates.GetCandidatesAsync(null, Token)).Select(candidate => candidate.ItemId).ToList();
        Assert.DoesNotContain(raw.Id, candidates);
    }

    [Fact]
    public async Task Upgrade_FromSchema32_PairsTheFilesAlreadyThere_AndKeepsTheRest()
    {
        var (raw, jpeg) = await AddPairAsync();
        await EditAsync(jpeg, "kept");
        await Library.DisposeAsync();
        await using (var db = await new LibraryConnectionFactory(bed.Library.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            var migrations = db.Database.GetMigrations().ToList();
            Assert.Equal(33, migrations.FindIndex(name => name.EndsWith("_ItemPairs", StringComparison.Ordinal)) + 1);
            await db.GetService<IMigrator>().MigrateAsync(migrations[31], cancellationToken: Token);

            // As schema 32 had it: both files are found, and no trace of the pairs is left.
            Assert.Equal(0, await CountAsync(db, """SELECT count(*) AS "Value" FROM "search_document" WHERE "excluded" = 1"""));
            Assert.Equal(0, await CountAsync(db, """SELECT count(*) AS "Value" FROM "sqlite_master" WHERE "name" LIKE '%item_pair%' OR "name" = 'ix_media_item_path_nocase'"""));
        }

        bed.Library.ReleaseConnections();
        await bed.Library.OpenAgainAsync();
        await bed.Session.SetCurrentAsync(Library);
        await updater.UpdateAsync(Library, [], Token);

        Assert.Equal(Domain.Libraries.Library.CurrentSchemaVersion, Library.Library.SchemaVersion);
        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
        await AssertEditedAsync(jpeg, "kept");
        Assert.Equal([jpeg.Id], await SearchAsync(new SearchQuery { Text = "IMG" }));
    }

    private static Task<int> CountAsync(LibraryDbContext db, string sql) => db.Database.SqlQueryRaw<int>(sql).SingleAsync(Token);

    private static TechnicalMetadata Metadata(MediaItem item, string format, DateTime? capturedAt, DateTakenSource source = DateTakenSource.ExifDateTimeOriginal) =>
        new() { ItemId = item.Id, ExtractedAt = LibraryTestBed.Start, ContainerFormat = format, DateTaken = capturedAt, DateTakenSource = capturedAt is null ? null : source };

    private async Task<(MediaItem Raw, MediaItem Jpeg)> AddPairAsync()
    {
        var raw = await AddAsync("a/IMG_1.CR3");
        var jpeg = await AddAsync("a/IMG_1.jpg");
        await updater.UpdateAsync(Library, [], Token);
        Assert.Equal(jpeg.Id, await MainOfAsync(raw));
        return (raw, jpeg);
    }

    private async Task<MediaItem> AddAsync(string path, string? title = null, float[]? vector = null, DateTime? capturedAt = null, DateTakenSource source = DateTakenSource.ExifDateTimeOriginal)
    {
        var item = await bed.AddItemAsync(
            ++number,
            title,
            vector,
            item =>
            {
                item.Relocate(item.FolderId, RelativePath.From(path));
                item.ChangeStatus(MediaItemStatus.Pending, bed.Library.Clock.Tick());
            });
        var format = Path.GetExtension(path).ToUpperInvariant() switch
        {
            ".JPG" => RawPairing.JpegFormat,
            ".HEIC" => RawPairing.HeicFormat,
            _ => RawPairing.RawFormat,
        };
        await Library.Items.ReplaceTechnicalMetadataAsync(Metadata(item, format, capturedAt ?? Shot, source), Token);
        return item;
    }

    private async Task MoveAsync(MediaItem item, string path)
    {
        var stored = (await Library.Items.GetAsync(item.Id, Token))!;
        stored.Relocate(stored.FolderId, RelativePath.From(path));
        await Library.Items.UpdateAsync(stored, Token);
    }

    private async Task SetStatusAsync(MediaItem item, MediaItemStatus status)
    {
        var stored = (await Library.Items.GetAsync(item.Id, Token))!;
        stored.ChangeStatus(status, bed.Library.Clock.Tick());
        await Library.Items.UpdateAsync(stored, Token);
    }

    private async Task EditAsync(MediaItem item, string tag)
    {
        await Library.Metadata.UpdateAsync(item.Id, metadata => metadata.AddTag(TagName.From(tag), bed.Library.Clock.Tick()), Token);
        await Library.Metadata.UpdateAsync(item.Id, metadata => metadata.EditValue(DescriptiveField.Title, FieldValue.FromText(tag), bed.Library.Clock.Tick()), Token);
        await Library.Items.SetFavoriteAsync([item.Id], true, bed.Library.Clock.Tick(), Token);
        var collection = (await Library.Collections.GetAllAsync(Token)).FirstOrDefault()?.Id;
        if (collection is null)
        {
            var created = Collection.Create("Trip", bed.Library.Clock.Tick());
            await Library.Collections.AddAsync(created, Token);
            collection = created.Id;
        }

        await Library.Collections.AddMembershipsAsync([new(collection.Value, item.Id)], bed.Library.Clock.Tick(), Token);
    }

    private async Task AssertEditedAsync(MediaItem item, string tag)
    {
        var metadata = await Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal([tag], metadata.Tags.Select(assigned => assigned.Tag.Value));
        Assert.Equal(FieldValue.FromText(tag), metadata.GetEffectiveValue(DescriptiveField.Title)?.Value);
        Assert.True((await Library.Items.GetAsync(item.Id, Token))!.IsFavorite);
        Assert.Single(await Library.Collections.GetMembershipsAsync([item.Id], Token));
    }

    private async Task<Id<MediaItem>?> MainOfAsync(MediaItem item) =>
        (await Library.Pairs.GetMainItemsAsync([item.Id], Token)).TryGetValue(item.Id, out var main) ? main : null;

    private async Task<HashSet<Id<MediaItem>>> SearchAsync(SearchQuery query) =>
        [.. (await bed.SearchAsync(query)).Hits.Select(hit => hit.ItemId)];
}

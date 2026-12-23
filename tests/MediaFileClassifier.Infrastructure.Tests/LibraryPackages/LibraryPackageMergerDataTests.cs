using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Files;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// The merge rules for what belongs to an item's file (technical metadata, keyframes, transcripts, embeddings) and to
/// the library (collections, saved searches), one test per scenario (E07-S09-T03).
/// </summary>
public sealed class LibraryPackageMergerDataTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = LibraryTestBed.Start;

    // Both beds register the same model name, so the package's search model is the library's.
    private static readonly PackageMergeOptions Installed = new() { IsInstalled = IsClip, IsSearchModel = IsClip };
    private readonly TemporaryFolder output = new();
    private LibraryTestBed source = null!;
    private LibraryTestBed target = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string PackagePath => output.Combine("merge" + LibraryPackageFormat.Extension);

    public async ValueTask InitializeAsync()
    {
        source = await LibraryTestBed.CreateAsync();
        target = await LibraryTestBed.CreateAsync();
        await source.Library.UpdateSettingsAsync(settings => settings with { ActiveSearchModelId = source.Model.Id }, Token);
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        await target.DisposeAsync();
        output.Dispose();
    }

    [Fact]
    public async Task TechnicalMetadata_TargetHasNone_IsAdded()
    {
        var (from, to) = await PairAsync();
        var incoming = new TechnicalMetadata
        {
            ItemId = from.Id,
            Width = 4000,
            Height = 3000,
            Orientation = ImageOrientation.Rotate90,
            Duration = TimeSpan.FromSeconds(2.5),
            FrameRate = 29.97,
            HasAudio = true,
            DateTaken = new DateTime(2024, 7, 1, 9, 30, 0, DateTimeKind.Unspecified),
            DateTakenOffset = TimeSpan.FromHours(3),
            DateTakenSource = Enum.GetValues<DateTakenSource>()[0],
            CameraMake = "Canon",
            Location = new GeoLocation(55.75, 37.62, 150),
            RawMetadataJson = """{"Make":"Canon"}""",
            Warnings = [new ExtractionWarning("Truncated", "fine"), new ExtractionWarning("Other")],
            ExtractedAt = T0,
        };
        await source.Library.Items.ReplaceTechnicalMetadataAsync(incoming, Token);

        var result = await MergeAsync(null, (from, to));

        var stored = (await target.Library.Items.GetTechnicalMetadataAsync(to.Id, Token))!;
        Assert.Equal(incoming.Warnings, stored.Warnings);
        Assert.Equal(incoming with { ItemId = to.Id, Warnings = stored.Warnings }, stored);
        Assert.Equal(PackageItemChangeKinds.Technical, Assert.Single(result.Changes).Kinds);
    }

    [Fact]
    public async Task TechnicalMetadata_TargetHasItsOwn_IsKept()
    {
        var (from, to) = await PairAsync();
        await source.Library.Items.ReplaceTechnicalMetadataAsync(new TechnicalMetadata { ItemId = from.Id, Width = 1, ExtractedAt = T0.AddDays(5) }, Token);
        await target.Library.Items.ReplaceTechnicalMetadataAsync(new TechnicalMetadata { ItemId = to.Id, Width = 2, ExtractedAt = T0 }, Token);

        var result = await MergeAsync(null, (from, to));

        Assert.Equal(2, (await target.Library.Items.GetTechnicalMetadataAsync(to.Id, Token))!.Width);
        Assert.Empty(result.Changes);
    }

    [Fact]
    public async Task Keyframes_AreAddedOnlyWhenTheLibraryHasNone_AndTwiceWithTheirOwnIds()
    {
        var (from, to) = await PairAsync();
        var (from2, to2) = await PairAsync(2);
        var copy = target.NewItem(3);
        await target.Library.Items.AddAsync(copy, Token);
        await source.Library.Keyframes.ReplaceAsync(from.Id, [Frame(from, 0), Frame(from, 1)], Token);
        await source.Library.Keyframes.ReplaceAsync(from2.Id, [Frame(from2, 0)], Token);
        await target.Library.Keyframes.ReplaceAsync(to2.Id, [Frame(to2, 0), Frame(to2, 1), Frame(to2, 2)], Token);

        var result = await MergeAsync(null, (from, to), (from, copy), (from2, to2));

        var first = await target.Library.Keyframes.GetForItemAsync(to.Id, Token);
        var second = await target.Library.Keyframes.GetForItemAsync(copy.Id, Token);
        Assert.Equal([0, 1], first.Select(frame => frame.Index));
        Assert.Equal(first.Select(frame => frame.Timestamp), second.Select(frame => frame.Timestamp));
        Assert.Empty(first.Select(frame => frame.Id).Intersect(second.Select(frame => frame.Id)));
        Assert.Equal(3, (await target.Library.Keyframes.GetForItemAsync(to2.Id, Token)).Count);
        Assert.Equal([to.Id, copy.Id], result.ItemsWithNewKeyframes);
    }

    [Fact]
    public async Task Transcript_ComesWithItsAppliedRun_AndIsSearchable()
    {
        var (from, to) = await PairAsync();
        await TranscribeAsync(source, from, T0.AddDays(2), "hello there");

        await MergeAsync(null, (from, to));

        var stored = (await target.Library.Transcripts.GetAsync(to.Id, Token))!;
        Assert.Equal("hello there", Assert.Single(stored.Segments).Text);
        Assert.Equal((await target.Library.Metadata.GetAsync(to.Id, Token)).GetActiveRun(AnalyzerKeys.Transcript)!.Id, stored.Transcript.RunId);
        Assert.Contains(to.Id, (await target.Library.Transcripts.FindMatchingSegmentsAsync([to.Id], ["hello"], Token)).Keys);
    }

    [Fact]
    public async Task Transcript_OfAnOlderRun_IsIgnored()
    {
        var (from, to) = await PairAsync();
        await TranscribeAsync(source, from, T0.AddDays(1), "theirs");
        await TranscribeAsync(target, to, T0.AddDays(2), "mine");

        await MergeAsync(null, (from, to));

        Assert.Equal("mine", Assert.Single((await target.Library.Transcripts.GetAsync(to.Id, Token))!.Segments).Text);
    }

    [Fact]
    public async Task AppliedRun_StoresADoneAnalyzerState()
    {
        var (from, to) = await PairAsync();
        await TranscribeAsync(source, from, T0.AddDays(1), "hello");
        target.Clock.Advance(TimeSpan.FromDays(3));

        await MergeAsync(null, (from, to));

        var state = Assert.Single(await target.Library.AnalyzerStates.GetForItemAsync(to.Id, Token));
        Assert.Equal((AnalyzerKeys.Transcript, AnalyzerStatus.Done, target.Clock.GetUtcNow()), (state.Analyzer, state.Status, state.UpdatedAt));
        Assert.Equal((await target.Library.Metadata.GetAsync(to.Id, Token)).GetActiveRun(AnalyzerKeys.Transcript)!.Id, state.RunId);
    }

    [Fact]
    public async Task Embeddings_OfTheSearchModel_AreImportedAnnouncedAndMakeAPendingItemIndexed()
    {
        var (from, to) = await PairAsync(targetChange: item => item.ChangeStatus(MediaItemStatus.Pending, T0));
        await EmbedAsync(source, from, [1, 0, 0, 0]);
        var announced = new List<CommittedEmbeddings>();
        target.Library.Embeddings.Changed += (_, e) => announced.AddRange(e.Changes);

        var result = await MergeAsync(Installed, (from, to));

        var embedding = Assert.Single(await target.Library.Embeddings.GetAsync(to.Id, Token));
        Assert.Equal(target.Model.Id, embedding.ModelId);
        Assert.Equal([1f, 0, 0, 0], embedding.Vector.ToArray());
        Assert.Equal(embedding.Id, Assert.Single(Assert.Single(announced).Embeddings.Embeddings).Id);
        Assert.Equal(MediaItemStatus.Indexed, (await target.Library.Items.GetAsync(to.Id, Token))!.Status);
        Assert.Contains(await target.Library.AnalyzerStates.GetForItemAsync(to.Id, Token), state => state is { Analyzer: AnalyzerKeys.Embedding, Status: AnalyzerStatus.Done });
        Assert.Equal(1, result.EmbeddedCount);
        Assert.Empty(result.ItemsToEmbed);
    }

    [Fact]
    public async Task Embeddings_TargetHasItsOwnForTheModel_AreKept()
    {
        var (from, to) = await PairAsync();
        await EmbedAsync(source, from, [1, 0, 0, 0]);
        await EmbedAsync(target, to, [0, 1, 0, 0]);

        var result = await MergeAsync(Installed, (from, to));

        var kept = Assert.Single(await target.Library.Embeddings.GetAsync(to.Id, Token));
        Assert.Equal([0f, 1, 0, 0], kept.Vector.ToArray());
        Assert.Empty(result.Changes);
    }

    [Fact]
    public async Task Embeddings_OfAModelThatIsNotInstalled_AreLeftOutAndTheItemIsReturnedForEmbedding()
    {
        var (from, to) = await PairAsync(targetChange: item => item.ChangeStatus(MediaItemStatus.Pending, T0));
        await EmbedAsync(source, from, [1, 0, 0, 0]);

        var result = await MergeAsync(new PackageMergeOptions { IsSearchModel = model => model.ModelName == "siglip" }, (from, to));

        Assert.Empty(await target.Library.Embeddings.GetAsync(to.Id, Token));
        Assert.Equal(["clip"], result.UnavailableModels);
        Assert.Equal([to.Id], result.ItemsToEmbed);
        Assert.Equal(MediaItemStatus.Pending, (await target.Library.Items.GetAsync(to.Id, Token))!.Status);
    }

    [Fact]
    public async Task Embeddings_OfAnotherLengthThanTheModels_AreSkippedAndCounted()
    {
        var (from, to) = await PairAsync(targetChange: item => item.ChangeStatus(MediaItemStatus.Pending, T0));
        await EmbedAsync(source, from, [1, 0, 0, 0]);
        await source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, PackagePath, cancellationToken: Token);
        await using (var connection = new SqliteConnection($"Data Source={PackagePath};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE embeddings SET dimension = 2, vector = zeroblob(4)";
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Token));
        }

        var result = await target.Library.PackageMerger.MergeAsync(PackagePath, [new(from.Id.Value, to.Id)], Installed, cancellationToken: Token);

        Assert.Empty(await target.Library.Embeddings.GetAsync(to.Id, Token));
        Assert.Equal(1, result.SkippedRows);
        Assert.Equal([to.Id], result.ItemsToEmbed);
    }

    [Fact]
    public async Task Embeddings_NoSearchModelInstalled_QueuesNothing()
    {
        var (from, to) = await PairAsync(targetChange: item => item.ChangeStatus(MediaItemStatus.Pending, T0));

        Assert.Empty((await MergeAsync(null, (from, to))).ItemsToEmbed);
    }

    [Fact]
    public async Task Embeddings_PerFrame_AttachToTheLibrarysKeyframeWithTheSameIndex()
    {
        var (from, to) = await PairAsync();
        Keyframe[] theirs = [Frame(from, 0), Frame(from, 1)];
        var mine = Frame(to, 0);
        await source.Library.Keyframes.ReplaceAsync(from.Id, theirs, Token);
        await target.Library.Keyframes.ReplaceAsync(to.Id, [mine], Token);
        await source.Library.Embeddings.ReplaceAsync(
            from.Id,
            source.Model.Id,
            [
                Embedding.Create(from.Id, source.Model, EmbeddingKind.Image, [1, 0, 0, 0], T0, theirs[0].Id),
                Embedding.Create(from.Id, source.Model, EmbeddingKind.Image, [0, 1, 0, 0], T0, theirs[1].Id),
            ],
            Token);

        await MergeAsync(Installed, (from, to));

        var embedding = Assert.Single(await target.Library.Embeddings.GetAsync(to.Id, Token));
        Assert.Equal(mine.Id, embedding.KeyframeId);
        Assert.Equal([1f, 0, 0, 0], embedding.Vector.ToArray());
    }

    [Fact]
    public async Task Collections_MatchByIdThenByNameUnderTheSameParent_ElseAreCreated()
    {
        var (from, to) = await PairAsync();
        var shared = Collection.Create("Trips", T0);
        var summer = Collection.Create("Summer", shared.Id, T0);
        var renamed = Collection.Create("Their name", T0);
        await AddAsync(source, shared, summer, renamed);
        await source.Library.Collections.AddMembershipsAsync([new(summer.Id, from.Id), new(renamed.Id, from.Id)], T0.AddDays(1), Token);

        var trips = Collection.Create("TRIPS", T0);
        var topSummer = Collection.Create("summer", T0);
        await AddAsync(target, trips, topSummer, new Collection(renamed.Id, "My name", null, T0));

        var result = await MergeAsync(null, (from, to));

        var all = await target.Library.Collections.GetAllAsync(Token);
        Assert.Equal(4, all.Count);
        var created = all.Single(collection => collection.Id == summer.Id);
        Assert.Equal(trips.Id, created.ParentId);
        Assert.Equal("My name", all.Single(collection => collection.Id == renamed.Id).Name);
        Assert.Equal(
            new[] { summer.Id.Value, renamed.Id.Value }.Order(),
            (await target.Library.Collections.GetMembershipsAsync([to.Id], Token)).Select(membership => membership.CollectionId.Value).Order());
        Assert.Equal((1, 2, 1), (result.LibraryData.CollectionsAdded, result.LibraryData.CollectionsMatched, result.LibraryData.CollectionsKeptName));
        Assert.Equal(2, Assert.Single(result.Changes).CollectionsAdded);
    }

    [Fact]
    public async Task Memberships_AreCombined_InThePackagesOrderAfterTheLibrarys()
    {
        var (from1, to1) = await PairAsync(1);
        var (from2, to2) = await PairAsync(2);
        var (from3, to3) = await PairAsync(3);
        var theirs = Collection.Create("Trips", T0);
        var mine = Collection.Create("Trips", T0);
        await AddAsync(source, theirs);
        await AddAsync(target, mine);
        await source.Library.Collections.AddMembershipsAsync([new(theirs.Id, from3.Id), new(theirs.Id, from1.Id), new(theirs.Id, from2.Id)], T0.AddDays(1), Token);
        await target.Library.Collections.AddMembershipsAsync([new(mine.Id, to1.Id)], T0, Token);

        await MergeAsync(null, (from1, to1), (from2, to2), (from3, to3));

        var members = (await target.Library.Collections.GetMembershipsAsync([to1.Id, to2.Id, to3.Id], Token)).OrderBy(membership => membership.Position).ToList();
        Assert.Equal([to1.Id, to3.Id, to2.Id], members.Select(membership => membership.ItemId));
        Assert.Equal([T0, T0.AddDays(1), T0.AddDays(1)], members.Select(membership => membership.AddedAt));
    }

    [Fact]
    public async Task CollectionCover_IsTakenOnlyWithoutOneAndWhenItsItemMatched()
    {
        var (from, to) = await PairAsync();
        var (unmatched, own) = await PairAsync(2);
        var open = Collection.Create("Open", T0);
        open.SetCoverItem(from.Id);
        var covered = Collection.Create("Covered", T0);
        covered.SetCoverItem(from.Id);
        var missing = Collection.Create("Missing", T0);
        missing.SetCoverItem(unmatched.Id);
        await AddAsync(source, open, covered, missing);
        var mine = Collection.Create("Covered", T0);
        mine.SetCoverItem(own.Id);
        await AddAsync(target, mine);

        await MergeAsync(null, (from, to));

        var covers = (await target.Library.Collections.GetAllAsync(Token)).ToDictionary(collection => collection.Name, collection => collection.CoverItemId);
        Assert.Equal(to.Id, covers["Open"]);
        Assert.Equal(own.Id, covers["Covered"]);
        Assert.Null(covers["Missing"]);
    }

    [Fact]
    public async Task WithoutLibraryData_OnlyTheMergedItemsCollectionsComeIn()
    {
        var (from, to) = await PairAsync();
        var parent = Collection.Create("Trips", T0);
        var used = Collection.Create("Summer", parent.Id, T0);
        await AddAsync(source, parent, used, Collection.Create("Empty", T0));
        await source.Library.Collections.AddMembershipsAsync([new(used.Id, from.Id)], T0, Token);
        await source.Library.SavedSearches.AddAsync(TextSearch("Dogs"), Token);

        await MergeAsync(new PackageMergeOptions { IncludeLibraryData = false }, (from, to));

        Assert.Equal(["Summer", "Trips"], (await target.Library.Collections.GetAllAsync(Token)).Select(collection => collection.Name).Order());
        Assert.Empty(await target.Library.SavedSearches.GetAllAsync(Token));
    }

    [Fact]
    public async Task SavedSearch_New_IsAddedWithItsMappedFilters()
    {
        var search = SavedSearch.Create("Dogs", SavedSearchQuery.ForText("dog", "theirs", SortMode.Date, false), T0);
        await source.Library.SavedSearches.AddAsync(search, Token);
        var changed = 0;
        target.Library.SavedSearches.Changed += (_, _) => changed++;

        var result = await MergeAsync(new PackageMergeOptions { MapFilters = (filters, _) => new(filters + "-mapped", 1) });

        var stored = Assert.Single(await target.Library.SavedSearches.GetAllAsync(Token));
        Assert.Equal((search.Id, "Dogs", "theirs-mapped", SortMode.Date), (stored.Id, stored.Name, stored.Query.FiltersJson, stored.Query.Sort));
        Assert.Equal((1, 0, 1), (result.LibraryData.SavedSearchesAdded, result.LibraryData.SavedSearchesRenamed, result.LibraryData.SavedSearchesWithDroppedFilters));
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task SavedSearch_NameInUse_IsAddedAsImported_AndARepeatImportSaysNothing()
    {
        await source.Library.SavedSearches.AddAsync(TextSearch("Dogs"), Token);
        await target.Library.SavedSearches.AddAsync(TextSearch("dogs"), Token);
        await target.Library.SavedSearches.AddAsync(TextSearch("Dogs (imported)"), Token);

        var first = await MergeAsync(null);
        var again = await MergeAsync(null);

        Assert.Equal(["Dogs (imported 2)", "Dogs (imported)", "dogs"], (await target.Library.SavedSearches.GetAllAsync(Token)).Select(search => search.Name).Order(StringComparer.Ordinal));
        Assert.Equal(1, first.LibraryData.SavedSearchesRenamed);
        Assert.Equal(new PackageLibraryDataResult(), again.LibraryData);
    }

    [Fact]
    public async Task SavedSearch_NameInUseAtTheMaximumLength_IsShortened()
    {
        var name = new string('x', SavedSearch.MaxNameLength);
        await source.Library.SavedSearches.AddAsync(TextSearch(name), Token);
        await target.Library.SavedSearches.AddAsync(TextSearch(name), Token);

        await MergeAsync(null);

        Assert.Contains(await target.Library.SavedSearches.GetAllAsync(Token), search => search.Name.Length == SavedSearch.MaxNameLength && search.Name.EndsWith(" (imported)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SavedSearch_DiffersOnEachSide_KeepsTheLibrarys()
    {
        var theirs = TextSearch("Dogs");
        await source.Library.SavedSearches.AddAsync(theirs, Token);
        await target.Library.SavedSearches.AddAsync(new SavedSearch(theirs.Id, "Dogs", SavedSearchQuery.ForText("puppy", null, SortMode.Relevance, true), T0), Token);

        var result = await MergeAsync(null);

        Assert.Equal("puppy", Assert.Single(await target.Library.SavedSearches.GetAllAsync(Token)).Query.Text);
        Assert.Equal(1, result.LibraryData.SavedSearchesKept);
    }

    [Fact]
    public async Task SavedSearch_ByPicture_ComesWithItsPictureAndMappedModel_AndIsTheSameNextTime()
    {
        var query = SavedSearchQuery.ForImage(@"C:\Pictures\q.jpg", new[] { 0.1f, 0.2f, 0.3f, 0.4f }, source.Model.Id, new byte[] { 1, 2, 3 }, null, SortMode.Relevance, true);
        await source.Library.SavedSearches.AddAsync(SavedSearch.Create("Like this", query, T0), Token);

        await MergeAsync(null);
        var again = await MergeAsync(null);

        var stored = Assert.Single(await target.Library.SavedSearches.GetAllAsync(Token)).Query;
        Assert.Equal((SavedSearchKind.Image, "q.jpg", target.Model.Id), (stored.Kind, stored.ImageName, stored.ImageModelId!.Value));
        Assert.Equal([1, 2, 3], stored.ImageCopy!.Value.ToArray());
        Assert.Equal(0, again.LibraryData.SavedSearchesKept);
    }

    [Fact]
    public async Task SavedSearch_FindSimilar_KeepsItsMatchedItems_AndIsSkippedWithoutAny()
    {
        var (from, to) = await PairAsync();
        var (unmatched, _) = await PairAsync(2);
        await source.Library.SavedSearches.AddAsync(Similar("Some", from.Id, unmatched.Id), Token);
        await source.Library.SavedSearches.AddAsync(Similar("None", unmatched.Id), Token);

        var result = await MergeAsync(null, (from, to));

        var stored = Assert.Single(await target.Library.SavedSearches.GetAllAsync(Token));
        Assert.Equal("Some", stored.Name);
        Assert.Equal([to.Id], stored.Query.SimilarItemIds);
        Assert.Equal((1, 1), (result.LibraryData.SavedSearchesAdded, result.LibraryData.SavedSearchesSkipped));
    }

    [Fact]
    public async Task RepeatMerge_OfEverything_ChangesNothingTheSecondTime()
    {
        var (from, to) = await PairAsync();
        await source.Library.Items.ReplaceTechnicalMetadataAsync(new TechnicalMetadata { ItemId = from.Id, Width = 1, ExtractedAt = T0 }, Token);
        await source.Library.Keyframes.ReplaceAsync(from.Id, [Frame(from, 0)], Token);
        await TranscribeAsync(source, from, T0.AddDays(1), "hello");
        await EmbedAsync(source, from, [1, 0, 0, 0]);
        var trips = Collection.Create("Trips", T0);
        await AddAsync(source, trips);
        await source.Library.Collections.AddMembershipsAsync([new(trips.Id, from.Id)], T0, Token);
        await MergeAsync(Installed, (from, to));

        var again = await MergeAsync(Installed, (from, to));

        Assert.Empty(again.Changes);
        Assert.Equal(new PackageLibraryDataResult { CollectionsMatched = 1 }, again.LibraryData);
    }

    [Fact]
    public async Task RepeatMerge_OfEverything_LeavesTheDatabaseAsItWas()
    {
        var pairs = await FillAsync();
        await MergeAsync(Installed, pairs);
        var before = await DumpAsync();
        target.Clock.Advance(TimeSpan.FromDays(1));

        await MergeAsync(Installed, pairs);

        Assert.Equal(before, await DumpAsync());
    }

    [Fact]
    public async Task Failure_AfterEveryItemMerged_LeavesTheDatabaseAsItWas()
    {
        var pairs = await FillAsync();
        var before = await DumpAsync();
        var options = Installed with { MapFilters = (_, _) => throw new InvalidOperationException("Failed on purpose.") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => MergeAsync(options, pairs));

        Assert.Equal(before, await DumpAsync());
        Assert.NotEqual(0, (await MergeAsync(Installed, pairs)).MergedCount);
    }

    [Fact]
    public async Task Embeddings_OfAnInstalledModelSearchDoesNotUse_AreImported_AndTheItemStillWaitsForTheSearchModel()
    {
        var (from, to) = await PairAsync(targetChange: item => item.ChangeStatus(MediaItemStatus.Pending, T0));
        await EmbedAsync(source, from, [1, 0, 0, 0]);

        var result = await MergeAsync(new PackageMergeOptions { IsInstalled = IsClip, IsSearchModel = model => model.ModelName == "siglip" }, (from, to));

        Assert.Equal(target.Model.Id, Assert.Single(await target.Library.Embeddings.GetAsync(to.Id, Token)).ModelId);
        Assert.Equal([to.Id], result.ItemsToEmbed);
        Assert.Equal(MediaItemStatus.Pending, (await target.Library.Items.GetAsync(to.Id, Token))!.Status);
        Assert.Empty(await target.Library.AnalyzerStates.GetForItemAsync(to.Id, Token));
    }

    [Fact]
    public async Task Collection_NamedLikeOneThePackageAlsoHas_IsKeptApart()
    {
        var (from, to) = await PairAsync();
        var (from2, to2) = await PairAsync(2);
        var shared = Collection.Create("Travel", T0);
        var added = Collection.Create("Trips", T0);
        await AddAsync(source, shared, added);
        await source.Library.Collections.AddMembershipsAsync([new(shared.Id, from.Id), new(added.Id, from2.Id)], T0, Token);
        await AddAsync(target, new Collection(shared.Id, "Trips", null, T0));

        await MergeAsync(null, (from, to), (from2, to2));
        var again = await MergeAsync(null, (from, to), (from2, to2));

        var names = (await target.Library.Collections.GetAllAsync(Token)).ToDictionary(collection => collection.Id, collection => collection.Name);
        Assert.Equal((2, "Trips", "Trips (imported)"), (names.Count, names[shared.Id], names[added.Id]));
        Assert.Equal(added.Id, Assert.Single(await target.Library.Collections.GetMembershipsAsync([to2.Id], Token)).CollectionId);
        Assert.Equal(new PackageLibraryDataResult { CollectionsMatched = 2, CollectionsKeptName = 1 }, again.LibraryData);
    }

    [Fact]
    public async Task FailingListener_AfterTheCommit_StillReturnsTheResult()
    {
        var (from, to) = await PairAsync();
        await EmbedAsync(source, from, [1, 0, 0, 0]);
        var raised = 0;
        target.Library.Embeddings.Changed += (_, _) =>
        {
            raised++;
            throw new InvalidOperationException("Failed on purpose.");
        };

        var result = await MergeAsync(Installed, (from, to));

        Assert.Equal((1, 1), (raised, result.EmbeddedCount));
        Assert.Single(await target.Library.Embeddings.GetAsync(to.Id, Token));
    }

    [Fact]
    public async Task Collections_ThatAreEachOthersParent_AreCreatedWithoutTheLoop()
    {
        var first = Collection.Create("First", T0);
        var second = Collection.Create("Second", first.Id, T0);
        await AddAsync(source, first, second);
        await source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, PackagePath, cancellationToken: Token);
        await using (var connection = new SqliteConnection($"Data Source={PackagePath};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE collections SET parent_id = (SELECT id FROM collections WHERE name = 'Second') WHERE name = 'First'";
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Token));
        }

        await target.Library.PackageMerger.MergeAsync(PackagePath, [], cancellationToken: Token);

        Assert.Single(await target.Library.Collections.GetAllAsync(Token), collection => collection.ParentId is null);
        Assert.Equal(2, (await target.Library.Collections.GetAllAsync(Token)).Count);
    }

    private static bool IsClip(ModelRegistration model) => model.ModelName == "clip";

    private static Keyframe Frame(MediaItem item, int index) => new(Id<Keyframe>.New(), item.Id, index, TimeSpan.FromSeconds(index), index, 42UL);

    private static SavedSearch TextSearch(string name) => SavedSearch.Create(name, SavedSearchQuery.ForText("dog", null, SortMode.Relevance, true), T0);

    private static SavedSearch Similar(string name, params Id<MediaItem>[] items) =>
        SavedSearch.Create(name, SavedSearchQuery.ForSimilar(items, "beach.jpg", null, SortMode.Relevance, true), T0);

    private static Task EmbedAsync(LibraryTestBed bed, MediaItem item, float[] vector) =>
        bed.Library.Embeddings.ReplaceAsync(item.Id, bed.Model.Id, [Embedding.Create(item.Id, bed.Model, EmbeddingKind.Image, vector, T0)], Token);

    private static async Task AddAsync(LibraryTestBed bed, params Collection[] collections)
    {
        foreach (var collection in collections)
        {
            Assert.True(await bed.Library.Collections.AddAsync(collection, Token));
        }
    }

    private static async Task TranscribeAsync(LibraryTestBed bed, MediaItem item, DateTimeOffset completedAt, string text)
    {
        var run = new AnalysisRun(
            Id<AnalysisRun>.New(), item.Id, AnalyzerKeys.Transcript, "local", bed.Model.Id, "1", null, completedAt.AddMinutes(-1), completedAt,
            AnalysisRunStatus.Completed, null, isActive: false, rejectedAt: null);
        await bed.Library.AnalyzerStates.StoreTranscriptRunAsync(
            run,
            [AiFieldValue.For(run, DescriptiveField.Transcript, FieldValue.FromText(text), null, completedAt)],
            1,
            AnalyzerState.Done(item.Id, AnalyzerKeys.Transcript, run.Id, completedAt),
            new ItemTranscript(
                new Transcript(item.Id, run.Id, TranscriptKind.Speech, "en", completedAt),
                [new TranscriptSegment(item.Id, 0, TimeSpan.Zero, TimeSpan.FromSeconds(2), text)]),
            staged: false,
            Token);
    }

    private async Task<(MediaItem From, MediaItem To)> PairAsync(int number = 1, Action<MediaItem>? targetChange = null)
    {
        var from = source.NewItem(number);
        var to = target.NewItem(number);
        targetChange?.Invoke(to);
        await source.Library.Items.AddAsync(from, Token);
        await target.Library.Items.AddAsync(to, Token);
        return (from, to);
    }

    // Something of every kind, with the first package item in the library twice, and data on both sides.
    private async Task<(MediaItem From, MediaItem To)[]> FillAsync()
    {
        var (from, to) = await PairAsync(1, item => item.ChangeStatus(MediaItemStatus.Pending, T0));
        var (from2, to2) = await PairAsync(2, item => item.MarkReviewed(ReviewOutcome.Accepted, T0.AddDays(1)));
        var copy = target.NewItem(3);
        await target.Library.Items.AddAsync(copy, Token);
        foreach (var item in new[] { from, from2 })
        {
            await source.Library.Items.ReplaceTechnicalMetadataAsync(new TechnicalMetadata { ItemId = item.Id, Width = 1, ExtractedAt = T0 }, Token);
            await source.Library.Keyframes.ReplaceAsync(item.Id, [Frame(item, 0)], Token);
            await TranscribeAsync(source, item, T0.AddDays(2), "hello");
            await EmbedAsync(source, item, [1, 0, 0, 0]);
            await source.Library.Metadata.UpdateAsync(
                item.Id,
                metadata =>
                {
                    metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Theirs"), T0.AddDays(2));
                    metadata.AddTag(TagName.From("beach"), T0.AddDays(2));
                    metadata.RejectTag(TagName.From("dog"), T0.AddDays(2));
                },
                Token);
        }

        await source.Library.Metadata.UpdateAsync(from.Id, metadata => metadata.RejectActiveRun(AnalyzerKeys.Transcript, T0.AddDays(3)), Token);
        await TranscribeAsync(target, to2, T0.AddDays(1), "mine");
        await target.Library.Metadata.UpdateAsync(
            to2.Id,
            metadata =>
            {
                metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Mine"), T0);
                metadata.AddTag(TagName.From("dog"), T0);
            },
            Token);
        var trips = Collection.Create("Trips", T0);
        trips.SetCoverItem(from.Id);
        await AddAsync(source, trips);
        await source.Library.Collections.AddMembershipsAsync([new(trips.Id, from.Id), new(trips.Id, from2.Id)], T0, Token);
        await source.Library.SavedSearches.AddAsync(
            SavedSearch.Create("Dogs", SavedSearchQuery.ForText("dog", "filters", SortMode.Relevance, true), T0), Token);
        await source.Library.SavedSearches.AddAsync(Similar("Like it", from.Id), Token);
        await target.Library.SavedSearches.AddAsync(TextSearch("Dogs"), Token);
        return [(from, to), (from, copy), (from2, to2)];
    }

    // Every row of every table of the library's database, search indexes included.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Table names of the test's own database.")]
    private async Task<List<string>> DumpAsync()
    {
        await using var connection = new SqliteConnection($"Data Source={target.Temporary.DatabasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND sql NOT LIKE 'CREATE VIRTUAL%' AND name NOT LIKE '%\\_data' ESCAPE '\\' AND name NOT LIKE '%\\_idx' ESCAPE '\\' ORDER BY name";
        var tables = new List<string>();
        await using (var names = await command.ExecuteReaderAsync(Token))
        {
            while (await names.ReadAsync(Token))
            {
                tables.Add(names.GetString(0));
            }
        }

        Assert.Contains(tables, table => table.Contains("saved_search", StringComparison.OrdinalIgnoreCase));
        var rows = new List<string>();
        foreach (var table in tables)
        {
            command.CommandText = $"SELECT * FROM \"{table}\"";
            await using var reader = await command.ExecuteReaderAsync(Token);
            while (await reader.ReadAsync(Token))
            {
                rows.Add(table + ": " + string.Join('|', Enumerable.Range(0, reader.FieldCount)
                    .Select(column => reader.GetValue(column) is byte[] bytes ? Convert.ToHexString(bytes) : reader.GetValue(column).ToString())));
            }
        }

        rows.Sort(StringComparer.Ordinal);
        return rows;
    }

    private async Task<PackageMergeResult> MergeAsync(PackageMergeOptions? options, params (MediaItem From, MediaItem To)[] pairs)
    {
        await source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, PackagePath, cancellationToken: Token);
        return await target.Library.PackageMerger.MergeAsync(
            PackagePath,
            [.. pairs.Select(pair => new PackageMergePair(pair.From.Id.Value, pair.To.Id))],
            options,
            cancellationToken: Token);
    }
}

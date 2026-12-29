using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Search;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.Infrastructure.Tests.Media;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Search.CountFacets;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.FindSimilar;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// The facet counts (E10-S06-T01, MFC-767): the count of a value is what ticking it finds, for every filter with counts.
/// </summary>
public sealed class FacetCountTests : IAsyncLifetime
{
    private static readonly FilterGroup[] AllGroups = Enum.GetValues<FilterGroup>();

    private readonly List<MediaItem> items = [];
    private SearchTestBed bed = null!;
    private FilterRegistry registry = null!;
    private QueryMapper operators = null!;
    private SemanticQueryEncoder encoder = null!;
    private Collection parent = null!;
    private Collection child = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        bed = await SearchTestBed.CreateAsync();
        var formats = FormatTestSupport.CreateRegistry();
        registry = new FilterRegistry(
        [
            new MediaTypeFilter(), new FileFormatFilter(formats), new OrientationFilter(), new ReviewStateFilter(), new StatusFilter(),
            new FolderFilter(bed.Session), new CollectionFilter(bed.Session), new TagsFilter(bed.Session), new FavoriteFilter(),
            new HasDuplicatesFilter(), new HasLocationFilter(), new ContainsTextFilter(), new ContainsSpeechFilter(),
            new NewSuggestionsFilter(), new OutdatedAnalysisFilter(), new HideOfflineFilter(), new DurationFilter(),
        ]);
        operators = new QueryMapper(registry, formats);
        encoder = new SemanticQueryEncoder(new AiProviderRegistry([], bed.Library.Clock), bed.Session, bed.Library.Clock);

        // Twelve items whose properties repeat with different periods, so the filters overlap in many ways.
        string[] extensions = ["jpg", "png", "mp4", "gif"];
        for (var i = 0; i < 12; i++)
        {
            var now = bed.Library.Clock.Tick();
            var item = MediaItem.Discover(
                bed.Library.Folder.Id,
                RelativePath.From($"{(i % 3 == 0 ? "trip/day" : "trip")}/{i}.{extensions[i % 4]}"),
                (MediaType)(i % 3),
                1000,
                now,
                now,
                (UInt128)(i + 1) * 7919,
                now);
            item.SetFavorite(i % 2 == 0, now);
            item.ChangeStatus(MediaItemStatus.Pending, now);
            item.ChangeStatus(i == 11 ? MediaItemStatus.Excluded : i % 5 == 0 ? MediaItemStatus.Missing : MediaItemStatus.Indexed, now);
            if (i % 4 == 1)
            {
                item.MarkReviewed(i % 8 == 1 ? ReviewOutcome.Accepted : ReviewOutcome.Edited, now);
            }

            await bed.Library.Library.Items.AddAsync(item, Token);
            if (i != 7)
            {
                await bed.Library.Library.Items.UpdateAsync(
                    item,
                    new TechnicalMetadata
                    {
                        ItemId = item.Id,
                        Width = i % 3 == 0 ? 100 : 200,
                        Height = 100 + (50 * (i % 4)),
                        Location = i % 4 == 0 ? new GeoLocation(52.5, 13.4) : null,
                        ExtractedAt = now,
                    },
                    Token);
            }

            await bed.Library.Library.Metadata.UpdateAsync(
                item.Id,
                metadata =>
                {
                    metadata.EditValue(DescriptiveField.Title, FieldValue.FromText(i % 3 == 1 ? "sunset beach" : "sunset"), now);
                    if (i % 2 == 1)
                    {
                        metadata.AddTag(TagName.From("sea"), now);
                    }

                    if (i % 3 == 0)
                    {
                        // Two rows of one item under one key: the tag, and a tag whose other-language form it is.
                        metadata.AddTag(TagName.From("giraffe"), now);
                        metadata.AddTag(TagName.From("Жираф"), now);
                    }

                    if (i % 5 == 0)
                    {
                        metadata.EditValue(DescriptiveField.OcrText, FieldValue.FromText("OPEN"), now);
                    }
                },
                Token);
            items.Add(item);
        }

        var collections = bed.Library.Library.Collections;
        parent = Collection.Create("Parent", bed.Library.Clock.Tick());
        await collections.AddAsync(parent, Token);
        child = Collection.Create("Child", parent.Id, bed.Library.Clock.Tick());
        await collections.AddAsync(child, Token);
        await collections.AddMembershipsAsync(
            [new(parent.Id, items[0].Id), new(parent.Id, items[1].Id), new(child.Id, items[1].Id), new(child.Id, items[2].Id), new(child.Id, items[11].Id)],
            bed.Library.Clock.Tick(),
            Token);
    }

    public async ValueTask DisposeAsync()
    {
        encoder.Dispose();
        await bed.DisposeAsync();
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("", "type")]
    [InlineData("", "type,favorite,orientation")]
    [InlineData("", "tags-any")]
    [InlineData("", "tags-all")]
    [InlineData("", "folder,collection")]
    [InlineData("", "review,status,location,text")]
    [InlineData("beach", "")]
    [InlineData("beach", "type,tags-all")]
    [InlineData("sunset -beach", "favorite")]
    [InlineData("type:image sunset", "favorite")]
    public async Task ACount_IsWhatTickingTheValueFinds(string text, string filters)
    {
        var state = StateOf(filters);

        var counts = (await CountAsync(new SearchMediaQuery { Text = text, Filters = state })).Filters;

        // Every filter with counts is there, and the ones the design leaves out aren't.
        Assert.Equal(registry.Available.OfType<IFacetFilter>().Select(filter => filter.Id).Order(), counts.Keys.Order());
        Assert.DoesNotContain(HideOfflineFilter.FilterId, counts.Keys);
        Assert.DoesNotContain("duration", counts.Keys);
        foreach (var (id, facet) in counts)
        {
            Assert.False(facet.LimitReached);
            foreach (var (value, count) in facet.Counts)
            {
                // An operator in the text wins over the panel, so the value is ticked there.
                var searched = text.StartsWith("type:", StringComparison.Ordinal) && id == MediaTypeFilter.FilterId ? "sunset" : text;
                var ticked = await SearchAsync(new SearchMediaQuery { Text = searched, Filters = Tick(state, id, value) });
                Assert.True(ticked == count, $"{id} = {value}: counted {count}, found {ticked}");
            }
        }

        // The data must not make this pass by finding nothing.
        Assert.Contains(counts.Values, facet => facet.Counts.Values.Any(count => count > 0));
    }

    [Fact]
    public async Task TheScope_LimitsTheCounts()
    {
        var search = new SearchMediaQuery { Filter = new SearchFilter { CollectionId = parent.Id } };

        var counts = (await CountAsync(search)).Filters;

        Assert.Equal(2, counts[FolderFilter.FilterId].Counts.Values.Single());
        Assert.Equal(1, counts[CollectionFilter.FilterId].Counts[child.Id.ToString()]);
    }

    [Fact]
    public async Task ACollectionWithItsSubCollections_CountsAnItemInBothOnce()
    {
        var deep = SubOptionValue.With(parent.Id.ToString());

        var counts = await CountAsync(new SearchMediaQuery(), values: new() { [CollectionFilter.FilterId] = [parent.Id.ToString(), deep, "not-a-collection"] });

        var collection = Assert.Single(counts.Filters).Value.Counts;
        Assert.Equal(2, collection[parent.Id.ToString()]);
        Assert.Equal(3, collection[deep]);
        Assert.Equal(0, collection["not-a-collection"]);
    }

    [Fact]
    public async Task OnlyTheGroupsAsked_AreCounted()
    {
        var counts = await CountAsync(new SearchMediaQuery(), [FilterGroup.Media]);

        Assert.All(counts.Filters.Keys, id => Assert.Equal(FilterGroup.Media, registry.Find(id)!.Group));
        Assert.Contains(MediaTypeFilter.FilterId, counts.Filters.Keys);
    }

    [Fact]
    public async Task TagsAndCollections_AreCountedOnlyWhenNamed()
    {
        var counts = (await CountAsync(new SearchMediaQuery(), AllGroups)).Filters;

        Assert.DoesNotContain(TagsFilter.FilterId, counts.Keys);
        Assert.DoesNotContain(CollectionFilter.FilterId, counts.Keys);
        Assert.Contains(FolderFilter.FilterId, counts.Keys);
    }

    [Fact]
    public async Task HasDuplicates_LooksUpTheItemFirst_WithoutPlannerStatistics()
    {
        // Reading every open group for each item takes over 15 seconds at 100,000 items (MFC-767).
        var sql = new SearchSql();
        var condition = new HasDuplicatesFilter().ToSql(new BooleanValue(true), sql);
        await using var db = await new LibraryConnectionFactory(bed.Library.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token);
        await db.Database.OpenConnectionAsync(Token);
        await using var command = db.Database.GetDbConnection().CreateCommand();
#pragma warning disable CA2100 // The filter's own SQL.
        command.CommandText = $"""EXPLAIN QUERY PLAN SELECT count(*) FROM "search_document" d WHERE {condition}""";
#pragma warning restore CA2100

        var plan = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(Token))
        {
            while (await reader.ReadAsync(Token))
            {
                plan.Add(reader.GetString(3));
            }
        }

        Assert.Contains(plan, step => step.Contains("IX_duplicate_group_member_item_id", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, step => step.Contains("IX_duplicate_group_state", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FindSimilar_CountsTheItemsFound_WithoutTheSource()
    {
        foreach (var item in items.Take(4))
        {
            await bed.SetVectorAsync(item, [1, item == items[0] ? 0 : 0.1f, 0, 0]);
        }

        var similar = new FindSimilarQuery([items[0].Id]);
        var found = await new FindSimilarQueryHandler(bed.Index, bed.Session, registry).Handle(similar, Token);
        var counts = await Handler().Handle(new CountFacetsQuery(similar, [FilterGroup.Media]), Token);

        Assert.Equal(3, found.TotalCount);
        Assert.Equal(3, counts.Filters[MediaTypeFilter.FilterId].Counts.Values.Sum());
    }

    [Fact]
    public async Task FindSimilar_OfAnItemWithoutAVector_HasNoCounts()
    {
        var counts = await Handler().Handle(new CountFacetsQuery(new FindSimilarQuery([items[0].Id]), AllGroups), Token);

        Assert.Empty(counts.Filters);
    }

    [Theory]
    [InlineData(2, null, false, true)]
    [InlineData(4, null, false, false)]
    [InlineData(2, 0.5f, false, true)]
    [InlineData(3, 0.5f, false, false)]
    [InlineData(3, 0.5f, true, true)]
    public async Task LimitReached_OnlyWhenAResultThatWouldShowMayBeCut(int limit, float? cut, bool includeLessRelevant, bool expected)
    {
        // Two similar items and one that's not.
        await bed.SetVectorAsync(items[0], [1, 0, 0, 0]);
        await bed.SetVectorAsync(items[1], [1, 0.1f, 0, 0]);
        await bed.SetVectorAsync(items[2], [0, 1, 0, 0]);
        var query = new SearchQuery
        {
            Vector = bed.Vector(1, 0, 0, 0),
            Ranking = new SearchRankingOptions { CandidateLimit = limit },
            RelevanceCut = cut is { } similarity ? CutAt(similarity) : null,
            IncludeLessRelevant = includeLessRelevant,
        };

        var results = await bed.SearchAsync(query);
        var facet = Assert.Single(await ReadAsync(query, new MediaTypeFilter()));

        Assert.Equal(expected, results.LimitReached);
        Assert.Equal(expected, facet.LimitReached);
        Assert.Equal(results.TotalCount, facet.Counts.Values.Sum());
    }

    [Fact]
    public async Task LimitReached_WhenTheKeywordListIsFull()
    {
        var query = new SearchQuery { Text = "sunset", Vector = bed.Vector(1, 0, 0, 0), Ranking = new SearchRankingOptions { CandidateLimit = 3 } };

        Assert.True((await bed.SearchAsync(query)).LimitReached);
        Assert.False((await bed.SearchAsync(query with { Vector = null })).LimitReached);
    }

    [Fact]
    public async Task AFailingFilter_LeavesOnlyItsOwnNumbersOut()
    {
        var counted = await ReadAsync(new SearchQuery(), new MediaTypeFilter(), new SqlFilter("no_such_function(1)"), new StatusFilter());

        Assert.Equal([MediaTypeFilter.FilterId, StatusFilter.FilterId], counted.Select(facet => facet.FilterId));
    }

    [Fact]
    public async Task AFailingSearch_GivesNoCounts_AndNoError()
    {
        await bed.SetVectorAsync(items[0], [1, 0, 0, 0]);
        var broken = new SearchFilter { Conditions = [new FilterCondition(new SqlFilter("no_such_function(1)"), new MultiSelectValue(["a"]))] };

        Assert.Empty(await ReadAsync(new SearchQuery { Vector = bed.Vector(1, 0, 0, 0), Filter = broken }, new MediaTypeFilter()));
    }

    [Fact]
    public async Task Cancelling_StopsARunningCount()
    {
        // Never ends by itself.
        var filter = new SqlFilter("(WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n) SELECT max(i) FROM n) > 0");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var counting = bed.Library.Library.Search.CountFacetsAsync(new FacetScope(SearchFilter.None), [new FacetRequest(filter, ["a"])], cancellation.Token);
        await filter.Used.Task.WaitAsync(Token);
        await Task.Yield();

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => counting.WaitAsync(TimeSpan.FromSeconds(30), Token));

        // The connection went back to the pool without the stop handler.
        Assert.Equal(11, (await CountAsync(new SearchMediaQuery())).Filters[MediaTypeFilter.FilterId].Counts.Values.Sum());
    }

    [Fact]
    public async Task AfterTheTimeLimit_TheFinishedCountsAreKept()
    {
        var clock = new ManualClock();
        var index = new StuckIndex();
        var counting = Handler(index, clock).Handle(new CountFacetsQuery(new SearchMediaQuery(), AllGroups), Token);
        await index.Stuck.Task.WaitAsync(Token);
        Assert.False(counting.IsCompleted);

        clock.Advance(CountFacetsQuery.TimeLimit);

        Assert.Equal("first", Assert.Single((await counting).Filters).Key);
    }

    [Fact]
    public async Task TheTimeLimit_HoldsWhenAStepDoesNotStop()
    {
        var clock = new ManualClock();
        var index = new StuckIndex { IgnoresCancelling = true };
        var counting = Handler(index, clock).Handle(new CountFacetsQuery(new SearchMediaQuery(), AllGroups), Token);
        await index.Stuck.Task.WaitAsync(Token);

        clock.Advance(CountFacetsQuery.TimeLimit);

        Assert.Equal("first", Assert.Single((await counting.WaitAsync(TimeSpan.FromSeconds(30), Token)).Filters).Key);
        Assert.True(index.Token.IsCancellationRequested);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_IsNotTakenForTheTimeLimit(bool stepIgnoresIt)
    {
        var index = new StuckIndex { IgnoresCancelling = stepIgnoresIt };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var counting = Handler(index).Handle(new CountFacetsQuery(new SearchMediaQuery(), AllGroups), cancellation.Token);
        await index.Stuck.Task.WaitAsync(Token);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => counting.WaitAsync(TimeSpan.FromSeconds(30), Token));
        Assert.True(index.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task ACutSearch_LeavesOutTheValuesItDidNotFind()
    {
        var index = new StuckIndex { EndsAtOnce = true };

        var counts = await Handler(index).Handle(new CountFacetsQuery(new SearchMediaQuery(), AllGroups), Token);

        Assert.Equal(new Dictionary<string, int> { ["found"] = 2 }, counts.Filters["first"].Counts);
    }

    private static SemanticRelevanceCut CutAt(float similarity) => new(10, similarity);

    private FilterState StateOf(string names) =>
        names.Split(',', StringSplitOptions.RemoveEmptyEntries).Aggregate(FilterState.Empty, (state, name) => name switch
        {
            "type" => state.Set(MediaTypeFilter.FilterId, new MultiSelectValue(["Image", "Video"])),
            "favorite" => state.Set(FavoriteFilter.FilterId, new BooleanValue(true)),
            "orientation" => state.Set(OrientationFilter.FilterId, new MultiSelectValue([OrientationFilter.Landscape])),
            "tags-any" => state.Set(TagsFilter.FilterId, new IncludeExcludeValue(["sea"], null, matchAll: false)),
            "tags-all" => state.Set(TagsFilter.FilterId, new IncludeExcludeValue(["sea"], ["lake"], matchAll: true)),
            "folder" => state.Set(FolderFilter.FilterId, new FolderValue([FolderFilter.ValueOf(bed.Library.Folder.Id)], includeSubfolders: true)),
            "collection" => state.Set(CollectionFilter.FilterId, new MultiSelectValue([SubOptionValue.With(parent.Id.ToString())])),
            "review" => state.Set(ReviewStateFilter.FilterId, new MultiSelectValue([ReviewStateFilter.Accepted, ReviewStateFilter.Edited])),
            "status" => state.Set(StatusFilter.FilterId, new MultiSelectValue([StatusFilter.Indexed, StatusFilter.Missing])),
            "location" => state.Set(HasLocationFilter.FilterId, new BooleanValue(false)),
            "text" => state.Set(ContainsTextFilter.FilterId, new BooleanValue(true)),
            _ => throw new ArgumentOutOfRangeException(nameof(names), name, null),
        });

    // The state after picking only this value, or adding it to tags that must all match.
    private FilterState Tick(FilterState state, string id, string value) => state.Set(id, (registry.Find(id)!.Kind, state.Get(id)) switch
    {
        (FilterValueKind.Boolean, _) => new BooleanValue(value == IYesNoFacet.Yes),
        (FilterValueKind.IncludeExclude, IncludeExcludeValue tags) => new IncludeExcludeValue(tags.MatchAll ? [.. tags.Include, value] : [value], tags.Exclude, tags.MatchAll),
        (FilterValueKind.IncludeExclude, _) => new IncludeExcludeValue([value], null, matchAll: false),
        (FilterValueKind.Folder, _) => new FolderValue([value], includeSubfolders: true),
        _ => new MultiSelectValue([value]),
    });

    private CountFacetsQueryHandler Handler(ISearchIndex? index = null, TimeProvider? time = null) =>
        new(index ?? bed.Index, bed.Session, encoder, registry, operators, time ?? bed.Library.Clock, NullLogger<CountFacetsQueryHandler>.Instance);

    // Without groups and values, everything the panel could show: tags and collections are only counted when named.
    private Task<FacetCountResults> CountAsync(SearchMediaQuery search, FilterGroup[]? groups = null, Dictionary<string, IReadOnlyList<string>>? values = null)
    {
        if (groups is null && values is null)
        {
            groups = AllGroups;
            values = new()
            {
                [TagsFilter.FilterId] = ["sea", "lake", "giraffe", "Жираф"],
                [CollectionFilter.FilterId] = [parent.Id.ToString(), child.Id.ToString()],
            };
        }

        return Handler().Handle(new CountFacetsQuery(search, groups ?? []) { Values = values ?? [] }, Token);
    }

    private async Task<int> SearchAsync(SearchMediaQuery search) =>
        (await new SearchMediaQueryHandler(bed.Index, encoder, registry, operators, NullLogger<SearchMediaQueryHandler>.Instance).Handle(search, Token)).TotalCount;

    private async Task<List<FacetCounts>> ReadAsync(SearchQuery query, params IFacetFilter[] filters)
    {
        var requests = new List<FacetRequest>();
        foreach (var filter in filters)
        {
            requests.Add(new FacetRequest(filter, await filter.GetFacetValuesAsync(Token)));
        }

        var counts = new List<FacetCounts>();
        await foreach (var facet in bed.Index.CountFacetsAsync(query, requests, Token))
        {
            counts.Add(facet);
        }

        return counts;
    }

    // A filter with one value and its own SQL.
    private sealed class SqlFilter(string condition) : FilterDefinition<MultiSelectValue>, IListFacet
    {
        public TaskCompletionSource Used { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override string Id => "sql";

        public override string DisplayNameKey => "Filter_Sql";

        public override int Order => 1;

        public override FilterValueKind Kind => FilterValueKind.MultiSelect;

        public ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<FilterOption>>([new FilterOption("a")]);

        protected override string? ToSql(MultiSelectValue value, IFilterSql sql)
        {
            Used.TrySetResult();
            return condition;
        }
    }

    // Counts one filter of a cut search, then never ends.
    private sealed class StuckIndex : ISearchIndex
    {
        [SuppressMessage("Usage", "CS0067:Event is never used", Justification = "The interface needs it.")]
        public event EventHandler? VectorStateChanged
        {
            add { }
            remove { }
        }

        public bool EndsAtOnce { get; init; }

        public bool IgnoresCancelling { get; init; }

        public CancellationToken Token { get; private set; }

        public TaskCompletionSource Stuck { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public VectorIndexState VectorState => VectorIndexState.Ready;

        public Task<SearchResults> SearchAsync(SearchQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RebuildAsync(IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<FacetCounts> CountFacetsAsync(
            SearchQuery query,
            IReadOnlyList<FacetRequest> facets,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Token = cancellationToken;
            yield return new FacetCounts("first", new Dictionary<string, int> { ["found"] = 2, ["none"] = 0 }, LimitReached: true);
            Stuck.TrySetResult();
            if (!EndsAtOnce)
            {
                await new TaskCompletionSource().Task.WaitAsync(IgnoresCancelling ? CancellationToken.None : cancellationToken);
            }
        }
    }
}

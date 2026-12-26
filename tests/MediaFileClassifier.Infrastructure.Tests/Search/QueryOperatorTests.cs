using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Media;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// Query operators (E09-S10-T02) against a real library and search index: each filter operator gives the same filter
/// value, and so the same results, as the equivalent choice in the filter panel; phrases, excluded words and
/// field-restricted words hold for every result.
/// </summary>
public sealed class QueryOperatorTests(QueryOperatorTests.Library library) : IClassFixture<QueryOperatorTests.Library>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void FilterIds_AreTheRegisteredFiltersIds()
    {
        Assert.Equal(MediaTypeFilter.FilterId, QueryFilterIds.MediaType);
        Assert.Equal(FileFormatFilter.FilterId, QueryFilterIds.FileFormat);
        Assert.Equal(FavoriteFilter.FilterId, QueryFilterIds.Favorite);
        Assert.Equal(DateFilter.FilterId, QueryFilterIds.Date);
        Assert.Equal(FolderFilter.FilterId, QueryFilterIds.Folder);
        Assert.Equal(CollectionFilter.FilterId, QueryFilterIds.Collection);
        Assert.Equal(TagsFilter.FilterId, QueryFilterIds.Tags);
    }

    [Fact]
    public async Task EachFilterOperator_GivesTheSameValueAndResultsAsTheEquivalentFilter()
    {
        foreach (var (text, id, value) in library.EquivalentFilters())
        {
            var mapping = await library.Mapper.MapAsync(QueryParser.Parse(text), Token);
            Assert.True(mapping.Hints.Count == 0, $"{text}: {string.Join(", ", mapping.Hints)}");
            Assert.True(FilterState.Empty.Set(id, value).Equals(mapping.Filters), $"{text} doesn't set the filter's value.");

            var byOperator = await library.SearchAsync(new SearchMediaQuery { Text = text });
            var byFilter = await library.SearchAsync(new SearchMediaQuery { Filters = FilterState.Empty.Set(id, value) });

            Assert.True(byFilter.SequenceEqual(byOperator), $"{text}: [{string.Join(", ", byOperator)}] by operator, [{string.Join(", ", byFilter)}] by filter.");
            Assert.NotEmpty(byFilter);
            Assert.NotEqual(library.All.Count, byFilter.Length);
        }
    }

    [Fact]
    public async Task Operators_ReplaceThePanelsValueForTheirFilter_AndKeepTheOthers()
    {
        var panel = FilterState.Empty
            .Set(QueryFilterIds.MediaType, new MultiSelectValue([nameof(MediaType.Image)]))
            .Set(QueryFilterIds.Favorite, new BooleanValue(true));

        var names = await library.SearchAsync(new SearchMediaQuery { Text = "type:animated", Filters = panel });

        Assert.Equal(["anim"], names);
    }

    [Fact]
    public async Task SeveralOperators_AllHold()
    {
        Assert.Equal(["anim"], await library.SearchAsync(new SearchMediaQuery { Text = "favorite:yes after:2022 -tag:beach" }));
        Assert.Equal(["beach", "clip"], await library.SearchAsync(new SearchMediaQuery { Text = "tag:beach before:2024 collection:trips" }));
    }

    [Theory]
    [InlineData("\"red car\"", new[] { "beach", "webp" })]
    [InlineData("car", new[] { "beach", "clip", "webp" })]
    [InlineData("car -\"red car\"", new[] { "clip" })]
    [InlineData("-cat", new[] { "anim", "beach", "category", "clip", "webp" })]
    [InlineData("-\"car red\" -tag", new[] { "anim", "beach", "category", "webp" })]
    [InlineData("ocr:red", new[] { "webp" })]
    [InlineData("ocr:inv", new[] { "anim" })]
    [InlineData("ocr:\"private property\"", new[] { "anim" })]
    [InlineData("-ocr:red car", new[] { "beach", "clip" })]
    [InlineData("filename:IMG", new[] { "webp" })]
    [InlineData("text:car", new[] { "beach", "clip" })]
    [InlineData("text:property", new string[0])]
    public async Task TextOperators_HoldForEveryResult(string text, string[] expected)
    {
        Assert.Equal(expected, await library.SearchAsync(new SearchMediaQuery { Text = text }));
    }

    [Theory]
    [InlineData("after:2024 before:2023")]
    [InlineData("after:2023 before:2023")]
    public async Task DatesThatLeaveNoRange_AreIgnoredWithAHint(string text)
    {
        var mapping = await library.Mapper.MapAsync(QueryParser.Parse(text), Token);

        Assert.True(mapping.Filters.IsEmpty);
        Assert.All(mapping.Hints, hint => Assert.Equal(QueryHintKind.Contradiction, hint.Kind));
        Assert.Equal(2, mapping.Hints.Count);
    }

    [Fact]
    public async Task UnknownFolderOrCollection_IsPlainTextWithAHint()
    {
        var mapping = await library.Mapper.MapAsync(QueryParser.Parse("dog folder:Nowhere collection:Nothing"), Token);

        Assert.True(mapping.Filters.IsEmpty);
        Assert.Equal("dog folder:Nowhere collection:Nothing", mapping.Text);
        Assert.Equal([new QueryHint(new QuerySpan(4, 14), QueryHintKind.NotFound), new QueryHint(new QuerySpan(19, 18), QueryHintKind.NotFound)], mapping.Hints);
    }

    [Fact]
    public async Task OperatorOfAFilterThatIsntRegistered_IsPlainTextWithAHint()
    {
        // The test bed registers the media type and file format filters only.
        var mapping = await SearchTestBed.Operators.MapAsync(QueryParser.Parse("type:video tag:beach"), Token);

        Assert.Equal(FilterState.Empty.Set(QueryFilterIds.MediaType, new MultiSelectValue(["Video"])), mapping.Filters);
        Assert.Equal("tag:beach", mapping.Text);
        Assert.Equal([new QueryHint(new QuerySpan(11, 9), QueryHintKind.Unavailable)], mapping.Hints);
    }

    [Fact]
    public async Task ContradictingOperators_AreIgnoredWithAHint_AndUnknownFormatsArePlainText()
    {
        var mapping = await SearchTestBed.Operators.MapAsync(QueryParser.Parse("type:video -type:video format:xyz"), Token);

        Assert.True(mapping.Filters.IsEmpty);
        Assert.Equal("format:xyz", mapping.Text);
        Assert.Equal(
            [
                new QueryHint(new QuerySpan(0, 10), QueryHintKind.Contradiction),
                new QueryHint(new QuerySpan(11, 11), QueryHintKind.Contradiction),
                new QueryHint(new QuerySpan(23, 10), QueryHintKind.InvalidValue),
            ],
            mapping.Hints);
    }

    [Fact]
    public async Task TextParts_GiveTheSearchTextAndTheTextConditions()
    {
        var mapping = await SearchTestBed.Operators.MapAsync(QueryParser.Parse("dog \"red car\" -cat -\"blue sky\" ocr:inv -filename:tmp text:\"old town\" foo:bar"), Token);

        Assert.Equal("dog red car inv old town foo:bar", mapping.Text);
        Assert.Equal(
            [
                new TextMatch("red car"),
                new TextMatch("cat", Exclude: true),
                new TextMatch("blue sky", Exclude: true),
                new TextMatch("inv", SearchFields.OcrText, Prefix: true),
                new TextMatch("tmp", SearchFields.FileName, Exclude: true),
                new TextMatch("old town", SearchFields.Title | SearchFields.Description | SearchFields.Tags | SearchFields.Transcript | SearchFields.Other),
            ],
            mapping.TextMatches);
        Assert.Equal([new QueryHint(new QuerySpan(69, 7), QueryHintKind.UnknownField)], mapping.Hints);
    }

    [Fact]
    public async Task FiltersWrittenAsOperators_MapBackToTheSameFilters()
    {
        var state = library.EquivalentFilters().Aggregate(FilterState.Empty, (state, filter) => state.Set(filter.Id, filter.Value));

        var operators = await library.Mapper.ToOperatorsAsync(state, Token);
        var mapping = await library.Mapper.MapAsync(QueryParser.Parse(QueryFormatter.Format(operators.Nodes)), Token);

        Assert.Empty(operators.Unexpressed);
        Assert.Equal(state, mapping.Filters);
    }

    [Fact]
    public async Task FiltersWithoutAnOperator_AreListed()
    {
        var state = FilterState.Empty
            .Set(QueryFilterIds.Date, new DateRangeValue(DateFilter.ThisYear, null, null))
            .Set(QueryFilterIds.Tags, new IncludeExcludeValue(["a", "b"], [], matchAll: false))
            .Set(QueryFilterIds.Folder, new FolderValue([library.FolderId.ToString()], includeSubfolders: false))
            .Set(QueryFilterIds.Collection, new MultiSelectValue([library.Trips.ToString()]))
            .Set("status", new MultiSelectValue(["Indexed"]));

        var operators = await library.Mapper.ToOperatorsAsync(state, Token);

        Assert.Empty(operators.Nodes);
        Assert.Equal(["collection", "date", "folder", "status", "tags"], operators.Unexpressed.Order(StringComparer.Ordinal));
    }

    public sealed class Library : IAsyncLifetime
    {
        private readonly Dictionary<Id<MediaItem>, string> names = [];
        private SearchTestBed bed = null!;
        private SemanticQueryEncoder encoder = null!;
        private SearchMediaQueryHandler handler = null!;
        private Id<Collection> work;

        public QueryMapper Mapper { get; private set; } = null!;

        public IReadOnlyCollection<string> All => names.Values;

        public Id<IndexedFolder> FolderId => bed.Library.Folder.Id;

        public Id<Collection> Trips { get; private set; }

        public IEnumerable<(string Text, string Id, FilterValue Value)> EquivalentFilters()
        {
            static DateTimeOffset Day(int year, int month) => new(new DateTime(year, month, 1));
            var folder = FolderId.ToString();
            return
            [
                ("type:video", QueryFilterIds.MediaType, new MultiSelectValue(["Video"])),
                ("type:photo type:gif", QueryFilterIds.MediaType, new MultiSelectValue(["Image", "AnimatedImage"])),
                ("-type:video", QueryFilterIds.MediaType, new MultiSelectValue(["Image", "AnimatedImage"])),
                ("format:jpg", QueryFilterIds.FileFormat, new MultiSelectValue(["jpeg"])),
                ("ext:.PNG format:gif", QueryFilterIds.FileFormat, new MultiSelectValue(["png", "gif"])),
                ("format:tif ext:dib format:jpg", QueryFilterIds.FileFormat, new MultiSelectValue(["tiff", "bmp", "jpeg"])),
                ("-format:jpeg", QueryFilterIds.FileFormat, new MultiSelectValue(["png", "gif", "webp", "tiff", "raw", "bmp", "heic", "avif", "mp4", "mov", "mkv", "webm", "avi"])),
                ("favorite:yes", QueryFilterIds.Favorite, new BooleanValue(true)),
                ("fav:no", QueryFilterIds.Favorite, new BooleanValue(false)),
                ("-favorite:yes", QueryFilterIds.Favorite, new BooleanValue(false)),
                ("after:2023", QueryFilterIds.Date, new DateRangeValue(null, Day(2024, 1), null)),
                ("before:2023-06", QueryFilterIds.Date, new DateRangeValue(null, null, Day(2023, 6))),
                ("after:2022 before:2024", QueryFilterIds.Date, new DateRangeValue(null, Day(2023, 1), Day(2024, 1))),
                ("-after:2022", QueryFilterIds.Date, new DateRangeValue(null, null, Day(2023, 1))),
                ("tag:beach", QueryFilterIds.Tags, new IncludeExcludeValue(["beach"], [], matchAll: true)),
                ("tag:BEACH tags:sea", QueryFilterIds.Tags, new IncludeExcludeValue(["BEACH", "sea"], [], matchAll: true)),
                ("-tag:dog", QueryFilterIds.Tags, new IncludeExcludeValue([], ["dog"], matchAll: true)),
                ("folder:photos/a", QueryFilterIds.Folder, new FolderValue([folder + "/a"], includeSubfolders: true)),
                ("folder:D:\\Photos\\b", QueryFilterIds.Folder, new FolderValue([folder + "/b"], includeSubfolders: true)),
                ("collection:trips", QueryFilterIds.Collection, new MultiSelectValue([SubOptionValue.With(Trips.ToString())])),
                ("collection:Work", QueryFilterIds.Collection, new MultiSelectValue([SubOptionValue.With(work.ToString())])),
            ];
        }

        public async Task<string[]> SearchAsync(SearchMediaQuery query)
        {
            var results = await handler.Handle(query with { Limit = SearchQuery.MaxLimit }, Token);
            return [.. results.Hits.Select(hit => names[hit.ItemId]).Order(StringComparer.Ordinal)];
        }

        public async ValueTask InitializeAsync()
        {
            bed = await SearchTestBed.CreateAsync();
            var formats = FormatTestSupport.CreateRegistry();
            var filters = new FilterRegistry(
            [
                new MediaTypeFilter(),
                new FileFormatFilter(formats),
                new FavoriteFilter(),
                new DateFilter(bed.Library.Clock),
                new FolderFilter(bed.Session),
                new CollectionFilter(bed.Session),
                new TagsFilter(bed.Session),
            ]);
            Mapper = new QueryMapper(filters, formats);
            encoder = new SemanticQueryEncoder(new AiProviderRegistry([], bed.Library.Clock), bed.Session, bed.Library.Clock);
            handler = new SearchMediaQueryHandler(bed.Index, encoder, filters, Mapper, NullLogger<SearchMediaQueryHandler>.Instance);

            var beach = await AddAsync("beach", "a/beach.jpg", MediaType.Image, 2022, 6, favorite: true, title: "Red car on the beach", tags: ["Beach", "Sea"]);
            var clip = await AddAsync("clip", "a/sub/clip.mp4", MediaType.Video, 2023, 3, title: "car red", tags: ["Beach"]);
            var anim = await AddAsync("anim", "b/anim.gif", MediaType.AnimatedImage, 2023, 11, favorite: true, ocr: "private property invoice", tags: ["Dog"]);
            await AddAsync("cat", "b/cat.png", MediaType.Image, 2024, 5, title: "a cat", tags: ["Tag"]);
            await AddAsync("category", "b/category.png", MediaType.Image, 2024, 7, title: "category");
            await AddAsync("webp", "c/IMG_0005.webp", MediaType.Image, 2025, 1, ocr: "red car");

            var collections = bed.Library.Library.Collections;
            var now = bed.Library.Clock.Tick();
            var trips = Collection.Create("Trips", now);
            var child = Collection.Create("Summer", trips.Id, now);
            var workCollection = Collection.Create("Work", now);
            foreach (var collection in new[] { trips, child, workCollection })
            {
                await collections.AddAsync(collection, Token);
            }

            (Trips, work) = (trips.Id, workCollection.Id);
            await collections.AddMembershipsAsync([new MembershipKey(trips.Id, beach.Id), new MembershipKey(child.Id, clip.Id), new MembershipKey(workCollection.Id, anim.Id)], now, Token);
        }

        public async ValueTask DisposeAsync()
        {
            encoder.Dispose();
            await bed.DisposeAsync();
        }

        private async Task<MediaItem> AddAsync(string name, string path, MediaType type, int year, int month, bool favorite = false, string? title = null, string? ocr = null, string[]? tags = null)
        {
            var date = new DateTimeOffset(year, month, 15, 12, 0, 0, TimeSpan.Zero);
            var item = MediaItem.Discover(bed.Library.Folder.Id, RelativePath.From(path), type, 1000, date, date, (UInt128)(names.Count + 1) * 7919, LibraryTestBed.Start);
            if (favorite)
            {
                item.SetFavorite(true, bed.Library.Clock.Tick());
            }

            await bed.Library.Library.Items.AddAsync(item, Token);
            await bed.Library.Library.Metadata.UpdateAsync(
                item.Id,
                metadata =>
                {
                    if (title is not null)
                    {
                        metadata.EditValue(DescriptiveField.Title, FieldValue.FromText(title), bed.Library.Clock.Tick());
                    }

                    if (ocr is not null)
                    {
                        metadata.EditValue(DescriptiveField.OcrText, FieldValue.FromText(ocr), bed.Library.Clock.Tick());
                    }

                    foreach (var tag in tags ?? [])
                    {
                        metadata.AddTag(TagName.From(tag), bed.Library.Clock.Tick());
                    }
                },
                Token);
            names[item.Id] = name;
            return item;
        }
    }
}

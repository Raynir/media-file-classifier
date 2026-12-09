using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.History;
using MediaFileClassifier.UseCases.Search.History.ClearRecentSearches;
using MediaFileClassifier.UseCases.Search.History.GetRecentSearches;
using MediaFileClassifier.UseCases.Search.History.LoadRecentSearchImage;
using MediaFileClassifier.UseCases.Search.History.RecordSearch;
using MediaFileClassifier.UseCases.Search.History.RemoveRecentSearch;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Tests.Libraries;
using MediaFileClassifier.UseCases.Tests.Search.Filters;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Search.History;

/// <summary>
/// Tests for the use cases behind the Recent section and the Search settings (E09-S08-T02, T03): reading the history
/// with what is still available, removing one entry, clearing all, and reading a stored picture back.
/// </summary>
public sealed class RecentSearchHandlerTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly FilterState Videos = FilterState.Empty.Set("type", new MultiSelectValue(["Video"]));

    private readonly FakeLibrarySession session = new();
    private readonly FakeOpenLibrary library = new(LibraryLayout.FromDirectory(@"C:\lib.mfc"), "Test");
    private readonly FakeImageStore images = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private FakeSearchHistoryRepository History => (FakeSearchHistoryRepository)library.SearchHistory;

    public ValueTask DisposeAsync() => library.DisposeAsync();

    [Fact]
    public async Task GetRecent_NewestFirst_WithFiltersRead_AndAvailabilityOfSimilarAndImageEntries()
    {
        await session.SetCurrentAsync(library);
        var kept = Item("kept.jpg");
        var gone = Id<MediaItem>.New();
        library.ItemList.Items.Add(kept);
        var pictureFile = images.Add();
        await RecordAsync(Entry(SearchHistoryMode.Text, text: "beach", filters: Videos, minutes: 1));
        await RecordAsync(Entry(SearchHistoryMode.Similar, ids: [kept.Id], source: "kept.jpg", minutes: 2));
        await RecordAsync(Entry(SearchHistoryMode.Similar, ids: [gone], source: "gone.jpg", minutes: 3));
        await RecordAsync(Entry(SearchHistoryMode.Image, source: "a.png", imageFile: pictureFile, minutes: 4));
        await RecordAsync(Entry(SearchHistoryMode.Image, source: "b.png", imageFile: "missing.webp", minutes: 5));

        var recent = await Handler().Handle(new GetRecentSearchesQuery(), Token);

        Assert.Equal(["b.png", "a.png", "gone.jpg", "kept.jpg", string.Empty], recent.Select(search => search.SourceName ?? string.Empty));
        Assert.Equal([false, true, false, true, true], recent.Select(search => search.IsAvailable));
        Assert.Equal(Videos, recent[^1].Filters);
        Assert.Equal("beach", recent[^1].Text);
    }

    [Fact]
    public async Task GetRecent_WithoutALibrary_IsEmpty() =>
        Assert.Empty(await Handler().Handle(new GetRecentSearchesQuery(), Token));

    [Fact]
    public async Task Remove_DeletesTheEntry_AndItsPictureCopy_ButKeepsOthers()
    {
        await session.SetCurrentAsync(library);
        var first = images.Add();
        var second = images.Add();
        var removed = Entry(SearchHistoryMode.Image, source: "a.png", imageFile: first, minutes: 1);
        await RecordAsync(removed);
        await RecordAsync(Entry(SearchHistoryMode.Image, source: "b.png", imageFile: second, minutes: 2));

        Assert.True(await new RemoveRecentSearchCommandHandler(session, images).Handle(new RemoveRecentSearchCommand(removed.Id), Token));

        Assert.Equal("b.png", Assert.Single(History.Entries).SourceName);
        Assert.Equal([second], images.Files);
    }

    [Fact]
    public async Task Remove_AnUnknownEntry_ChangesNothing()
    {
        await session.SetCurrentAsync(library);
        await RecordAsync(Entry(SearchHistoryMode.Text, text: "beach", minutes: 1));

        Assert.False(await new RemoveRecentSearchCommandHandler(session, images).Handle(new RemoveRecentSearchCommand(Id<SearchHistoryEntry>.New()), Token));

        Assert.Single(History.Entries);
    }

    [Fact]
    public async Task Clear_RemovesEveryEntry_AndEveryPictureCopy()
    {
        await session.SetCurrentAsync(library);
        await RecordAsync(Entry(SearchHistoryMode.Text, text: "beach", minutes: 1));
        await RecordAsync(Entry(SearchHistoryMode.Image, source: "a.png", imageFile: images.Add(), minutes: 2));

        Assert.Equal(2, await new ClearRecentSearchesCommandHandler(session, images).Handle(new ClearRecentSearchesCommand(), Token));

        Assert.Empty(History.Entries);
        Assert.Empty(images.Files);
    }

    [Fact]
    public async Task Clear_WithoutALibrary_DoesNothing() =>
        Assert.Equal(0, await new ClearRecentSearchesCommandHandler(session, images).Handle(new ClearRecentSearchesCommand(), Token));

    [Fact]
    public async Task LoadImage_ReadsTheCopy_AndMakesSearchingWithItTheSameEntry()
    {
        await session.SetCurrentAsync(library);
        var file = Path.Combine(Path.GetTempPath(), $"mfc-recent-{Guid.NewGuid():N}.webp");
        await File.WriteAllBytesAsync(file, [9, 9, 9], Token);
        try
        {
            images.Paths[file] = file;
            var original = new ReferenceImage(new AiImage(new byte[] { 1, 2, 3 }, "image/png", "beach.png"), "beach.png");
            var key = SearchHistoryKeys.Describe(string.Empty, FilterState.Empty, null, original, SearchHistoryKeys.HashImage)!.MatchKey;
            var copy = new ReferenceImage(new AiImage(new byte[] { 9, 9, 9 }, "image/webp", "beach.png"), "beach.png");
            await using var bed = new RecorderBed(session, copy);

            var loaded = await new LoadRecentSearchImageQueryHandler(session, images, bed.Sender, bed.Recorder).Handle(new LoadRecentSearchImageQuery(file, "beach.png", key), Token);

            Assert.Same(copy, loaded);
            Assert.Equal<byte>([9, 9, 9], bed.Sender.Loaded!);

            // Searching with the smaller copy is the entry it came from, not a new one.
            bed.Source.SetReferenceImage(loaded);
            bed.Clock.Advance(SearchHistoryRecorder.PauseDelay);
            Assert.Equal(key, Assert.Single(bed.Sender.Searches).MatchKey);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task LoadImage_WhoseCopyIsGone_IsNull()
    {
        await session.SetCurrentAsync(library);
        await using var bed = new RecorderBed(session, null);

        Assert.Null(await new LoadRecentSearchImageQueryHandler(session, images, bed.Sender, bed.Recorder).Handle(new LoadRecentSearchImageQuery("gone.webp", "a.png", "key"), Token));
    }

    private static MediaItem Item(string name) =>
        MediaItem.Discover(Id<IndexedFolder>.New(), RelativePath.From(name), MediaType.Image, 100, Now, Now, null, Now);

    private static SearchHistoryEntry Entry(
        SearchHistoryMode mode,
        string text = "",
        FilterState? filters = null,
        Id<MediaItem>[]? ids = null,
        string? source = null,
        string? imageFile = null,
        int minutes = 0) =>
        new(
            Id<SearchHistoryEntry>.New(),
            mode,
            text,
            filters is null || filters.IsEmpty ? null : FilterStateSerializer.Serialize(filters),
            ids ?? [],
            source,
            imageFile,
            $"{mode}:{text}:{source}:{imageFile}:{string.Join(',', (ids ?? []).Select(id => id.Value))}",
            Now.AddMinutes(minutes));

    private Task RecordAsync(SearchHistoryEntry entry) => library.SearchHistory.RecordAsync(entry, cancellationToken: Token);

    private GetRecentSearchesQueryHandler Handler() =>
        new(session, images, new FilterStateSerializer(new FilterRegistry(TestFilters.All), NullLogger<FilterStateSerializer>.Instance));

    private sealed class RecorderBed : IAsyncDisposable
    {
        private readonly ServiceProvider services;

        public RecorderBed(FakeLibrarySession session, ReferenceImage? image)
        {
            services = new ServiceCollection().AddSingleton<ILibrarySession>(session).AddUseCases().BuildServiceProvider();
            Source = new SearchResultSource(services.GetRequiredService<LibraryItemsSource>(), services.GetRequiredService<ISender>());
            Sender = new LoadingSender(image);
            Recorder = new SearchHistoryRecorder(Source, session, Sender, Clock, NullLogger<SearchHistoryRecorder>.Instance);
        }

        public ManualClock Clock { get; } = new(Now);

        public SearchResultSource Source { get; }

        public LoadingSender Sender { get; }

        public SearchHistoryRecorder Recorder { get; }

        public ValueTask DisposeAsync()
        {
            Recorder.Dispose();
            return services.DisposeAsync();
        }
    }

    private sealed class LoadingSender(ReferenceImage? image) : FakeSender
    {
        public byte[]? Loaded { get; private set; }

        public List<ExecutedSearch> Searches { get; } = [];

        protected override object? Handle(object request)
        {
            if (request is RecordSearchCommand record)
            {
                Searches.Add(record.Search);
                return true;
            }

            var query = Assert.IsType<LoadReferenceImageQuery>(request);
            Loaded = query.Content.ToArray();
            return new ReferenceImageLoad(image, image is null ? ReferenceImageProblem.Unreadable : ReferenceImageProblem.None);
        }
    }

    private sealed class FakeImageStore : ISearchImageStore
    {
        public HashSet<string> Files { get; } = [];

        public Dictionary<string, string> Paths { get; } = [];

        public string Add()
        {
            var name = $"{Guid.NewGuid():N}.webp";
            Files.Add(name);
            return name;
        }

        public Task<string?> SaveAsync(LibraryLayout library, ReadOnlyMemory<byte> content, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public string? Find(LibraryLayout library, string fileName) =>
            Paths.TryGetValue(fileName, out var path) ? path : Files.Contains(fileName) ? fileName : null;

        public int DeleteUnused(LibraryLayout library, IReadOnlySet<string> keep) =>
            Files.RemoveWhere(file => !keep.Contains(file));
    }
}

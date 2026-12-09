using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.History;
using MediaFileClassifier.UseCases.Search.History.RecordSearch;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediaFileClassifier.UseCases.Tests.Libraries;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Search.History;

/// <summary>
/// Tests for <see cref="RecordSearchCommandHandler"/> and <see cref="SearchHistoryKeys"/> (E09-S08-T01): what an entry
/// holds, which searches are the same one, and how the pictures of image searches are kept.
/// </summary>
public sealed class RecordSearchCommandHandlerTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly FilterState Videos = FilterState.Empty.Set("media-type", new MultiSelectValue(["Video"]));

    private readonly FakeLibrarySession session = new();
    private readonly FakeOpenLibrary library = new(LibraryLayout.FromDirectory(@"C:\lib.mfc"), "Test");
    private readonly FakeImageStore images = new();
    private readonly ManualClock clock = new(Now);
    private readonly RecordSearchCommandHandler handler;

    public RecordSearchCommandHandlerTests() =>
        handler = new RecordSearchCommandHandler(session, images, clock, NullLogger<RecordSearchCommandHandler>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private FakeSearchHistoryRepository History => (FakeSearchHistoryRepository)library.SearchHistory;

    public ValueTask DisposeAsync() => library.DisposeAsync();

    [Fact]
    public async Task Text_IsStoredTrimmed_WithItsFiltersAndTime()
    {
        await session.SetCurrentAsync(library);

        Assert.True(await RecordAsync(Describe("  beach  ", Videos)));

        var entry = Assert.Single(History.Entries);
        Assert.Equal(SearchHistoryMode.Text, entry.Mode);
        Assert.Equal("beach", entry.Text);
        Assert.Equal(FilterStateSerializer.Serialize(Videos), entry.FiltersJson);
        Assert.Equal(Now, entry.ExecutedAt);
        Assert.Null(entry.ImageFile);
    }

    [Fact]
    public async Task Similar_KeepsItsItemsAndTheFirstName()
    {
        await session.SetCurrentAsync(library);
        Id<MediaItem>[] items = [Id<MediaItem>.New(), Id<MediaItem>.New()];

        await RecordAsync(Describe(similar: new SimilarSource(items[0], "IMG_1.jpg") { ItemIds = items }));

        var entry = Assert.Single(History.Entries);
        Assert.Equal(SearchHistoryMode.Similar, entry.Mode);
        Assert.Equal(items, entry.SimilarItemIds);
        Assert.Equal("IMG_1.jpg", entry.SourceName);
        Assert.Null(entry.FiltersJson);
    }

    [Fact]
    public async Task Image_StoresACopy_ThatTheSamePictureReuses_AndDeletesCopiesNoLongerUsed()
    {
        await session.SetCurrentAsync(library);

        await RecordAsync(Describe(image: Picture("beach.png", 1, 2, 3)));
        clock.Advance(TimeSpan.FromMinutes(1));
        await RecordAsync(Describe(image: Picture("copy of beach.png", 1, 2, 3)));

        var entry = Assert.Single(History.Entries);
        Assert.Equal("copy of beach.png", entry.SourceName);
        Assert.Equal(Now.AddMinutes(1), entry.ExecutedAt);
        Assert.Equal(1, images.Saved);
        Assert.Equal([entry.ImageFile!], images.Kept);
    }

    [Fact]
    public async Task Image_WhoseCopyIsGone_IsCopiedAgain()
    {
        await session.SetCurrentAsync(library);
        await RecordAsync(Describe(image: Picture("beach.png", 1, 2, 3)));
        images.Files.Clear();

        await RecordAsync(Describe(image: Picture("beach.png", 1, 2, 3)));

        Assert.Equal(2, images.Saved);
        Assert.Contains(Assert.Single(History.Entries).ImageFile!, images.Files);
    }

    [Fact]
    public async Task Image_ThatCantBeCopied_IsNotRecorded()
    {
        await session.SetCurrentAsync(library);
        images.Fails = true;

        Assert.False(await RecordAsync(Describe(image: Picture("broken.png", 9))));

        Assert.Empty(History.Entries);
    }

    [Fact]
    public async Task NoLibraryOpen_RecordsNothing() =>
        Assert.False(await RecordAsync(Describe("beach")));

    [Fact]
    public void Keys_IgnoreCaseAndOuterSpaces_ButNotFiltersModeOrPicture()
    {
        Assert.Equal(Describe("Beach ").MatchKey, Describe("beach").MatchKey);
        Assert.NotEqual(Describe("beach").MatchKey, Describe("beach", Videos).MatchKey);
        Assert.NotEqual(Describe("beach").MatchKey, Describe("beaches").MatchKey);
        Assert.Equal(Describe(image: Picture("a.png", 1)).MatchKey, Describe(image: Picture("b.png", 1)).MatchKey);
        Assert.NotEqual(Describe(image: Picture("a.png", 1)).MatchKey, Describe(image: Picture("a.png", 2)).MatchKey);
    }

    [Fact]
    public void Describe_NothingToSearchFor_IsNull() =>
        Assert.Null(SearchHistoryKeys.Describe("   ", Videos, null, null, SearchHistoryKeys.HashImage));

    private static ExecutedSearch Describe(string text = "", FilterState? filters = null, SimilarSource? similar = null, ReferenceImage? image = null) =>
        SearchHistoryKeys.Describe(text, filters ?? FilterState.Empty, similar, image, SearchHistoryKeys.HashImage)!;

    private static ReferenceImage Picture(string name, params byte[] content) => new(new AiImage(content, "image/png", name), name);

    private Task<bool> RecordAsync(ExecutedSearch search) => handler.Handle(new RecordSearchCommand(search), Token);

    private sealed class FakeImageStore : ISearchImageStore
    {
        public HashSet<string> Files { get; } = [];

        public IReadOnlySet<string> Kept { get; private set; } = new HashSet<string>();

        public int Saved { get; private set; }

        public bool Fails { get; set; }

        public Task<string?> SaveAsync(LibraryLayout library, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            if (Fails)
            {
                return Task.FromResult<string?>(null);
            }

            Saved++;
            var name = $"{Guid.NewGuid():N}.webp";
            Files.Add(name);
            return Task.FromResult<string?>(name);
        }

        public string? Find(LibraryLayout library, string fileName) => Files.Contains(fileName) ? fileName : null;

        public int DeleteUnused(LibraryLayout library, IReadOnlySet<string> keep)
        {
            Kept = keep;
            return Files.RemoveWhere(file => !keep.Contains(file));
        }
    }
}

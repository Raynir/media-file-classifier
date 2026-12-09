using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for the search history (E09-S08-T01, schema 29) against a real library: the same search is one entry that moves
/// to the top, the list keeps the newest entries only, and entries can be removed one by one or all at once.
/// </summary>
public sealed class SearchHistoryRepositoryTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ISearchHistoryRepository History => bed.Library.SearchHistory;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Record_StoresEveryField_AndReadsThemBackAfterReopening()
    {
        Id<MediaItem>[] items = [Id<MediaItem>.New(), Id<MediaItem>.New()];
        var similar = Entry(SearchHistoryMode.Similar, string.Empty, "similar-key", minutes: 1, similarItemIds: items, sourceName: "IMG_1234.jpg", filtersJson: "{\"version\":1}");
        var image = Entry(SearchHistoryMode.Image, string.Empty, "image-key", minutes: 2, sourceName: "beach.jpg", imageFile: "abc.webp");
        await History.RecordAsync(similar, cancellationToken: Token);
        await History.RecordAsync(image, cancellationToken: Token);

        await bed.ReopenAsync();
        var stored = await History.GetRecentAsync(cancellationToken: Token);

        Assert.Equal([image.Id, similar.Id], stored.Select(entry => entry.Id));
        var readSimilar = stored[1];
        Assert.Equal(SearchHistoryMode.Similar, readSimilar.Mode);
        Assert.Equal(items, readSimilar.SimilarItemIds);
        Assert.Equal("IMG_1234.jpg", readSimilar.SourceName);
        Assert.Equal("{\"version\":1}", readSimilar.FiltersJson);
        Assert.Equal(similar.ExecutedAt, readSimilar.ExecutedAt);
        Assert.Equal("abc.webp", stored[0].ImageFile);
        Assert.Empty(stored[0].SimilarItemIds);
    }

    [Fact]
    public async Task Record_SameSearchAgain_IsOneEntry_MovedToTheTop()
    {
        await History.RecordAsync(Entry(SearchHistoryMode.Text, "beach", "beach", minutes: 1), cancellationToken: Token);
        await History.RecordAsync(Entry(SearchHistoryMode.Text, "car", "car", minutes: 2), cancellationToken: Token);

        var again = Entry(SearchHistoryMode.Text, "Beach", "beach", minutes: 3);
        await History.RecordAsync(again, cancellationToken: Token);

        var stored = await History.GetRecentAsync(cancellationToken: Token);
        Assert.Equal(["Beach", "car"], stored.Select(entry => entry.Text));
        Assert.Equal(again.ExecutedAt, stored[0].ExecutedAt);
    }

    [Fact]
    public async Task Record_BeyondTheKeptNumber_DropsTheOldest()
    {
        for (var i = 0; i < 5; i++)
        {
            await History.RecordAsync(Entry(SearchHistoryMode.Text, $"search {i}", $"key {i}", minutes: i), keep: 3, cancellationToken: Token);
        }

        var stored = await History.GetRecentAsync(cancellationToken: Token);
        Assert.Equal(["search 4", "search 3", "search 2"], stored.Select(entry => entry.Text));
    }

    [Fact]
    public async Task GetRecent_WithALimit_ReturnsTheNewest()
    {
        for (var i = 0; i < 4; i++)
        {
            await History.RecordAsync(Entry(SearchHistoryMode.Text, $"search {i}", $"key {i}", minutes: i), cancellationToken: Token);
        }

        Assert.Equal(["search 3", "search 2"], (await History.GetRecentAsync(2, Token)).Select(entry => entry.Text));
    }

    [Fact]
    public async Task Find_ByMatchKey_ReturnsTheEntry_OrNull()
    {
        var entry = Entry(SearchHistoryMode.Image, string.Empty, "image-key", minutes: 1, sourceName: "beach.jpg", imageFile: "abc.webp");
        await History.RecordAsync(entry, cancellationToken: Token);

        Assert.Equal(entry.Id, (await History.FindAsync("image-key", Token))?.Id);
        Assert.Null(await History.FindAsync("other", Token));
    }

    [Fact]
    public async Task RemoveAndClear_DeleteEntries_AndRaiseChanged_OnlyWhenSomethingWent()
    {
        var first = Entry(SearchHistoryMode.Text, "beach", "beach", minutes: 1);
        await History.RecordAsync(first, cancellationToken: Token);
        await History.RecordAsync(Entry(SearchHistoryMode.Text, "car", "car", minutes: 2), cancellationToken: Token);
        var changes = 0;
        History.Changed += (_, _) => changes++;

        Assert.True(await History.RemoveAsync(first.Id, Token));
        Assert.False(await History.RemoveAsync(first.Id, Token));
        Assert.Equal(["car"], (await History.GetRecentAsync(cancellationToken: Token)).Select(entry => entry.Text));
        Assert.Equal(1, changes);

        Assert.Equal(1, await History.ClearAsync(Token));
        Assert.Equal(0, await History.ClearAsync(Token));
        Assert.Empty(await History.GetRecentAsync(cancellationToken: Token));
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task GetImageFiles_ListsThePicturesStillUsed()
    {
        await History.RecordAsync(Entry(SearchHistoryMode.Image, string.Empty, "one", minutes: 1, sourceName: "a.jpg", imageFile: "a.webp"), cancellationToken: Token);
        await History.RecordAsync(Entry(SearchHistoryMode.Text, "car", "car", minutes: 2), cancellationToken: Token);
        await History.RecordAsync(Entry(SearchHistoryMode.Image, string.Empty, "two", minutes: 3, sourceName: "b.jpg", imageFile: "b.webp"), keep: 2, cancellationToken: Token);

        Assert.Equal(["b.webp"], await History.GetImageFilesAsync(Token));
    }

    private static SearchHistoryEntry Entry(
        SearchHistoryMode mode,
        string text,
        string key,
        int minutes,
        IReadOnlyList<Id<MediaItem>>? similarItemIds = null,
        string? sourceName = null,
        string? imageFile = null,
        string? filtersJson = null) =>
        new(Id<SearchHistoryEntry>.New(), mode, text, filtersJson, similarItemIds ?? [], sourceName, imageFile, key, LibraryTestBed.Start.AddMinutes(minutes));
}

using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.History;
using MediaFileClassifier.UseCases.Search.History.RecordSearch;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediaFileClassifier.UseCases.Tests.Libraries;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Search.History;

/// <summary>
/// Tests for <see cref="SearchHistoryRecorder"/> (E09-S08-T01): a search counts once the results stayed for two seconds
/// or one of them was opened, never per keystroke; browsing isn't recorded.
/// </summary>
public sealed class SearchHistoryRecorderTests : IAsyncDisposable
{
    private static readonly FilterState Videos = FilterState.Empty.Set("media-type", new MultiSelectValue(["Video"]));

    private readonly FakeLibrarySession session = new();
    private readonly ServiceProvider services;
    private readonly SearchResultSource source;
    private readonly CapturingSender sender = new();
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
    private readonly SearchHistoryRecorder recorder;

    public SearchHistoryRecorderTests()
    {
        services = new ServiceCollection().AddSingleton<ILibrarySession>(session).AddUseCases().BuildServiceProvider();
        source = new SearchResultSource(services.GetRequiredService<LibraryItemsSource>(), services.GetRequiredService<ISender>());
        recorder = new SearchHistoryRecorder(source, session, sender, clock, NullLogger<SearchHistoryRecorder>.Instance);
    }

    private IEnumerable<ExecutedSearch> Recorded => sender.Searches;

    public async ValueTask DisposeAsync()
    {
        recorder.Dispose();
        await services.DisposeAsync();
    }

    [Fact]
    public void TypingAQueryLetterByLetter_RecordsOneEntry()
    {
        // The search box searches on every 200 ms pause; a typist's pauses are a little longer.
        foreach (var length in Enumerable.Range(1, "beach sunset".Length))
        {
            source.SetText("beach sunset"[..length]);
            clock.Advance(TimeSpan.FromMilliseconds(400));
        }

        clock.Advance(SearchHistoryRecorder.PauseDelay);

        var search = Assert.Single(Recorded);
        Assert.Equal(SearchHistoryMode.Text, search.Mode);
        Assert.Equal("beach sunset", search.Text);
    }

    [Fact]
    public void AShorterPause_RecordsNothing()
    {
        source.SetText("beach");
        clock.Advance(SearchHistoryRecorder.PauseDelay - TimeSpan.FromMilliseconds(1));
        source.SetText(string.Empty);
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Empty(Recorded);
    }

    [Fact]
    public void OpeningAResult_RecordsTheSearchAtOnce_AndOnlyOnce()
    {
        source.SetText("red car");

        recorder.NoteItemOpened();
        recorder.NoteItemOpened();
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal("red car", Assert.Single(Recorded).Text);
    }

    [Fact]
    public void OpeningAnItemWhileBrowsing_RecordsNothing()
    {
        recorder.NoteItemOpened();

        Assert.Empty(Recorded);
    }

    [Fact]
    public void BrowsingWithFiltersOnly_RecordsNothing()
    {
        source.SetFilters(Videos);
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Empty(Recorded);
    }

    [Fact]
    public void FiltersChangedOnAQuery_AreAnotherSearch_RecordedWithTheFilters()
    {
        source.SetText("beach");
        clock.Advance(SearchHistoryRecorder.PauseDelay);
        source.SetFilters(Videos);
        clock.Advance(SearchHistoryRecorder.PauseDelay);

        Assert.Equal(2, Recorded.Count());
        Assert.Equal(Videos, Recorded.Last().Filters);
        Assert.NotEqual(Recorded.First().MatchKey, Recorded.Last().MatchKey);
    }

    [Fact]
    public void TheSameSearchStaying_IsRecordedOnce_ButAgainAfterAnother()
    {
        source.SetText("beach");
        clock.Advance(SearchHistoryRecorder.PauseDelay);
        source.Refresh();
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Single(Recorded);

        source.SetText("car");
        clock.Advance(SearchHistoryRecorder.PauseDelay);
        source.SetText("beach");
        clock.Advance(SearchHistoryRecorder.PauseDelay);

        Assert.Equal(["beach", "car", "beach"], Recorded.Select(search => search.Text));
    }

    [Fact]
    public void ASimilarSearch_IsRecordedWithItsItems()
    {
        var item = Id<MediaItem>.New();
        source.SetSimilarTo(new SimilarSource(item, "IMG_1234.jpg"));
        clock.Advance(SearchHistoryRecorder.PauseDelay);

        var search = Assert.Single(Recorded);
        Assert.Equal(SearchHistoryMode.Similar, search.Mode);
        Assert.Equal([item], search.Similar!.ItemIds);
    }

    [Fact]
    public void AnImageSearch_IsRecordedWithItsPicture()
    {
        var image = new ReferenceImage(new AiImage(new byte[] { 1, 2, 3 }, "image/png", "beach.png"), "beach.png");
        source.SetReferenceImage(image);
        clock.Advance(SearchHistoryRecorder.PauseDelay);

        var search = Assert.Single(Recorded);
        Assert.Equal(SearchHistoryMode.Image, search.Mode);
        Assert.Same(image, search.Image);
    }

    [Fact]
    public async Task ALibrarySwitchWhileWaiting_DropsTheSearch()
    {
        source.SetText("beach");
        clock.Advance(TimeSpan.FromSeconds(1));

        await session.SetCurrentAsync(null);
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Empty(Recorded);
    }

    private sealed class CapturingSender : FakeSender
    {
        public List<ExecutedSearch> Searches { get; } = [];

        protected override object? Handle(object request)
        {
            var command = Assert.IsType<RecordSearchCommand>(request);
            Searches.Add(command.Search);
            return true;
        }
    }
}

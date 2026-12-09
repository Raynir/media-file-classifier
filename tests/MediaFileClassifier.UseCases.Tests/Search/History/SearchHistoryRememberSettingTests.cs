using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.History;
using MediaFileClassifier.UseCases.Search.History.RecordSearch;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediaFileClassifier.UseCases.Tests.Libraries;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Search.History;

/// <summary>
/// Tests for the "Remember recent searches" setting in <see cref="SearchHistoryRecorder"/> (E09-S08-T03, D780): with it
/// off nothing is recorded, not even a search that was waiting; turning it on records the next search.
/// </summary>
public sealed class SearchHistoryRememberSettingTests : IAsyncDisposable
{
    private readonly FakeLibrarySession session = new();
    private readonly InMemorySettingsStore settings = new();
    private readonly ServiceProvider services;
    private readonly SearchResultSource source;
    private readonly RecordingSender sender = new();
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
    private readonly SearchHistoryRecorder recorder;

    public SearchHistoryRememberSettingTests()
    {
        services = new ServiceCollection().AddSingleton<ILibrarySession>(session).AddUseCases().BuildServiceProvider();
        source = new SearchResultSource(services.GetRequiredService<LibraryItemsSource>(), services.GetRequiredService<ISender>());
        recorder = new SearchHistoryRecorder(source, session, sender, clock, NullLogger<SearchHistoryRecorder>.Instance, settings);
    }

    public async ValueTask DisposeAsync()
    {
        recorder.Dispose();
        await services.DisposeAsync();
    }

    [Fact]
    public void ByDefault_SearchesAreRecorded()
    {
        source.SetText("beach");
        clock.Advance(SearchHistoryRecorder.PauseDelay);

        Assert.Equal("beach", Assert.Single(sender.Searches).Text);
    }

    [Fact]
    public void Off_NothingIsRecorded_AfterThePauseOrAnOpenedResult()
    {
        settings.SetValue(SearchHistorySettings.RememberRecent, false);

        source.SetText("beach");
        clock.Advance(SearchHistoryRecorder.PauseDelay);
        recorder.NoteItemOpened();

        Assert.Empty(sender.Searches);
    }

    [Fact]
    public void TurnedOffWhileASearchWaits_ItIsDropped()
    {
        source.SetText("beach");
        clock.Advance(TimeSpan.FromSeconds(1));

        settings.SetValue(SearchHistorySettings.RememberRecent, false);
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Empty(sender.Searches);
    }

    [Fact]
    public void TurnedBackOn_TheNextSearchIsRecorded()
    {
        settings.SetValue(SearchHistorySettings.RememberRecent, false);
        source.SetText("beach");
        clock.Advance(SearchHistoryRecorder.PauseDelay);

        settings.SetValue(SearchHistorySettings.RememberRecent, true);
        source.SetText("car");
        clock.Advance(SearchHistoryRecorder.PauseDelay);

        Assert.Equal("car", Assert.Single(sender.Searches).Text);
    }

    [Fact]
    public void AfterTheHistoryWasCleared_TheSameSearchIsRecordedAgain()
    {
        source.SetText("beach");
        clock.Advance(SearchHistoryRecorder.PauseDelay);
        recorder.Forget();

        source.SetText(string.Empty);
        source.SetText("beach");
        clock.Advance(SearchHistoryRecorder.PauseDelay);

        Assert.Equal(2, sender.Searches.Count);
    }

    private sealed class RecordingSender : FakeSender
    {
        public List<ExecutedSearch> Searches { get; } = [];

        protected override object? Handle(object request)
        {
            Searches.Add(Assert.IsType<RecordSearchCommand>(request).Search);
            return true;
        }
    }
}

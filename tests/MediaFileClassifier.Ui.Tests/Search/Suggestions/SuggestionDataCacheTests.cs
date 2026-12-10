using Avalonia.Threading;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Search.Suggestions;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.UseCases.Search.Suggestions;
using MediaFileClassifier.UseCases.Search.Suggestions.LoadSuggestionData;

namespace MediaFileClassifier.Ui.Tests.Search.Suggestions;

/// <summary>
/// The in-memory suggestion data (E09-S07-T01): loaded when a library opens, again three seconds after the last change,
/// a newer load replacing an older one, and a failed load keeping the previous data.
/// </summary>
public sealed class SuggestionDataCacheTests
{
    private readonly ManualClock clock = new();
    private readonly DataSender sender = new();
    private readonly FakeBrowserSession session = new(open: false);

    [Fact]
    public Task OpeningALibrary_LoadsItsData_AndClosingItEmptiesIt() => TestApp.RunAsync(async () =>
    {
        using var cache = new SuggestionDataCache(sender, session, clock);
        await cache.Loading;
        Assert.Same(SuggestionData.Empty, cache.Data);
        Assert.Equal(0, sender.Loads);

        var library = ChangingLibrary.Create();
        sender.Next = Data("beach");
        await session.SetCurrentAsync(library);
        await TestWait.UntilAsync(() => cache.Data.Tags.Count == 1, () => $"one tag, saw {cache.Data.Tags.Count}");
        Assert.Equal("beach", cache.Data.Tags[0].Name);

        await session.SetCurrentAsync(null);
        await TestWait.UntilAsync(() => cache.Data == SuggestionData.Empty, () => "empty data");
        Assert.Equal(0, ChangingLibrary.Listeners(library));
    });

    [Theory]
    [InlineData("Items")]
    [InlineData("Metadata")]
    [InlineData("Collections")]
    [InlineData("Folders")]
    public Task AChange_ReloadsThreeSecondsAfterTheLastOne_KeepingTheOldDataMeanwhile(string repository) => TestApp.RunAsync(async () =>
    {
        var library = ChangingLibrary.Create();
        await session.SetCurrentAsync(library);
        sender.Next = Data("beach");
        using var cache = new SuggestionDataCache(sender, session, clock);
        await TestWait.UntilAsync(() => cache.Data.Tags.Count == 1, () => $"one tag, saw {cache.Data.Tags.Count}");

        sender.Next = Data("beach", "sunset");
        Raise(library, repository);
        Advance(TimeSpan.FromSeconds(2));
        Raise(library, repository);
        Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, sender.Loads);
        Assert.Single(cache.Data.Tags);

        Advance(TimeSpan.FromSeconds(1));
        await TestWait.UntilAsync(() => cache.Data.Tags.Count == 2, () => $"two tags, saw {cache.Data.Tags.Count}");
        Assert.Equal(2, sender.Loads);
    });

    [Fact]
    public Task ChangesThatNeverStop_ReloadAtTheLatestAfterThirtySeconds() => TestApp.RunAsync(async () =>
    {
        var library = ChangingLibrary.Create();
        await session.SetCurrentAsync(library);
        sender.Next = Data("beach");
        using var cache = new SuggestionDataCache(sender, session, clock);
        await TestWait.UntilAsync(() => cache.Data.Tags.Count == 1, () => $"one tag, saw {cache.Data.Tags.Count}");
        sender.Next = Data("beach", "sunset");

        // A change every two seconds, as during an import: the wait is never over by itself.
        for (var second = 0; second < 28; second += 2)
        {
            Raise(library, "Items");
            Advance(TimeSpan.FromSeconds(2));
        }

        Raise(library, "Items");
        Advance(TimeSpan.FromSeconds(3));
        await TestWait.UntilAsync(() => cache.Data.Tags.Count == 2, () => $"two tags, saw {cache.Data.Tags.Count}");
        Assert.Equal(2, sender.Loads);
    });

    [Fact]
    public Task ANewerLoad_ReplacesAnOlderOneStillRunning_WhoseDataNeverShows() => TestApp.RunAsync(async () =>
    {
        var library = ChangingLibrary.Create();
        await session.SetCurrentAsync(library);
        var slow = new TaskCompletionSource<SuggestionData>(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.Gate = slow.Task;
        using var cache = new SuggestionDataCache(sender, session, clock);
        var stale = cache.Loading;

        sender.Gate = null;
        sender.Next = Data("fresh");
        Raise(library, "Metadata");
        Advance(SuggestionDataCache.ReloadDelay);
        await TestWait.UntilAsync(() => cache.Data.Tags.Count == 1, () => $"one tag, saw {cache.Data.Tags.Count}");

        slow.SetResult(Data("stale"));
        await stale;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("fresh", cache.Data.Tags[0].Name);
    });

    [Fact]
    public Task AFailedLoad_KeepsThePreviousData() => TestApp.RunAsync(async () =>
    {
        var library = ChangingLibrary.Create();
        await session.SetCurrentAsync(library);
        sender.Next = Data("beach");
        using var cache = new SuggestionDataCache(sender, session, clock);
        await TestWait.UntilAsync(() => cache.Data.Tags.Count == 1, () => $"one tag, saw {cache.Data.Tags.Count}");

        sender.Failure = new InvalidOperationException("locked");
        Raise(library, "Items");
        Advance(SuggestionDataCache.ReloadDelay);
        await TestWait.UntilAsync(() => sender.Loads == 2, () => $"two loads, saw {sender.Loads}");
        await cache.Loading;

        Assert.Equal("beach", cache.Data.Tags[0].Name);
    });

    private static SuggestionData Data(params string[] tags) => new([.. tags.Select(tag => new TagSource(tag, 1))], [], [], []);

    // The listeners post to the UI thread; running the jobs makes the change count from now.
    private static void Raise(MediaFileClassifier.Infrastructure.Abstractions.Libraries.IOpenLibrary library, string repository)
    {
        ChangingLibrary.Raise(library, repository);
        Dispatcher.UIThread.RunJobs();
    }

    private void Advance(TimeSpan time)
    {
        clock.Advance(time);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class DataSender : FakeSender
    {
        private int loads;

        public SuggestionData Next { get; set; } = SuggestionData.Empty;

        public Task<SuggestionData>? Gate { get; set; }

        public Exception? Failure { get; set; }

        public int Loads => Volatile.Read(ref loads);

        public override Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is not LoadSuggestionDataQuery)
            {
                return base.Send(request, cancellationToken);
            }

            Interlocked.Increment(ref loads);
            if (Failure is { } failure)
            {
                return Task.FromException<TResponse>(failure);
            }

            return Gate is { } gate ? (Task<TResponse>)(object)gate : Task.FromResult((TResponse)(object)Next);
        }
    }
}

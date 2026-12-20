using System.Diagnostics;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Sizing;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.SavedSearches;
using MediaFileClassifier.UseCases.SavedSearches.CountSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.SaveSearch;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.Logging.Abstractions;

#pragma warning disable RS0030 // the real clock times the code under test, MFC-1137

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// The live counts of saved searches (E09-S09-T03, DNEW-6) against their budgets on a 10,000-item library: counting 20
/// saved text searches one after another takes at most 2 seconds in the background, and a search typed meanwhile still
/// answers within D031's 300 ms. Times go to the test output, and to the file <c>MFC_SAVED_SEARCH_BENCHMARK_RESULTS</c> names,
/// if set; the budgets are asserted only with <c>MFC_PERF_TESTS=1</c>. The benchmark is Large (MFC-1179: 14-25 s on CI);
/// the default run counts the same searches on a small library.
/// </summary>
[Collection(TimingTestsCollection.Name)]
public sealed class SavedSearchCountBenchmarkTests : IAsyncLifetime
{
    // The library size the budgets are for.
    private const int BenchmarkItemCount = 10_000;

    // When set, the times are appended to this file too.
    private const string ResultsVariable = "MFC_SAVED_SEARCH_BENCHMARK_RESULTS";

    private static readonly string[] Words = ["beach", "sunset", "dog", "car", "mountain", "snow", "party", "city", "forest", "boat"];

    private static readonly string[] Searches =
    [
        "beach", "sunset", "dog", "car", "mountain", "snow", "party", "city", "forest", "boat",
        "beach -dog", "sunset boat", "\"red car\"", "snow mountain", "city -party", "forest dog", "img", "beach sunset dog",
        "type:image beach", "car OR boat",
    ];

    private SearchTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await SearchTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public Task Counting20SavedSearches_GivesEachItsCount_WhileATypedSearchRuns() => CountAsync(100);

    [Fact]
    [Large]
    public Task Counting20SavedSearches_On10000Items_StaysInBudget_AndATypedSearchStillAnswersQuickly() => CountAsync(BenchmarkItemCount);

    // Seeds the library, counts the 20 saved searches, then types a search while they are counted again.
    private async Task CountAsync(int itemCount)
    {
        await SeedAsync(itemCount);
        var encoder = new SemanticQueryEncoder(new AiProviderRegistry([], bed.Library.Clock), bed.Session, bed.Library.Clock);
        using var disposeEncoder = encoder;
        var converter = new SavedSearchConverter(bed.Session, encoder, new SearchImageCopier(), new FilterStateSerializer(SearchTestBed.Filters, NullLogger<FilterStateSerializer>.Instance));
        var search = new SearchMediaQueryHandler(bed.Index, encoder, SearchTestBed.Filters, SearchTestBed.Operators, NullLogger<SearchMediaQueryHandler>.Instance);
        var count = new CountSavedSearchQueryHandler(bed.Session, converter, new SearchSender(search));
        var save = new SaveSearchCommandHandler(bed.Session, converter, bed.Library.Clock);
        List<Id<SavedSearch>> ids = [];
        for (var index = 0; index < Searches.Length; index++)
        {
            ids.Add((await save.Handle(new SaveSearchCommand($"Search {index}", new SearchDefinition(Searches[index], FilterState.Empty, SortChoice.SearchDefault)), Token)).Id!.Value);
        }

        // Warm-up, as the app has searched before the first recount.
        await count.Handle(new CountSavedSearchQuery(ids[0]), Token);

        var clock = Stopwatch.StartNew();
        var counts = new List<int?>();
        foreach (var id in ids)
        {
            counts.Add(await count.Handle(new CountSavedSearchQuery(id), Token));
        }

        var recount = clock.Elapsed;

        // A recount runs on the thread pool while the user types: each keystroke's search is timed against it.
        using var stop = new CancellationTokenSource();
        var background = Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    foreach (var id in ids)
                    {
                        await count.Handle(new CountSavedSearchQuery(id), Token);
                    }
                }
            },
            Token);
        var typed = new List<TimeSpan>();
        foreach (var text in new[] { "b", "be", "bea", "beac", "beach", "beach s", "beach su", "beach sun", "beach suns", "beach sunset" })
        {
            var started = Stopwatch.StartNew();
            await search.Handle(new SearchMediaQuery { Text = text }, Token);
            typed.Add(started.Elapsed);
        }

        await stop.CancelAsync();
        await background;
        var slowest = typed.Max();
        var line =
            $"Saved search counts on {itemCount} items: {Searches.Length} searches in {recount.TotalMilliseconds:F0} ms "
            + $"({recount.TotalMilliseconds / Searches.Length:F1} ms each); typed searches during a recount: slowest {slowest.TotalMilliseconds:F0} ms, "
            + $"median {typed.Order().ElementAt(typed.Count / 2).TotalMilliseconds:F0} ms.";
        TestContext.Current.SendDiagnosticMessage(line);
        if (Environment.GetEnvironmentVariable(ResultsVariable) is { Length: > 0 } results)
        {
            await File.AppendAllTextAsync(results, $"{DateTimeOffset.Now:u} {line}{Environment.NewLine}", Token);
        }

        Assert.All(counts, value => Assert.NotNull(value));
        Assert.Equal(itemCount / Words.Length, counts[0]);
        Assert.Equal(itemCount, counts[16]);
        if (TestPerformance.Enabled && itemCount == BenchmarkItemCount)
        {
            Assert.True(recount <= TimeSpan.FromSeconds(2), $"Counting took {recount.TotalMilliseconds:F0} ms.");
            Assert.True(slowest <= TimeSpan.FromMilliseconds(300), $"A typed search took {slowest.TotalMilliseconds:F0} ms during a recount.");
        }
    }

    // Each item gets one of the words as a tag, so every word finds a tenth of the library; "img" (the file names) finds all.
    private async Task SeedAsync(int itemCount)
    {
        var items = Enumerable.Range(1, itemCount).Select(bed.Library.NewItem).ToList();
        await bed.Library.Library.Items.AddRangeAsync(items, Token);
        for (var word = 0; word < Words.Length; word++)
        {
            List<Id<MediaItem>> tagged = [.. items.Where((_, index) => index % Words.Length == word).Select(item => item.Id)];
            await bed.Library.Library.Metadata.AddTagAsync(tagged, TagName.From(Words[word]), Token);
        }
    }
}

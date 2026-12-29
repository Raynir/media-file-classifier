#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using System.Diagnostics;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Sizing;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.Review;

/// <summary>
/// Measures the review queue at 100,000 items (E08-S01-T02: the next item in under 20 ms). The bound is asserted only
/// with <c>MFC_PERF_TESTS=1</c> (docs/testing.md); the results always go to the test output, and to the file named by
/// <c>MFC_REVIEW_QUEUE_BENCHMARK_RESULTS</c> when set.
/// </summary>
public sealed class ReviewQueueBenchmarkTests : IAsyncLifetime
{
    private const int ItemCount = 100_000;
    private const string ResultsVariable = "MFC_REVIEW_QUEUE_BENCHMARK_RESULTS";

    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        bed.ChecksHistory = false; // The runs and suggestions are written straight into the tables.
    }

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Large]
    [Fact]
    public async Task NextItem_At100kItems_TakesUnder20Ms()
    {
        // Every item is indexed in one of ten subfolders and has an active run; every second one is reviewed, so the
        // queue holds 50,000. Every 1,000th item has a tag suggestion.
        var items = new List<MediaItem>(ItemCount);
        for (var i = 0; i < ItemCount; i++)
        {
            var at = LibraryTestBed.Start.AddSeconds(i);
            var item = MediaItem.Discover(bed.Folder.Id, RelativePath.From($"album/{i % 10}/IMG_{i:D6}.jpg"), MediaType.Image, 1000, at, at, (UInt128)i + 1, at);
            item.ChangeStatus(MediaItemStatus.Pending, at);
            item.ChangeStatus(MediaItemStatus.Indexed, at);
            if (i % 2 == 1)
            {
                item.MarkReviewed(ReviewOutcome.Accepted, at);
            }

            items.Add(item);
        }

        await bed.Library.Items.AddRangeAsync(items, Token);
        await SeedRunsAsync();

        var queue = bed.Library.ReviewQueue;
        var middle = ReviewQueuePosition.Of(items[ItemCount / 2]);
        var searchResults = items.Where((_, index) => index % 100 == 0).Select(item => item.Id).ToList();
        var cases = new (string Name, Func<Task<ReviewQueuePosition?>> Next)[]
        {
            ("library, newest first, from the start", () => queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, null, Token)),
            ("library, newest first, after the middle", () => queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, middle, Token)),
            ("library, oldest first, after the middle", () => queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.OldestImportFirst, middle, Token)),
            ("subfolder (1 in 10 items)", () => queue.GetNextAsync(ReviewQueueScope.Folder(bed.Folder.Id, "album/6"), ReviewQueueOrder.NewestImportFirst, middle, Token)),
            ("with suggestions (1 in 1,000 items)", () => queue.GetNextAsync(ReviewQueueScope.WithSuggestions, ReviewQueueOrder.NewestImportFirst, middle, Token)),
            ("lowest confidence first, from the start", () => queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, null, Token)),
            ("lowest confidence first, after the middle", () => queue.GetNextAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, middle, Token)),
            ("search results (1,000 items)", () => queue.GetNextAsync(ReviewQueueScope.Items(searchResults), ReviewQueueOrder.NewestImportFirst, middle, Token)),
        };

        var lines = new List<string>();
        var slowest = 0.0;
        foreach (var (name, next) in cases)
        {
            Assert.True(await next() is not null, name);
            var median = await MeasureAsync(next);
            slowest = Math.Max(slowest, median);
            lines.Add($"Review queue next item at {ItemCount:N0} items, {name}: median {median:F2} ms.");
        }

        ReviewProgress? progress = null;
        var progressMedian = await MeasureAsync(async () => progress = await queue.GetProgressAsync(ReviewQueueScope.Library, Token));
        lines.Add($"Review progress at {ItemCount:N0} items, library: median {progressMedian:F2} ms.");
        await ReportAsync(lines);

        Assert.Equal(new ReviewProgress(ItemCount / 2, ItemCount / 2), progress);
        if (TestPerformance.Enabled)
        {
            Assert.True(slowest < 20, string.Join(Environment.NewLine, lines));
        }
    }

    private static async Task<double> MeasureAsync<T>(Func<Task<T>> action)
    {
        // The first call warms up the connection pool, as the app's first read does.
        await action();
        var times = new List<double>();
        for (var run = 0; run < 21; run++)
        {
            var clock = Stopwatch.StartNew();
            await action();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        return times[times.Count / 2];
    }

    private static async Task ReportAsync(List<string> lines)
    {
        foreach (var line in lines)
        {
            TestContext.Current.SendDiagnosticMessage(line);
        }

        if (Environment.GetEnvironmentVariable(ResultsVariable) is { Length: > 0 } results)
        {
            await File.AppendAllLinesAsync(results, lines.Select(line => $"{DateTimeOffset.Now:u} {line}"), Token);
        }
    }

    // One active, completed run per item and a tag suggestion on every 1,000th item, in plain SQL: applying 100,000
    // runs one by one would take minutes.
    private async Task SeedRunsAsync()
    {
        using var connection = bed.Temporary.OpenConnection();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO "analysis_run" ("id", "item_id", "analyzer", "provider_id", "model_id", "started_at", "completed_at", "status", "is_active")
                SELECT 'run-' || "id", "id", 'describer', $provider, $model, "imported_at", "imported_at", 1, 1 FROM "media_item";
                INSERT INTO "ai_field_value" ("run_id", "field", "item_id", "value", "model_id", "confidence", "created_at")
                SELECT 'run-' || "id", 0, "id", 'Title', $model, ("rowid" % 100) / 100.0, "imported_at" FROM "media_item" WHERE "rowid" % 5 <> 0;
                UPDATE "media_item" SET "lowest_confidence" = ("rowid" % 100) / 100.0 WHERE "rowid" % 5 <> 0;
                INSERT INTO "tag_suggestion" ("item_id", "tag_key", "tag", "run_id", "kind")
                SELECT "id", 'DOG', 'dog', 'run-' || "id", 0 FROM "media_item" WHERE "rowid" % 1000 = 1;
                """;
            command.Parameters.AddWithValue("$provider", bed.Model.ProviderId);
            command.Parameters.AddWithValue("$model", bed.Model.Id.Value.ToString());
            await command.ExecuteNonQueryAsync(Token);
        }

        await transaction.CommitAsync(Token);
    }
}

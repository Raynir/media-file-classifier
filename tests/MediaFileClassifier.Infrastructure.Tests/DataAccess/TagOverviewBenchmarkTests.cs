#pragma warning disable RS0030 // the real clock times the code under test, MFC-1137
using System.Diagnostics;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Sizing;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Measures the tag overview at 100,000 items (E07-S05-T01: under 1 second). Every item has 10 AI tags out of about 6,000 in
/// its active run and as many in its previous run, and every tenth has 2 tags of the user's. The bound is asserted only with
/// <c>MFC_PERF_TESTS=1</c> (docs/testing.md); the results always go to the test output, and to the file named by
/// <c>MFC_TAG_BENCHMARK_RESULTS</c> when set.
/// </summary>
[Collection(TimingTestsCollection.Name)]
public sealed class TagOverviewBenchmarkTests : IAsyncLifetime
{
    private const int ItemCount = 100_000;
    private const string ResultsVariable = "MFC_TAG_BENCHMARK_RESULTS";

    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Large]
    [Fact]
    public async Task Overview_At100kItems_TakesUnder1Second()
    {
        bed.ChecksHistory = false;
        var items = new List<MediaItem>(ItemCount);
        for (var i = 0; i < ItemCount; i++)
        {
            items.Add(bed.NewItem(i));
        }

        await bed.Library.Items.AddRangeAsync(items, Token);
        await SeedTagsAsync();

        var overview = await bed.Library.Tags.GetOverviewAsync(Token);
        var median = await MeasureAsync(() => bed.Library.Tags.GetOverviewAsync(Token));
        var most = overview[0];
        var count = await MeasureAsync(() => bed.Library.Tags.CountItemsAsync([most.Tag, overview[1].Tag], Token));
        var line = $"Tag overview at {ItemCount:N0} items, {overview.Count:N0} tags: median {median:F0} ms; items of the two most used tags ({most.Counts.Items:N0} and {overview[1].Counts.Items:N0}): {count:F0} ms.";
        TestContext.Current.SendDiagnosticMessage(line);
        if (Environment.GetEnvironmentVariable(ResultsVariable) is { Length: > 0 } results)
        {
            await File.AppendAllTextAsync(results, $"{DateTimeOffset.Now:u} {line}{Environment.NewLine}", Token);
        }

        Assert.Equal(most.Counts, await bed.Library.Tags.CountItemsAsync([most.Tag], Token));
        Assert.InRange(overview.Count, 3_000, 6_000);
        if (TestPerformance.Enabled)
        {
            Assert.True(median < 1_000, line);
        }
    }

    private static async Task<double> MeasureAsync<T>(Func<Task<T>> action)
    {
        var times = new List<double>();
        for (var run = 0; run < 7; run++)
        {
            var clock = Stopwatch.StartNew();
            await action();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        return times.Order().ElementAt(times.Count / 2);
    }

    // The product makes few tags common and most rare, as in a real library. Source AI = 1, User = 2.
    private async Task SeedTagsAsync()
    {
        using var connection = bed.Temporary.OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO "analysis_run" ("id", "item_id", "analyzer", "provider_id", "model_id", "started_at", "completed_at", "status", "is_active")
            SELECT 'run-' || p.value || m."id", m."id", 'describer', $provider, $model, m."imported_at", m."imported_at", 1, p.value FROM "media_item" m, json_each('[0,1]') p;
            WITH drawn AS MATERIALIZED (
                SELECT m."id" AS item, m."imported_at" AS at, 'tag ' || (abs(random() % 1000) * abs(random() % 1000) / 1000 * abs(random() % 6000) / 1000) AS tag
                FROM "media_item" m, json_each('[0,1,2,3,4,5,6,7,8,9]'))
            INSERT INTO "tag_assignment" ("item_id", "tag", "tag_key", "source", "run_id", "model_id", "confidence", "created_at", "other_form", "other_form_key", "is_other_form_derived")
            SELECT DISTINCT item, tag, upper(tag), 1, 'run-' || p.value || item, $model, 0.5, at, 'form ' || tag, upper('form ' || tag), 1
            FROM drawn, json_each('[0,1]') p ORDER BY item;
            INSERT INTO "tag_assignment" ("item_id", "tag", "tag_key", "source", "origin", "created_at", "is_other_form_derived")
            SELECT m."id", 'tag ' || (n.value + m."rowid" / 10 % 50), 'TAG ' || (n.value + m."rowid" / 10 % 50), 2, 0, m."imported_at", 0
            FROM "media_item" m, json_each('[0,1]') n WHERE m."rowid" % 10 = 0;
            """;
        command.Parameters.AddWithValue("$provider", bed.Model.ProviderId);
        command.Parameters.AddWithValue("$model", bed.Model.Id.Value.ToString());
        await command.ExecuteNonQueryAsync(Token);
        await transaction.CommitAsync(Token);
    }
}

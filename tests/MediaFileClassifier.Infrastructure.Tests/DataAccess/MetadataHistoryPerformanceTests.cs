using System.Diagnostics;
using System.Globalization;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.LibraryPackages;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// The size of a large history, and how long reading and pruning it takes (MFC-533). A plain run uses a small library;
/// <c>MFC_HISTORY_BENCHMARK_ITEMS</c> sets another number, e.g. 100000; the numbers are in the test output.
/// </summary>
/// <remarks>Every item has eight changes of one old analysis, one of a recent bulk edit, and one old edit of its own.</remarks>
[Collection(TimingTestsCollection.Name)]
public sealed class MetadataHistoryPerformanceTests(ITestOutputHelper output) : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        bed.ChecksHistory = false; // The rows are written straight into the tables.
    }

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task ALargeHistory_IsReadAndPruned_AndItsSizeIsAboutRight()
    {
        var count = Environment.GetEnvironmentVariable("MFC_HISTORY_BENCHMARK_ITEMS") is { Length: > 0 } items ? int.Parse(items, CultureInfo.InvariantCulture) : 300;
        MediaItem? probe = null;
        foreach (var numbers in Enumerable.Range(0, count).Chunk(5000))
        {
            List<MediaItem> added = [.. numbers.Select(number => ImportTestSet.Item(bed.Folder.Id, $"{number / 1000}/{number}.jpg", number + 1))];
            probe ??= added[added.Count / 2];
            await bed.Library.Items.AddRangeAsync(added, Token);
        }

        var history = bed.Library.MetadataHistory;
        var empty = await UsedBytesAsync();
        await SeedLogAsync(count);
        var used = await UsedBytesAsync() - empty;
        var size = await MeasureAsync("work out the size", () => history.GetSizeAsync(Token));
        output.WriteLine($"{count} items, {count * 10} changes: {used / 1e6:F1} MB, worked out as {size / 1e6:F1} MB");
        Assert.InRange(size, used * 0.75, used * 1.25);

        await MeasureAsync("first page of an item (cold)", () => history.GetItemHistoryAsync(probe!.Id, null, 50, Token));
        var page = await MeasureAsync("first page of an item", () => history.GetItemHistoryAsync(probe!.Id, null, 50, Token));
        Assert.Equal([1, 1, 8], page.Entries.Select(entry => entry.Values.Count));

        var cutoff = LibraryTestBed.Start.AddDays(100);
        Assert.Equal(count * 9, await MeasureAsync("count what a shorter period deletes", () => history.CountPrunableAsync(cutoff, Token)));

        // Another write that comes in meanwhile, again and again.
        var pruning = MeasureAsync("prune", () => Task.Run(() => history.PruneAsync(cutoff, Token)));
        var longest = TimeSpan.Zero;
        do
        {
            var started = Stopwatch.GetTimestamp();
            await bed.Library.UpdateSettingsAsync(settings => settings with { ReviewPageSize = settings.ReviewPageSize == 100 ? 50 : 100 }, Token);
            longest = TimeSpan.FromTicks(Math.Max(longest.Ticks, Stopwatch.GetElapsedTime(started).Ticks));
        }
        while (!pruning.IsCompleted);
        Assert.Equal(count * 9, await pruning);
        output.WriteLine($"longest wait of another write meanwhile: {longest.TotalMilliseconds:F0} ms");
        Assert.Single((await history.GetItemHistoryAsync(probe!.Id, null, 50, Token)).Entries);
        await MeasureAsync("prune with nothing to do", () => history.PruneAsync(cutoff, Token));
    }

    private async Task<T> MeasureAsync<T>(string name, Func<Task<T>> action)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await action();
        output.WriteLine($"{name}: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms");
        return result;
    }

    private async Task<long> UsedBytesAsync()
    {
        await using var db = await ContextAsync();
        return await db.Database.SqlQuery<long>(
            $"""SELECT (p."page_count" - f."freelist_count") * s."page_size" AS "Value" FROM pragma_page_count p, pragma_freelist_count f, pragma_page_size s""").SingleAsync(Token);
    }

    private async Task SeedLogAsync(int count)
    {
        await using var db = await ContextAsync();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        await using var transaction = await db.Database.BeginTransactionAsync(Token);
        var old = LibraryTestBed.Start.ToUnixTimeMilliseconds();
        var recent = LibraryTestBed.Start.AddDays(200).ToUnixTimeMilliseconds();
        await db.Database.ExecuteSqlAsync(
            $"""
            CREATE TEMP TABLE "n" AS SELECT row_number() OVER (ORDER BY "id") AS "i", "id" FROM "media_item";
            INSERT INTO "metadata_log_operation" ("id", "operation_id", "kind", "started_at", "last_changed_at", "item_count", "keeps_tag_layers")
            VALUES (1, 'aaaaaaaa-0000-0000-0000-000000000001', 3, {old}, {old}, {count}, 0);
            INSERT INTO "metadata_log_operation" ("id", "operation_id", "kind", "started_at", "last_changed_at", "item_count", "keeps_tag_layers")
            SELECT "i" + 1, printf('bbbbbbbb-0000-0000-0000-%012d', "i"), 0, {old}, {old}, 1, 0 FROM "n";
            INSERT INTO "metadata_log_operation" ("id", "operation_id", "kind", "started_at", "last_changed_at", "item_count", "keeps_tag_layers")
            VALUES ({count} + 2, 'aaaaaaaa-0000-0000-0000-000000000002', 1, {recent}, {recent}, {count}, 0);
            INSERT INTO "metadata_log_change" ("operation_row_id", "item_id", "key", "changed_at", "old_source", "old_value", "new_fingerprint")
            SELECT 1, "n"."id", k."column1", {old}, 2, k."column2", random() FROM "n", (VALUES
                ('field:Title', json_quote('Lighthouse on a rocky shore')), ('field:Description', json_quote('A white lighthouse stands on a rocky shore at sunset while waves break below it.')),
                ('field:Category', json_quote('Landscape')), ('tag:SEA', json_quote('sea')), ('tag:LIGHTHOUSE', json_quote('lighthouse')), ('tag:SUNSET', json_quote('sunset')), ('tag:ROCK', NULL), ('tag:WAVES', NULL)) k;
            INSERT INTO "metadata_log_change" ("operation_row_id", "item_id", "key", "changed_at", "old_source", "old_value", "new_fingerprint")
            SELECT "i" + 1, "id", 'field:Title', {old}, 2, json_quote('Lighthouse in the evening'), random() FROM "n";
            INSERT INTO "metadata_log_change" ("operation_row_id", "item_id", "key", "changed_at", "old_source", "old_value", "new_fingerprint")
            SELECT {count} + 2, "id", 'field:Title', {recent}, 3, json_quote('My lighthouse'), random() FROM "n";
            DROP TABLE "n";
            """,
            Token);
        await transaction.CommitAsync(Token);
    }

    private Task<LibraryDbContext> ContextAsync() => new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token);
}

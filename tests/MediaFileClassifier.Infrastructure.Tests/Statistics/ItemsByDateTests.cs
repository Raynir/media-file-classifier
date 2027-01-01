using System.Diagnostics;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Sizing;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries.GetItemsByDate;

namespace MediaFileClassifier.Infrastructure.Tests.Statistics;

/// <summary>
/// The items by date against a real library database (MFC-868): every bar counts exactly the items that the Date filter
/// finds for it, in several time zones.
/// </summary>
[Collection(TimingTestsCollection.Name)]
public sealed class ItemsByDateTests : IAsyncLifetime
{
    // UTC-3:30 with daylight saving time until 00:01 on 1 November, when the clocks go back to 23:01 on 31 October, as
    // in Newfoundland in 2009: the last hour of October happens again after November began.
    private static readonly TimeZoneInfo BackAcrossMidnight = TimeZoneInfo.CreateCustomTimeZone(
        "Test back",
        TimeSpan.FromHours(-3.5),
        "Test back",
        "Test standard",
        "Test daylight",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date,
                DateTime.MaxValue.Date,
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 1, 0), 3, 8),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 1, 0), 11, 1)),
        ]);

    private SearchTestBed bed = null!;
    private int number;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string> Zones() => ["UTC", "Plus3", "MidnightDst", "BackAcrossMidnight"];

    public async ValueTask InitializeAsync() => bed = await SearchTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task AnEmptyLibrary_HasNoBars() => Assert.Empty((await RunAsync()).Bars);

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task EveryYear_CountsWhatTheDateFilterFinds(string zone)
    {
        bed.Library.Clock.SetLocalTimeZone(Zone(zone));

        // Around every new year, in steps of half an hour, with each kind of date; one year has no items.
        foreach (var year in new[] { 1985, 1997, 1998, 2026, 2027, 2090 })
        {
            await AddAroundAsync(new DateTime(year, 1, 1));
        }

        var result = await RunAsync();

        Assert.False(result.ByMonth);
        Assert.Null(result.Bars[0].From);
        Assert.Null(result.Bars[^1].To);
        Assert.Equal(31, result.Bars.Count);
        Assert.Contains(result.Bars, bar => bar.Count == 0);
        await AssertMatchesTheFilterAsync(result);
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task EveryMonth_CountsWhatTheDateFilterFinds(string zone)
    {
        bed.Library.Clock.SetLocalTimeZone(Zone(zone));
        foreach (var month in new[] { 3, 4, 6, 11 })
        {
            await AddAroundAsync(new DateTime(2026, month, 1));
        }

        var result = await RunAsync();

        Assert.True(result.ByMonth);
        Assert.Equal(10, result.Bars.Count);
        await AssertMatchesTheFilterAsync(result);
    }

    [Fact]
    public async Task TheRepeatedEndOfAMonth_CountsInTheNextMonth_AsInTheFilter()
    {
        bed.Library.Clock.SetLocalTimeZone(BackAcrossMidnight);

        // 23:30 on 31 October for the second time, after 1 November began: the newest item.
        await AddAsync(null, null, new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero));

        var bar = Assert.Single((await RunAsync()).Bars);

        Assert.Equal(new ItemsByDateBar(new DateTime(2026, 11, 1), new DateTime(2026, 12, 1), 1), bar);
        await AssertMatchesTheFilterAsync(new ItemsByDate(true, [bar]));
    }

    [Fact]
    public async Task ItemsWithoutADateTaken_CountByTheirFileDate()
    {
        bed.Library.Clock.SetLocalTimeZone(DateFilterTests.Plus3);

        // Not analysed yet, and analysed without finding a date. 22:30 UTC on 31 December is in 2026 in UTC+3.
        var modified = new DateTimeOffset(2025, 12, 31, 22, 30, 0, TimeSpan.Zero);
        await AddAsync(null, null, modified);
        await AddAsync(null, null, modified, analysed: true);

        var bar = Assert.Single((await RunAsync()).Bars);

        Assert.Equal(new ItemsByDateBar(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1), 2), bar);
    }

    [Fact]
    public async Task ADateBeforeEveryInstant_CountsInEarlier()
    {
        // The start of year 1 in UTC+3 is three hours before it in UTC.
        await AddAsync(DateTime.MinValue, TimeSpan.FromHours(3), LibraryTestBed.Start);
        await AddAsync(new DateTime(2026, 5, 5), null, LibraryTestBed.Start);

        var result = await RunAsync();

        Assert.Equal(30, result.Bars.Count);
        Assert.Equal(new ItemsByDateBar(null, new DateTime(1998, 1, 1), 1), result.Bars[0]);
        await AssertMatchesTheFilterAsync(result);
    }

    [Fact]
    public async Task ExcludedItems_DontCount_AndMissingOnesDo()
    {
        await AddAsync(new DateTime(1990, 5, 5), null, LibraryTestBed.Start, status: MediaItemStatus.Excluded);
        await AddAsync(new DateTime(2026, 5, 5), null, LibraryTestBed.Start, status: MediaItemStatus.Missing);

        var result = await RunAsync();

        Assert.Equal(new ItemsByDateBar(new DateTime(2026, 5, 1), new DateTime(2026, 6, 1), 1), Assert.Single(result.Bars));
        await AssertMatchesTheFilterAsync(result);
    }

    [Large]
    [Fact]
    public async Task At100kItems_EveryYearAddsUp()
    {
        const int ItemCount = 100_000;
        var items = Enumerable.Range(0, ItemCount)
            .Select(i => NewItem(LibraryTestBed.Start.AddHours(-3 * (i % 90_000))))
            .ToList();
        await bed.Library.Library.Items.AddRangeAsync(items, Token);

        // As in a real library, most items are analysed, and some dates have an offset.
        using (var connection = bed.Library.Temporary.OpenConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO "technical_metadata" ("item_id", "width", "height", "orientation", "date_taken", "date_taken_offset", "extracted_at")
                SELECT "id", 4000, 3000, 1, "file_modified_at", CASE WHEN "rowid" % 3 = 0 THEN 10800000 END, "imported_at"
                FROM "media_item" WHERE "rowid" % 10 <> 0
                """;
            await command.ExecuteNonQueryAsync(Token);
        }

        await RunAsync();
        var times = new List<double>();
        ItemsByDate? result = null;
        for (var run = 0; run < 9; run++)
        {
            var clock = Stopwatch.StartNew();
            result = await RunAsync();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        var line = $"Items by date at {ItemCount:N0} items: median {times[times.Count / 2]:F1} ms, max {times[^1]:F1} ms.";
        TestContext.Current.SendDiagnosticMessage(line);
        if (Environment.GetEnvironmentVariable(LibraryStatisticsTests.ResultsVariable) is { Length: > 0 } results)
        {
            await File.AppendAllTextAsync(results, line + Environment.NewLine, Token);
        }

        Assert.Equal(ItemCount, result!.Bars.Sum(bar => bar.Count));
        if (TestPerformance.Enabled)
        {
            // About 240 ms on the development machine; the chart refreshes at most every 10 seconds.
            Assert.True(times[times.Count / 2] < 1000, line);
        }
    }

    private static TimeZoneInfo Zone(string name) => name switch
    {
        "Plus3" => DateFilterTests.Plus3,
        "MidnightDst" => DateFilterTests.MidnightDst,
        "BackAcrossMidnight" => BackAcrossMidnight,
        _ => TimeZoneInfo.Utc,
    };

    private static TechnicalMetadata Technical(MediaItem item, DateTime? taken, TimeSpan? offset) => new()
    {
        ItemId = item.Id,
        Width = 100,
        Height = 100,
        DateTaken = taken,
        DateTakenOffset = offset,
        DateTakenSource = taken is null ? null : DateTakenSource.ExifDateTimeOriginal,
        ExtractedAt = LibraryTestBed.Start,
    };

    private async Task<ItemsByDate> RunAsync() =>
        (await new GetItemsByDateQueryHandler(bed.Session, bed.Library.Clock).Handle(new GetItemsByDateQuery(), Token))!;

    private async Task AssertMatchesTheFilterAsync(ItemsByDate result)
    {
        foreach (var bar in result.Bars)
        {
            var filter = new SearchFilter { Conditions = [new FilterCondition(new DateFilter(bed.Library.Clock), bar.FilterValue)] };
            var found = await bed.SearchAsync(new SearchQuery { Filter = filter, Limit = 1 });
            Assert.True(found.TotalCount == bar.Count, $"{bar}: the filter finds {found.TotalCount}.");
        }

        var all = await bed.SearchAsync(new SearchQuery { Limit = 1 });
        Assert.Equal(all.TotalCount, result.Bars.Sum(bar => bar.Count));
    }

    // From four hours before to four hours after: a clock time, an instant, a clock time with an offset, and a file date.
    private async Task AddAroundAsync(DateTime midnight)
    {
        for (var step = -8; step <= 8; step++)
        {
            var time = midnight.AddMinutes(30 * step);
            await AddAsync(time, null, LibraryTestBed.Start);
            await AddAsync(time, TimeSpan.Zero, LibraryTestBed.Start);
            await AddAsync(time, TimeSpan.FromHours(2), LibraryTestBed.Start);
            await AddAsync(null, null, new DateTimeOffset(time, TimeSpan.Zero));
        }
    }

    private async Task AddAsync(DateTime? taken, TimeSpan? offset, DateTimeOffset modified, MediaItemStatus? status = null, bool analysed = false)
    {
        var item = NewItem(modified);
        if (status is { } value)
        {
            item.ChangeStatus(value, LibraryTestBed.Start);
        }

        await bed.Library.Library.Items.AddAsync(item, Token);
        if (taken is not null || analysed)
        {
            await bed.Library.Library.Items.ReplaceTechnicalMetadataAsync(Technical(item, taken, offset), Token);
        }
    }

    private MediaItem NewItem(DateTimeOffset modified)
    {
        number++;
        return MediaItem.Discover(bed.Library.Folder.Id, RelativePath.From($"album/IMG_{number:D6}.jpg"), MediaType.Image, 1000, modified, modified, (UInt128)number, LibraryTestBed.Start);
    }
}

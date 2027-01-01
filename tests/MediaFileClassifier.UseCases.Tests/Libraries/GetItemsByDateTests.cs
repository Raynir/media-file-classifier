using System.Globalization;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries.GetItemsByDate;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// How <see cref="GetItemsByDateQueryHandler"/> divides the dates into bars (MFC-868). It's 15 June 2026.
/// </summary>
public sealed class GetItemsByDateTests
{
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Handle_WithoutALibrary_ReturnsNull() =>
        Assert.Null(await new GetItemsByDateQueryHandler(new FakeLibrarySession(), clock).Handle(new GetItemsByDateQuery(), Token));

    [Fact]
    public async Task Handle_AnEmptyLibrary_HasNoBars() => Assert.Empty((await RunAsync()).Bars);

    [Fact]
    public async Task Handle_TwentyFourMonths_AreMonths_WithTheEmptyOnes()
    {
        var result = await RunAsync("2024-07-31", "2026-06-01", "2026-06-15");

        Assert.True(result.ByMonth);
        Assert.Equal(24, result.Bars.Count);
        Assert.Equal(new ItemsByDateBar(new DateTime(2024, 7, 1), new DateTime(2024, 8, 1), 1), result.Bars[0]);
        Assert.Equal(new ItemsByDateBar(new DateTime(2026, 6, 1), new DateTime(2026, 7, 1), 2), result.Bars[^1]);
        Assert.All(result.Bars.Skip(1).SkipLast(1), bar => Assert.Equal(0, bar.Count));
    }

    [Fact]
    public async Task Handle_TwentyFiveMonths_AreYears()
    {
        var result = await RunAsync("2024-06-30", "2026-06-01");

        Assert.False(result.ByMonth);
        Assert.Equal(["2024: 1", "2025: 0", "2026: 1"], Describe(result));
    }

    [Fact]
    public async Task Handle_ThirtyYears_HaveABarEach()
    {
        var result = await RunAsync("1997-05-05", "2026-06-01");

        Assert.Equal(30, result.Bars.Count);
        Assert.Equal("1997: 1", Describe(result)[0]);
    }

    [Fact]
    public async Task Handle_ThirtyOneYears_PutTheOldestTwoInEarlier()
    {
        var result = await RunAsync("1996-05-05", "1997-12-31", "1998-01-01", "2026-06-01");

        Assert.Equal(30, result.Bars.Count);
        Assert.Equal(["Earlier: 2", "1998: 1", "1999: 0"], Describe(result).Take(3));
        Assert.Equal(new DateTime(1998, 1, 1), result.Bars[0].To);
    }

    [Fact]
    public async Task Handle_YearsEndAtTheNewestItem()
    {
        var result = await RunAsync("2001-01-01", "2004-01-01");

        Assert.Equal(["2001: 1", "2002: 0", "2003: 0", "2004: 1"], Describe(result));
    }

    [Fact]
    public async Task Handle_DatesAfterThisYear_ShareOneBar_AndDontMoveTheOthers()
    {
        var years = await RunAsync("2020-01-01", "2023-01-01", "2026-12-31", "2027-01-01", "2099-01-01");
        var months = await RunAsync("2026-05-01", "2026-06-01", "2099-01-01");

        Assert.Equal(["2020: 1", "2021: 0", "2022: 0", "2023: 1", "2024: 0", "2025: 0", "2026: 1", "Later: 2"], Describe(years));
        Assert.Equal(new DateTime(2027, 1, 1), years.Bars[^1].From);
        Assert.True(months.ByMonth);
        Assert.Equal([1, 1, 1], months.Bars.Select(bar => bar.Count));
        Assert.Equal(new DateTime(2027, 1, 1), months.Bars[^1].From);
    }

    [Fact]
    public async Task Handle_OnlyDatesAfterThisYear_IsOneBar() => Assert.Equal(["Later: 1"], Describe(await RunAsync("2099-01-01")));

    [Fact]
    public async Task Handle_AnItemAddedBetweenTheReads_IsNotALaterOne()
    {
        var session = new FakeLibrarySession();
        var library = new FakeOpenLibrary(LibraryLayout.For(Path.GetTempPath(), "dates"), "dates");
        library.ItemList.Items.Add(Item("2015-05-05"));
        library.ItemList.BeforeCountByDate = () => library.ItemList.Items.Add(Item("2026-05-05"));
        await session.SetCurrentAsync(library);

        var result = await new GetItemsByDateQueryHandler(session, clock).Handle(new GetItemsByDateQuery(), Token);

        Assert.Equal(["2015: 1"], Describe(result!));
    }

    [Fact]
    public void FilterValue_HasTheDaysInTheSystemsTimeZone()
    {
        var (from, to) = (new DateTime(2024, 1, 1), new DateTime(2024, 7, 1));

        var value = new ItemsByDateBar(from, to, 1).FilterValue;

        // The filter's editor and chip read the days this way.
        Assert.Equal((from, to), (value.From!.Value.LocalDateTime, value.To!.Value.LocalDateTime));
        Assert.Null(new ItemsByDateBar(null, to, 1).FilterValue.From);
        Assert.Null(new ItemsByDateBar(from, null, 1).FilterValue.To);
    }

    private static MediaItem Item(string text)
    {
        var date = DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        return MediaItem.Discover(default, RelativePath.From(text + ".jpg"), MediaType.Image, 1, date, date, 1, date);
    }

    private static string[] Describe(ItemsByDate result) =>
    [
        .. result.Bars.Select(bar => $"{(bar.From is null ? "Earlier" : bar.To is null ? "Later" : bar.From.Value.Year.ToString(CultureInfo.InvariantCulture))}: {bar.Count}"),
    ];

    private async Task<ItemsByDate> RunAsync(params string[] dates)
    {
        var session = new FakeLibrarySession();
        var library = new FakeOpenLibrary(LibraryLayout.For(Path.GetTempPath(), "dates"), "dates");
        library.ItemList.Items.AddRange(dates.Select(Item));
        await session.SetCurrentAsync(library);
        return (await new GetItemsByDateQueryHandler(session, clock).Handle(new GetItemsByDateQuery(), Token))!;
    }
}

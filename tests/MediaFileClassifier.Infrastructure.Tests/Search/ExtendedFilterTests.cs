using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Search.Filters;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// The duration, file size, orientation, contains text, import date and has location filters (MFC-765) against a real
/// library, alone, combined and read back from a saved search.
/// </summary>
public sealed class ExtendedFilterTests : IAsyncLifetime
{
    private const long Mb = 1024 * 1024;

    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly ManualClock clock = new(Now);
    private readonly Dictionary<Id<MediaItem>, string> names = [];
    private SearchTestBed bed = null!;
    private FilterRegistry registry = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        bed = await SearchTestBed.CreateAsync();
        registry = new FilterRegistry(
        [
            new DurationFilter(),
            new FileSizeFilter(),
            new OrientationFilter(),
            new ContainsTextFilter(),
            new ImportDateFilter(clock),
            new HasLocationFilter(),
            new HasDuplicatesFilter(),
            new ContainsSpeechFilter(),
        ]);

        // wide: a landscape picture with text and a place; tall: a video turned by its orientation, 90 s long;
        // square: 2 % apart; old: imported long ago; bare: no technical metadata at all.
        await AddAsync("wide", 4000, 3000, size: 500_000, location: true, text: "OPEN 24 HOURS");
        await AddAsync("tall", 1920, 1080, ImageOrientation.Rotate90, TimeSpan.FromSeconds(90), 20 * Mb);
        await AddAsync("square", 1000, 981, duration: TimeSpan.FromSeconds(10), size: Mb, imported: Now.AddDays(-3));
        await AddAsync("old", 1000, 979, duration: TimeSpan.FromHours(1), size: 2048 * Mb, imported: Now.AddYears(-1));
        await AddAsync("bare", size: 1000, metadata: false);
    }

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Theory]
    [InlineData(null, 10d, "square")]
    [InlineData(10d, 60d, "square")]
    [InlineData(60d, 300d, "tall")]
    [InlineData(300d, 1800d, "")]
    [InlineData(1800d, null, "old")]
    [InlineData(0d, null, "old,square,tall")]
    public async Task Duration_KeepsTheLengthsInItsRange_BothEndsIncluded(double? min, double? max, string expected) =>
        Assert.Equal(expected, await SearchAsync(("duration", new RangeValue(min, max))));

    [Theory]
    [InlineData(null, 1d, "bare,square,wide")]
    [InlineData(1d, 10d, "square")]
    [InlineData(10d, 100d, "tall")]
    [InlineData(100d, 1024d, "")]
    [InlineData(1024d, null, "old")]
    public async Task FileSize_KeepsTheSizesInItsRange(double? minMb, double? maxMb, string expected) =>
        Assert.Equal(expected, await SearchAsync(("file-size", new RangeValue(minMb * Mb, maxMb * Mb))));

    [Theory]
    [InlineData("Landscape", "old,wide")]
    [InlineData("Portrait", "tall")]
    [InlineData("Square", "square")]
    [InlineData("Portrait,Square", "square,tall")]
    [InlineData("Round", "")]
    public async Task Orientation_IsTheShapeAsShown_WithinTwoPercentSquare(string shapes, string expected) =>
        Assert.Equal(expected, await SearchAsync(("orientation", new MultiSelectValue(shapes.Split(',')))));

    [Theory]
    [InlineData("has-text", true, "wide")]
    [InlineData("has-text", false, "bare,old,square,tall")]
    [InlineData("has-location", true, "wide")]
    [InlineData("has-location", false, "bare,old,square,tall")]
    [InlineData("has-duplicates", true, "")]
    [InlineData("has-duplicates", false, "bare,old,square,tall,wide")]
    [InlineData("has-speech", false, "bare,old,square,tall,wide")]
    public async Task YesAndNo_SplitTheItems(string filter, bool position, string expected) =>
        Assert.Equal(expected, await SearchAsync((filter, new BooleanValue(position))));

    [Fact]
    public async Task ContainsText_AfterTheUserDeletedTheText_IsNo()
    {
        var wide = names.Single(name => name.Value == "wide").Key;

        await bed.Library.Library.Metadata.UpdateAsync(
            wide,
            metadata => metadata.EditValue(DescriptiveField.OcrText, FieldValue.FromText(string.Empty), bed.Library.Clock.Tick()),
            Token);

        Assert.Equal(string.Empty, await SearchAsync(("has-text", new BooleanValue(true))));
    }

    [Theory]
    [InlineData("today", "bare,tall,wide")]
    [InlineData("last-7-days", "bare,square,tall,wide")]
    [InlineData("last-year", "old")]
    public async Task ImportDate_KeepsTheItemsAddedInThePreset(string preset, string expected) =>
        Assert.Equal(expected, await SearchAsync(("import-date", new DateRangeValue(preset, null, null))));

    [Fact]
    public async Task ImportDate_WithAnOwnRange_EndsBeforeItsEnd() =>
        Assert.Equal(
            "square",
            await SearchAsync(("import-date", new DateRangeValue(null, new DateTimeOffset(new DateTime(2026, 6, 10)), new DateTimeOffset(new DateTime(2026, 6, 13))))));

    [Fact]
    public async Task Filters_Combine_AndASavedSearchReadsThemBack()
    {
        var state = FilterState.Empty
            .Set("duration", new RangeValue(10, 300))
            .Set("file-size", new RangeValue(Mb, null))
            .Set("orientation", new MultiSelectValue(["Portrait", "Square"]))
            .Set("has-text", new BooleanValue(false))
            .Set("has-location", new BooleanValue(false))
            .Set("import-date", new DateRangeValue("today", null, null));

        var read = new FilterStateSerializer(registry, Microsoft.Extensions.Logging.Abstractions.NullLogger<FilterStateSerializer>.Instance)
            .Deserialize(FilterStateSerializer.Serialize(state));

        Assert.Equal(state, read);
        Assert.Equal("tall", await SearchAsync(read));
    }

    [Fact]
    public async Task ASavedSearchFromBefore_WithYesOnly_GivesTheSameResults()
    {
        // Saved searches held true or nothing for the yes/no filters (D1192).
        const string Saved = """{"version":1,"filters":[{"id":"has-speech","value":{"value":true}}]}""";
        await StoreSpeechAsync(names.Single(name => name.Value == "tall").Key);

        var state = new FilterStateSerializer(registry, Microsoft.Extensions.Logging.Abstractions.NullLogger<FilterStateSerializer>.Instance).Deserialize(Saved);

        Assert.Equal("tall", await SearchAsync(state));
        Assert.Equal("bare,old,square,wide", await SearchAsync(("has-speech", new BooleanValue(false))));
    }

    private async Task StoreSpeechAsync(Id<MediaItem> item)
    {
        var run = Domain.Analysis.AnalysisRun.Start(item, Domain.Analysis.AnalyzerKeys.Transcript, bed.Library.Model, null, bed.Library.Clock.Tick());
        run.Complete(bed.Library.Clock.Tick());
        var now = bed.Library.Clock.Tick();
        var transcript = ItemTranscript.For(run, TranscriptKind.Speech, "en", [(TimeSpan.Zero, TimeSpan.FromSeconds(4), "Hello")], now);
        await bed.Library.Library.AnalyzerStates.StoreTranscriptRunAsync(
            run,
            [],
            1,
            Domain.Analysis.AnalyzerState.Done(item, Domain.Analysis.AnalyzerKeys.Transcript, run.Id, now),
            transcript,
            false,
            Token);
    }

    private async Task AddAsync(
        string name,
        int width = 0,
        int height = 0,
        ImageOrientation orientation = ImageOrientation.Normal,
        TimeSpan? duration = null,
        long size = 1,
        DateTimeOffset? imported = null,
        bool location = false,
        string? text = null,
        bool metadata = true)
    {
        var number = names.Count + 1;
        var item = MediaItem.Discover(
            bed.Library.Folder.Id,
            RelativePath.From($"album/{name}.jpg"),
            MediaType.Image,
            size,
            Now.AddDays(-30),
            Now.AddDays(-30),
            (UInt128)number * 7919,
            imported ?? Now);
        await bed.Library.Library.Items.AddAsync(item, Token);
        if (metadata)
        {
            await bed.Library.Library.Items.UpdateAsync(
                item,
                new TechnicalMetadata
                {
                    ItemId = item.Id,
                    Width = width,
                    Height = height,
                    Orientation = orientation,
                    Duration = duration,
                    Location = location ? new GeoLocation(52.5, 13.4) : null,
                    ExtractedAt = Now,
                },
                Token);
        }

        if (text is not null)
        {
            await bed.Library.Library.Metadata.UpdateAsync(
                item.Id,
                value => value.EditValue(DescriptiveField.OcrText, FieldValue.FromText(text), bed.Library.Clock.Tick()),
                Token);
        }

        names[item.Id] = name;
    }

    private Task<string> SearchAsync(params (string Id, FilterValue Value)[] filters) =>
        SearchAsync(filters.Aggregate(FilterState.Empty, (state, filter) => state.Set(filter.Id, filter.Value)));

    private async Task<string> SearchAsync(FilterState state)
    {
        var results = await bed.SearchAsync(new SearchQuery { Filter = state.ApplyTo(new SearchFilter(), registry) });
        return string.Join(',', results.Hits.Select(hit => names[hit.ItemId]).Order(StringComparer.Ordinal));
    }
}

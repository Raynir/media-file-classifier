using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Tests.Browser;

namespace MediaFileClassifier.Ui.Tests.Search.Filters;

/// <summary>
/// A range filter's presets and its own range (D1191, D1195).
/// </summary>
public sealed class RangeFilterTests
{
    private const double Megabyte = 1024 * 1024;

    private readonly Localizer localizer = TestLocalizer.EnUs();

    [Theory]
    [InlineData("1:30", RangeFormat.Duration, 90d)]
    [InlineData("1:02:30", RangeFormat.Duration, 3750d)]
    [InlineData("1.5", RangeFormat.Duration, 90d)]
    [InlineData("90 s", RangeFormat.Duration, 90d)]
    [InlineData("5 min", RangeFormat.Duration, 300d)]
    [InlineData("1:75", RangeFormat.Duration, null)]
    [InlineData("-1", RangeFormat.Duration, null)]
    [InlineData("soon", RangeFormat.Duration, null)]
    [InlineData("25", RangeFormat.FileSize, 25 * Megabyte)]
    [InlineData("500 KB", RangeFormat.FileSize, 500 * 1024d)]
    [InlineData("1.5 gb", RangeFormat.FileSize, 1536 * Megabyte)]
    [InlineData("big", RangeFormat.FileSize, null)]
    public void WhatIsTyped_IsReadInItsUnit(string text, RangeFormat format, double? expected) =>
        Assert.Equal(expected, RangeText.Parse(text, format, CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(1, "0:10", "1:00")]
    [InlineData(0, "", "0:10")]
    [InlineData(2, "1:00", "")]
    public void APreset_FillsTheBoxesWithItsLimits(int preset, string from, string to)
    {
        var editor = new RangeFilterViewModel(new Lengths(), localizer);

        editor.SelectedPreset = editor.Presets[preset + 1];

        Assert.Equal((from, to), (editor.MinText, editor.MaxText));
        Assert.Equal(new Lengths().Presets[preset] is var range ? new RangeValue(range.Min, range.Max) : null, editor.Value);
    }

    [Fact]
    public void ARangeTyped_IsThePresetWithItsLimits_OrCustom()
    {
        var editor = new RangeFilterViewModel(new Lengths(), localizer);

        editor.MinText = "0:10";
        editor.MaxText = "1:00";
        editor.Apply();
        var asPreset = editor.SelectedPreset.Id;
        editor.MaxText = "1:05";
        editor.Apply();

        Assert.Equal("short", asPreset);
        Assert.Equal(editor.Presets[^1], editor.SelectedPreset);
    }

    [Fact]
    public void Any_EmptiesTheBoxes()
    {
        var editor = new RangeFilterViewModel(new Lengths(), localizer);
        editor.Load(new RangeValue(60, null));

        editor.SelectedPreset = editor.Presets[0];

        Assert.Null(editor.Value);
        Assert.Equal((string.Empty, string.Empty), (editor.MinText, editor.MaxText));
    }

    [Theory]
    [InlineData(10d, 60d, "short")]
    [InlineData(90d, null, "over 1:30")]
    [InlineData(null, 90d, "up to 1:30")]
    [InlineData(20d, 90d, "0:20 – 1:30")]
    public void AChip_NamesThePreset_OrTheEnds(double? min, double? max, string expected) =>
        Assert.Equal(expected, new RangeFilterViewModel(new Lengths(), localizer).Describe(new RangeValue(min, max)));

    [Theory]
    [InlineData(true, "99999999999")]
    [InlineData(true, "1e30")]
    [InlineData(false, "1e30 GB")]
    public void ANumberTooLargeToBeReal_IsNotApplied(bool length, string text)
    {
        var editor = new RangeFilterViewModel(length ? new Lengths() : new Sizes(), localizer) { MinText = text };

        editor.Apply();

        Assert.NotNull(editor.Error);
        Assert.Null(editor.Value);
    }

    [Theory]
    [InlineData(90_000d, "over 25:00:00")]
    [InlineData(1e30, "over 1000000:00:00")]
    public void ALengthOfADayOrMore_KeepsCountingHours(double seconds, string expected) =>
        Assert.Equal(expected, new RangeFilterViewModel(new Lengths(), localizer).Describe(new RangeValue(seconds, null)));

    [Fact]
    public void ABoxNotTypedIn_KeepsItsExactValue()
    {
        var editor = new RangeFilterViewModel(new Sizes(), localizer);
        editor.Load(new RangeValue(512_000, null));

        editor.Normalize();
        editor.MaxText = "2";
        editor.Apply();

        Assert.Equal(new RangeValue(512_000, 2 * Megabyte), editor.Value);
    }

    [Theory]
    [InlineData(true, "Enter a length, such as 1:30.")]
    [InlineData(false, "Enter a size, such as 25.")]
    public void TextThatCannotBeRead_SaysWhatToType(bool length, string expected)
    {
        var editor = new RangeFilterViewModel(length ? new Lengths() : new Sizes(), localizer) { MinText = "x" };

        editor.Apply();

        Assert.Equal(expected, editor.Error);
    }

    [Fact]
    public Task WhatIsTyped_AppliesAfterAPause() => TestApp.RunAsync(() =>
    {
        var clock = new ManualClock();
        using var editor = new RangeFilterViewModel(new Lengths(), localizer, clock);
        var changes = 0;
        editor.ValueChanged += (_, _) => changes++;

        editor.MinText = "1";
        clock.Advance(RangeFilterViewModel.ApplyDelay - TimeSpan.FromMilliseconds(1));
        editor.MinText = "2";
        clock.Advance(RangeFilterViewModel.ApplyDelay - TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, changes);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Pump.Until(() => changes == 1);

        Assert.Equal(new RangeValue(120, null), editor.Value);
    });

    private sealed class Lengths : FilterDefinition<RangeValue>, IFilterRangeInfo, IFilterPresets
    {
        public override string Id => "lengths";

        public override string DisplayNameKey => "Filter_Test_lengths";

        public override int Order => 1;

        public override FilterValueKind Kind => FilterValueKind.Range;

        public string? UnitKey => null;

        public double? Minimum => 0;

        public double? Maximum => null;

        public RangeFormat Format => RangeFormat.Duration;

        public IReadOnlyList<FilterPreset> Presets { get; } =
            [new("tiny", "Tiny", null, 10), new("short", "Short", 10, 60), new("long", "Long", 60, null)];

        protected override string? ToSql(RangeValue value, IFilterSql sql) => "1";
    }

    private sealed class Sizes : FilterDefinition<RangeValue>, IFilterRangeInfo
    {
        public override string Id => "sizes";

        public override string DisplayNameKey => "Filter_Test_sizes";

        public override int Order => 2;

        public override FilterValueKind Kind => FilterValueKind.Range;

        public string? UnitKey => null;

        public double? Minimum => 0;

        public double? Maximum => null;

        public RangeFormat Format => RangeFormat.FileSize;

        protected override string? ToSql(RangeValue value, IFilterSql sql) => "1";
    }
}

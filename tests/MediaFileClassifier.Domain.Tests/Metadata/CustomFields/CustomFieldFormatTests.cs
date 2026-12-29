using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Domain.Tests.Metadata.CustomFields;

public sealed class CustomFieldFormatTests
{
    private static readonly CultureInfo Russian = Culture(",", "\u00a0", "dd.MM.yyyy");
    private static readonly CultureInfo German = Culture(",", ".", "dd.MM.yyyy");
    private static readonly CultureInfo American = Culture(".", ",", "M/d/yy");

    [Theory]
    [InlineData("12,5", 12.5)]
    [InlineData("12.5", 12.5)]
    [InlineData(" -3 ", -3)]
    [InlineData("0,000000000000001", 0.000000000000001)]
    [InlineData("123456789012345", 123456789012345)]
    public void TryReadNumber_ReadsTheSystemsFormatAndADot(string text, double expected)
    {
        Assert.True(CustomFieldFormat.TryReadNumber(text, Russian, out var value));
        Assert.Equal(expected, value.Number);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12 km")]
    [InlineData("1234567890123456")]
    [InlineData("0.0000000000000001")]
    [InlineData("1e5")]
    [InlineData("NaN")]
    public void TryReadNumber_RefusesOtherTextAndMoreThan15Digits(string text) =>
        Assert.False(CustomFieldFormat.TryReadNumber(text, Russian, out _));

    [Fact]
    public void TryReadNumber_DoesNotGuessAtThousands()
    {
        Assert.False(CustomFieldFormat.TryReadNumber("1.234", German, out _));
        Assert.False(CustomFieldFormat.TryReadNumber("1,234", American, out _));
        Assert.True(CustomFieldFormat.TryReadNumber("1.25", German, out var value));
        Assert.Equal(1.25, value.Number);
        Assert.True(CustomFieldFormat.TryReadNumber("0.125", German, out value));
        Assert.Equal(0.125, value.Number);
    }

    [Theory]
    [InlineData("24.12.2026")]
    [InlineData("2026-12-24")]
    public void TryReadDate_ReadsTheSystemsFormatAndIso(string text)
    {
        Assert.True(CustomFieldFormat.TryReadDate(text, Russian, out var value));
        Assert.Equal(new DateOnly(2026, 12, 24), value.Date);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("31.02.2026")]
    [InlineData("tomorrow")]
    [InlineData("")]
    public void TryReadDate_RefusesOtherText(string text) => Assert.False(CustomFieldFormat.TryReadDate(text, Russian, out _));

    [Theory]
    [InlineData("04-Dec-2026")]
    [InlineData("4-Dec-2026")]
    [InlineData("4-Dec-26")]
    public void TryReadDate_ReadsAFormatWithTheNameOfTheMonth(string text)
    {
        Assert.True(CustomFieldFormat.TryReadDate(text, Culture(".", ",", "dd-MMM-yyyy"), out var value));
        Assert.Equal(new DateOnly(2026, 12, 4), value.Date);
    }

    [Fact]
    public void ToText_WritesADayOutsideTheSystemsCalendarAsIso()
    {
        var saudi = Culture(".", ",", "dd/MM/yyyy");
        saudi.DateTimeFormat = (DateTimeFormatInfo)CultureInfo.GetCultureInfo("ar-SA").DateTimeFormat.Clone();
        saudi.DateTimeFormat.Calendar = new UmAlQuraCalendar();

        Assert.Equal("1850-03-04", CustomFieldFormat.ToText(CustomFieldValue.FromDate(new DateOnly(1850, 3, 4)), saudi));
    }

    [Fact]
    public void ToText_WritesAYearOfFourDigits_ThatIsReadBack()
    {
        var value = CustomFieldValue.FromDate(new DateOnly(1926, 3, 4));
        var text = CustomFieldFormat.ToText(value, American);

        Assert.Equal("3/4/1926", text);
        Assert.True(CustomFieldFormat.TryReadDate(text, American, out var read));
        Assert.Equal(value, read);
    }

    [Fact]
    public void ToInvariantText_IsTheSameOnEverySystem()
    {
        Assert.Equal("-1234.5", CustomFieldFormat.ToInvariantText(CustomFieldValue.FromNumber(-1234.5)));
        Assert.Equal("0.000001", CustomFieldFormat.ToInvariantText(CustomFieldValue.FromNumber(0.000001)));
        Assert.Equal("2026-12-24", CustomFieldFormat.ToInvariantText(CustomFieldValue.FromDate(new DateOnly(2026, 12, 24))));
        Assert.Equal("4", CustomFieldFormat.ToInvariantText(CustomFieldValue.FromRating(4)));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(4.5, false)]
    [InlineData(0, false)]
    [InlineData(6, false)]
    public void Convert_NumberToRating_NeedsWholeNumbersFrom1To5(double number, bool fits) =>
        Assert.Equal(fits, CustomFieldFormat.Convert(CustomFieldValue.FromNumber(number), CustomFieldType.Rating, Russian, _ => throw new InvalidOperationException()) is not null);

    [Fact]
    public void Convert_ToChoice_RefusesSeveralLines()
    {
        var choice = CustomFieldValue.FromChoice(Id<CustomFieldChoice>.New(), "x");

        Assert.Same(choice, CustomFieldFormat.Convert(CustomFieldValue.FromText("Wedding"), CustomFieldType.Choice, Russian, _ => choice));
        Assert.Null(CustomFieldFormat.Convert(CustomFieldValue.FromText("Two\nlines"), CustomFieldType.Choice, Russian, _ => choice));
        Assert.Null(CustomFieldFormat.Convert(CustomFieldValue.FromText(new string('x', 101)), CustomFieldType.Choice, Russian, _ => choice));
    }

    [Fact]
    public void LogValue_BringsBackEveryType()
    {
        CustomFieldValue[] values =
        [
            CustomFieldValue.FromText("Note: a, b\nsecond"),
            CustomFieldValue.FromNumber(0.1),
            CustomFieldValue.FromDate(new DateOnly(2026, 12, 24)),
            CustomFieldValue.FromChoice(Id<CustomFieldChoice>.New(), "Wedding"),
            CustomFieldValue.FromRating(3),
        ];

        Assert.All(values, value => Assert.Equal(value, CustomFieldValue.FromLogValue(value.ToLogValue())));
        Assert.Null(CustomFieldValue.FromLogValue(FieldValue.FromText("Unknown:1")));
        Assert.Null(CustomFieldValue.FromLogValue(null));
    }

    // Built by hand, so the test doesn't depend on the system's culture data.
    private static CultureInfo Culture(string separator, string group, string date)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = separator;
        culture.NumberFormat.NumberGroupSeparator = group;
        culture.DateTimeFormat.ShortDatePattern = date;
        return culture;
    }
}

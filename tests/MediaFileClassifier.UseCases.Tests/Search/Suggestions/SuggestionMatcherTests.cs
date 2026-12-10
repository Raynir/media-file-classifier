using System.Diagnostics;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Search.Suggestions;

#pragma warning disable RS0030 // the real clock times the matching against the popup's budget, MFC-516

namespace MediaFileClassifier.UseCases.Tests.Search.Suggestions;

/// <summary>
/// Matching what is typed against the suggestion data (E09-S07-T01, D773): by prefix, ignoring case and diacritics,
/// ranked, limited, and leaving out what is already in the filter.
/// </summary>
public sealed class SuggestionMatcherTests
{
    private static readonly SuggestionData Data = new(
        [new("sunset", 40), new("beach party", 14), new("Beach", 128), new("Bear", 14), new("ёлка", 3), new("Café", 2), new("boat", 1), new("bench", 9)],
        [
            new("1", "Trips", ["Trips"], 60),
            new("2", "Beach trips", ["Trips", "Beach trips"], 52),
            new("3", "Old beach", ["Old beach"], 5),
            new("4", "Bears", ["Bears"], 1),
            new("5", "Sunsets", ["Sunsets"], 9),
        ],
        [],
        []);

    [Theory]
    [InlineData("Ёлка", "елка")]
    [InlineData("Café", "cafe")]
    [InlineData("BEACH Party", "beach party")]
    public void Fold_IgnoresCaseAndDiacritics(string text, string expected) => Assert.Equal(expected, SuggestionMatcher.Fold(text));

    [Fact]
    public void Tags_MatchByPrefix_MostUsedFirst_ThenAToZ_AtMostFive()
    {
        Assert.Equal(["Beach", "beach party", "Bear", "bench", "boat"], SuggestionMatcher.Tags(Data, "b", []).Select(tag => tag.Name));
        Assert.Equal(["Beach", "beach party", "Bear"], SuggestionMatcher.Tags(Data, "BE", [], limit: 3).Select(tag => tag.Name));
        Assert.Equal(["Beach", "beach party"], SuggestionMatcher.Tags(Data, "beac", []).Select(tag => tag.Name));
    }

    [Theory]
    [InlineData("ел", "ёлка")]
    [InlineData("ЁЛ", "ёлка")]
    [InlineData("cafe", "Café")]
    public void Tags_IgnoreCaseAndDiacritics(string typed, string expected) => Assert.Equal(expected, Assert.Single(SuggestionMatcher.Tags(Data, typed, [])).Name);

    [Fact]
    public void Tags_LeaveOutTagsAlreadyInTheFilter_AndMatchOnlyTheStart()
    {
        Assert.Equal(["beach party"], SuggestionMatcher.Tags(Data, "beach", ["BEACH"]).Select(tag => tag.Name));
        Assert.Empty(SuggestionMatcher.Tags(Data, "party", []));
        Assert.Empty(SuggestionMatcher.Tags(Data, "  ", []));
    }

    [Fact]
    public void Collections_MatchTheStartOfAnyWord_AToZ_AtMostThree_WithoutThoseInTheFilter()
    {
        Assert.Equal(["Beach trips", "Bears", "Old beach"], SuggestionMatcher.Collections(Data, "b", []).Select(collection => collection.Name));
        Assert.Equal(["Beach trips", "Trips"], SuggestionMatcher.Collections(Data, "trip", []).Select(collection => collection.Name));
        Assert.Equal(["Bears", "Old beach"], SuggestionMatcher.Collections(Data, "bea", ["2"]).Select(collection => collection.Name));
        Assert.Empty(SuggestionMatcher.Collections(Data, "rips", []));
    }

    [Fact]
    public void Values_KeepTheirOrder_AllWithAnEmptyPrefix_WithoutThoseUsedAlready()
    {
        string[] values = ["jpeg", "png", "mp4", "JPEG"];

        Assert.Equal(["jpeg", "png"], SuggestionMatcher.Values(values, string.Empty, [], limit: 2));
        Assert.Equal(["jpeg"], SuggestionMatcher.Values(values, "J", [], limit: 8));
        Assert.Equal(["png", "mp4"], SuggestionMatcher.Values(values, string.Empty, ["JPEG"], limit: 8));
    }

    [Fact]
    public void Matching_TwentyThousandTagsAndAThousandCollections_AnswersWithinTheKeystrokeBudget()
    {
        var syllables = new[] { "ba", "be", "bo", "ca", "da", "ke", "la", "mo", "na", "pa", "ri", "sa", "ta", "vo", "zu" };
        var data = new SuggestionData(
            [.. Enumerable.Range(0, 20_000).Select(index => new TagSource(syllables[index % 15] + syllables[index / 15 % 15] + index, 20_000 - index))],
            [.. Enumerable.Range(0, 1_000).Select(index => new CollectionSource(index.ToString(System.Globalization.CultureInfo.InvariantCulture), $"Trip {syllables[index % 15]} {index}", [$"Trip {index}"], index))],
            [],
            []);
        SuggestionMatcher.Tags(data, "b", []);

        var clock = Stopwatch.StartNew();
        foreach (var typed in new[] { "b", "ba", "s", "z", "t" })
        {
            SuggestionMatcher.Tags(data, typed, []);
            Assert.NotEmpty(SuggestionMatcher.Collections(data, typed, []));
        }

        var each = clock.Elapsed / 5;
        TestContext.Current.SendDiagnosticMessage($"Suggestions for 20,000 tags and 1,000 collections: {each.TotalMilliseconds:F2} ms per keystroke.");
        if (TestPerformance.Enabled)
        {
            Assert.True(each <= TimeSpan.FromMilliseconds(50), $"A keystroke took {each.TotalMilliseconds:F1} ms.");
        }
    }
}

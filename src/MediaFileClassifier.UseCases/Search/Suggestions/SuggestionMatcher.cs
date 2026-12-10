using System.Globalization;
using System.Text;

namespace MediaFileClassifier.UseCases.Search.Suggestions;

/// <summary>
/// Matches what is typed against <see cref="SuggestionData"/> (E09-S07, D773): by prefix, ignoring case and diacritics
/// (ё = е, D219), in memory so every keystroke is answered at once.
/// </summary>
public static class SuggestionMatcher
{
    /// <summary>
    /// The most tag rows (D773).
    /// </summary>
    public const int TagLimit = 5;

    /// <summary>
    /// The most collection rows (D773).
    /// </summary>
    public const int CollectionLimit = 3;

    /// <summary>
    /// Folds text for matching: lower case, without diacritics, so "Ёлка" and "елка" or "Café" and "cafe" match.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The folded text.</returns>
    public static string Fold(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Returns the tags that start with a prefix, most used first, then A to Z.
    /// </summary>
    /// <param name="data">The data to match.</param>
    /// <param name="prefix">What is typed; at least one character.</param>
    /// <param name="excluded">Tags not to offer (already in the filter), compared ignoring case and diacritics.</param>
    /// <param name="limit">The most tags to return.</param>
    /// <returns>The matching tags.</returns>
    public static IReadOnlyList<TagSource> Tags(SuggestionData data, string prefix, IEnumerable<string> excluded, int limit = TagLimit)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(excluded);
        var key = Fold(prefix.Trim());
        if (key.Length == 0)
        {
            return [];
        }

        var skip = excluded.Select(Fold).ToHashSet(StringComparer.Ordinal);

        // The data is already most used first; the order by count keeps that true whatever loaded it.
        return [.. data.Tags
            .Where(tag => tag.Key.StartsWith(key, StringComparison.Ordinal) && !skip.Contains(tag.Key))
            .OrderByDescending(tag => tag.ItemCount)
            .ThenBy(tag => tag.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)];
    }

    /// <summary>
    /// Returns the collections whose name, or any word in it, starts with a prefix, A to Z.
    /// </summary>
    /// <param name="data">The data to match.</param>
    /// <param name="prefix">What is typed; at least one character.</param>
    /// <param name="excluded">Collection option values not to offer (already in the filter).</param>
    /// <param name="limit">The most collections to return.</param>
    /// <returns>The matching collections.</returns>
    public static IReadOnlyList<CollectionSource> Collections(SuggestionData data, string prefix, IEnumerable<string> excluded, int limit = CollectionLimit)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(excluded);
        var key = Fold(prefix.Trim());
        if (key.Length == 0)
        {
            return [];
        }

        var skip = excluded.ToHashSet(StringComparer.Ordinal);
        return [.. data.Collections
            .Where(collection => !skip.Contains(collection.Value) && collection.Words.Any(word => word.StartsWith(key, StringComparison.Ordinal)))
            .OrderBy(collection => collection.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(collection => string.Join('/', collection.Path), StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)];
    }

    /// <summary>
    /// Returns the values that start with a prefix, keeping their order; with an empty prefix, the first ones.
    /// </summary>
    /// <param name="values">The values, in the order to offer them.</param>
    /// <param name="prefix">What is typed after the operator's colon; empty for every value.</param>
    /// <param name="excluded">Values not to offer (already used by the same operator), compared ignoring case and diacritics.</param>
    /// <param name="limit">The most values to return.</param>
    /// <returns>The matching values.</returns>
    public static IReadOnlyList<string> Values(IEnumerable<string> values, string prefix, IEnumerable<string> excluded, int limit)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(excluded);
        var key = Fold(prefix.Trim());
        var skip = excluded.Select(Fold).ToHashSet(StringComparer.Ordinal);
        return [.. values
            .Select(value => (Value: value, Key: Fold(value)))
            .Where(value => value.Key.StartsWith(key, StringComparison.Ordinal) && !skip.Contains(value.Key))
            .Select(value => value.Value)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)];
    }

    /// <summary>
    /// Folds a name and returns it from the start of each of its words, so a prefix can match any word.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The folded name, then the folded rest from each later word on.</returns>
    internal static IReadOnlyList<string> WordKeys(string name)
    {
        var folded = Fold(name);
        var keys = new List<string> { folded };
        for (var index = 1; index < folded.Length; index++)
        {
            if (char.IsLetterOrDigit(folded[index]) && !char.IsLetterOrDigit(folded[index - 1]))
            {
                keys.Add(folded[index..]);
            }
        }

        return keys;
    }
}

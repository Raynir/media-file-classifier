using System.Globalization;
using System.Security.Cryptography;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.History.RecordSearch;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.UseCases.Search.History;

/// <summary>
/// Tells which searches are the same one in the history (D777): the same mode, text (case and outer spaces ignored),
/// filters, and similar items or picture content.
/// </summary>
public static class SearchHistoryKeys
{
    /// <summary>
    /// Describes the search the results show now, or <see langword="null"/> when there's nothing to search for: plain
    /// browsing, with or without filters, isn't recorded.
    /// </summary>
    /// <param name="text">The search text.</param>
    /// <param name="filters">The filters in force.</param>
    /// <param name="similar">The items of a "find similar" search.</param>
    /// <param name="image">The picture of an image search.</param>
    /// <param name="imageHash">Gives the content hash of a picture (<see cref="HashImage"/>); the caller may cache it.</param>
    /// <returns>The search, or <see langword="null"/>.</returns>
    public static ExecutedSearch? Describe(string text, FilterState filters, SimilarSource? similar, ReferenceImage? image, Func<ReferenceImage, string> imageHash)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(imageHash);

        var filtersJson = filters.IsEmpty ? string.Empty : FilterStateSerializer.Serialize(filters);
        if (similar is not null)
        {
            var ids = string.Join(',', similar.ItemIds.Select(id => id.Value.ToString("N", CultureInfo.InvariantCulture)));
            return new(SearchHistoryMode.Similar, string.Empty, filters, similar, null, Key(SearchHistoryMode.Similar, string.Empty, filtersJson, ids));
        }

        if (image is not null)
        {
            return new(SearchHistoryMode.Image, string.Empty, filters, null, image, Key(SearchHistoryMode.Image, string.Empty, filtersJson, imageHash(image)));
        }

        var trimmed = text.Trim();
        return trimmed.Length == 0
            ? null
            : new(SearchHistoryMode.Text, trimmed, filters, null, null, Key(SearchHistoryMode.Text, trimmed, filtersJson, string.Empty));
    }

    /// <summary>
    /// Hashes a picture's content, so the same picture given twice is one entry.
    /// </summary>
    /// <param name="image">The picture.</param>
    /// <returns>The SHA-256 of its bytes, in hex.</returns>
    public static string HashImage(ReferenceImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return Convert.ToHexStringLower(SHA256.HashData(image.Image.Data.Span));
    }

    private static string Key(SearchHistoryMode mode, string text, string filtersJson, string source) =>
        string.Join('\n', ((int)mode).ToString(CultureInfo.InvariantCulture), text.ToUpperInvariant(), filtersJson, source);
}

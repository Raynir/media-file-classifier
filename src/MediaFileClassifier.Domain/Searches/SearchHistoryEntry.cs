using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Searches;

/// <summary>
/// What a recent search searched for (E09-S08).
/// </summary>
public enum SearchHistoryMode
{
    /// <summary>The text typed in the search box.</summary>
    Text = 0,

    /// <summary>"Find similar" to one or several items.</summary>
    Similar = 1,

    /// <summary>A picture given to the search box.</summary>
    Image = 2,
}

/// <summary>
/// A search the user ran, kept per library to run again (E09-S08, D777). The same search (<see cref="MatchKey"/>) is one
/// entry, which moves to the top with a new time when it runs again.
/// </summary>
public sealed class SearchHistoryEntry
{
    /// <summary>
    /// The number of entries kept per library; the oldest fall away (D777).
    /// </summary>
    public const int MaxEntries = 50;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchHistoryEntry"/> class.
    /// </summary>
    /// <param name="id">The entry's ID.</param>
    /// <param name="mode">What was searched for.</param>
    /// <param name="text">The search text; empty for a similar or image search.</param>
    /// <param name="filtersJson">The filters as JSON, or <see langword="null"/> for none.</param>
    /// <param name="similarItemIds">The items of a similar search; empty for the other modes.</param>
    /// <param name="sourceName">The first similar item's name or the picture's file name; <see langword="null"/> for text.</param>
    /// <param name="imageFile">The stored copy of the picture of an image search; <see langword="null"/> for the other modes.</param>
    /// <param name="matchKey">What makes two searches the same: mode, text, filters and source.</param>
    /// <param name="executedAt">When it last ran.</param>
    public SearchHistoryEntry(
        Id<SearchHistoryEntry> id,
        SearchHistoryMode mode,
        string text,
        string? filtersJson,
        IReadOnlyList<Id<MediaItem>> similarItemIds,
        string? sourceName,
        string? imageFile,
        string matchKey,
        DateTimeOffset executedAt)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(similarItemIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(matchKey);
        switch (mode)
        {
            case SearchHistoryMode.Text when text.Trim().Length == 0:
                throw new ArgumentException("A text search needs its text.", nameof(text));
            case SearchHistoryMode.Similar when similarItemIds.Count == 0:
                throw new ArgumentException("A similar search needs its items.", nameof(similarItemIds));
            case SearchHistoryMode.Image when string.IsNullOrWhiteSpace(imageFile):
                throw new ArgumentException("An image search needs its picture.", nameof(imageFile));
            case not (SearchHistoryMode.Text or SearchHistoryMode.Similar or SearchHistoryMode.Image):
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown search mode.");
        }

        Id = id;
        Mode = mode;
        Text = text;
        FiltersJson = string.IsNullOrEmpty(filtersJson) ? null : filtersJson;
        SimilarItemIds = similarItemIds;
        SourceName = sourceName;
        ImageFile = imageFile;
        MatchKey = matchKey;
        ExecutedAt = executedAt;
    }

    /// <summary>
    /// Gets the entry's ID.
    /// </summary>
    public Id<SearchHistoryEntry> Id { get; private set; }

    /// <summary>
    /// Gets what was searched for.
    /// </summary>
    public SearchHistoryMode Mode { get; private set; }

    /// <summary>
    /// Gets the search text; empty for a similar or image search.
    /// </summary>
    public string Text { get; private set; }

    /// <summary>
    /// Gets the filters as JSON (the filter state format of E10-S01-T02), or <see langword="null"/> for none.
    /// </summary>
    public string? FiltersJson { get; private set; }

    /// <summary>
    /// Gets the items of a similar search, the first one shown by name; empty for the other modes.
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> SimilarItemIds { get; private set; }

    /// <summary>
    /// Gets the first similar item's file name or the picture's file name, as shown in the row.
    /// </summary>
    public string? SourceName { get; private set; }

    /// <summary>
    /// Gets the file name of the stored copy of the picture of an image search, in the library's search images folder.
    /// </summary>
    public string? ImageFile { get; private set; }

    /// <summary>
    /// Gets what makes two searches the same: the mode, the text (case ignored), the filters and the items or picture.
    /// </summary>
    public string MatchKey { get; private set; }

    /// <summary>
    /// Gets when the search last ran.
    /// </summary>
    public DateTimeOffset ExecutedAt { get; private set; }
}

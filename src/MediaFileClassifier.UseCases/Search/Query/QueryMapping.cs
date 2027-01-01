using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Search.Filters;

namespace MediaFileClassifier.UseCases.Search.Query;

/// <summary>
/// The IDs of the registered filters that query operators set (E09-S10), the same as the filter panel's.
/// </summary>
public static class QueryFilterIds
{
    /// <summary>The media type filter, for <c>type:</c>.</summary>
    public const string MediaType = "media-type";

    /// <summary>The Processing status filter.</summary>
    public const string Status = "status";

    /// <summary>The file format filter, for <c>format:</c>.</summary>
    public const string FileFormat = "file-format";

    /// <summary>The favorite filter, for <c>favorite:</c>.</summary>
    public const string Favorite = "favorite";

    /// <summary>The date filter, for <c>after:</c> and <c>before:</c>.</summary>
    public const string Date = "date";

    /// <summary>The folder filter, for <c>folder:</c>.</summary>
    public const string Folder = "folder";

    /// <summary>The collection filter, for <c>collection:</c>.</summary>
    public const string Collection = "collection";

    /// <summary>The tag filter, for <c>tag:</c>.</summary>
    public const string Tags = "tags";

    /// <summary>The Outdated analysis filter.</summary>
    public const string Outdated = "outdated";
}

/// <summary>
/// What a parsed query means for the search (E09-S10-T02): the filters its operators set, the text left for the keyword
/// and semantic searches, and the conditions on the indexed text.
/// </summary>
/// <param name="Filters">The filters the operators set; only those.</param>
/// <param name="Text">The words to search for and rank by: plain words, the words of positive phrases and of positive
/// field-restricted words, and text the parser didn't understand. Empty when there are none.</param>
/// <param name="TextMatches">Conditions every result must meet: phrases, excluded words and phrases, and words in some
/// fields only.</param>
/// <param name="Hints">The parser's hints, and the parts the mapping searched as plain text or ignored.</param>
public sealed record QueryMapping(FilterState Filters, string Text, IReadOnlyList<TextMatch> TextMatches, IReadOnlyList<QueryHint> Hints)
{
    /// <summary>
    /// Gets the mapping of an empty query.
    /// </summary>
    public static QueryMapping Empty { get; } = new(FilterState.Empty, string.Empty, [], []);

    /// <summary>
    /// Combines the operators' filters with other filters, e.g. the filter panel's: a filter an operator sets replaces
    /// the other value for that filter, and the rest are kept.
    /// </summary>
    /// <param name="filters">The other filters.</param>
    /// <returns>The combined filters.</returns>
    public FilterState ApplyTo(FilterState filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        return Filters.Values.Aggregate(filters, (state, pair) => state.Set(pair.Key, pair.Value));
    }

    /// <summary>
    /// Adds the conditions on the indexed text to a search filter.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <returns>The filter with <see cref="TextMatches"/>.</returns>
    public SearchFilter ApplyTo(SearchFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return TextMatches.Count == 0 ? filter : filter with { TextMatches = [.. filter.TextMatches ?? [], .. TextMatches] };
    }
}

/// <summary>
/// Filters written as query operators (E09-S10), for showing the filter panel's choices in the search bar.
/// </summary>
/// <param name="Nodes">The operators.</param>
/// <param name="Unexpressed">The IDs of the filters, or parts of them, that have no operator, e.g. a date preset.</param>
public sealed record QueryOperators(IReadOnlyList<FieldNode> Nodes, IReadOnlyList<string> Unexpressed);

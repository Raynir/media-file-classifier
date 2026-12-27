using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.Abstractions.Search;

/// <summary>
/// The values of one filter to count (E10-S06).
/// </summary>
/// <param name="Filter">The filter.</param>
/// <param name="Values">The values to count, each once.</param>
/// <param name="Current">The filter's value now, or <see langword="null"/> if it isn't set.</param>
public sealed record FacetRequest(IFacetFilter Filter, IReadOnlyList<string> Values, FilterValue? Current = null);

/// <summary>
/// The counts of one filter's values.
/// </summary>
/// <param name="FilterId">The filter's ID.</param>
/// <param name="Counts">How many items have each value counted.</param>
/// <param name="LimitReached">Whether the search was cut (<see cref="SearchResults.LimitReached"/>), so there may be more
/// items than each count says ("12+", D1196).</param>
public sealed record FacetCounts(string FilterId, IReadOnlyDictionary<string, int> Counts, bool LimitReached = false);

/// <summary>
/// The items to count facets among.
/// </summary>
/// <param name="Filter">The filter they pass.</param>
/// <param name="Terms">The terms they match, as in <see cref="KeywordSearch"/>, or <see langword="null"/>.</param>
/// <param name="OnlyDocumentIds">If given, only these documents, e.g. ranked results.</param>
public sealed record FacetScope(SearchFilter Filter, IReadOnlyList<string>? Terms = null, IReadOnlyCollection<int>? OnlyDocumentIds = null);

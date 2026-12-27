using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.CountFacets;

/// <summary>
/// Counts how many items each filter value would find (E10-S06, D1196 to D1200), for the filters of some groups or some
/// filters by ID. Without search text the counts are exact; a search counts its results. A filter without a count is
/// missing from the answer: its count failed or didn't finish in <see cref="TimeLimit"/>.
/// </summary>
/// <param name="Search">The search whose results are counted: a <see cref="SearchMediaQuery"/> or a
/// <see cref="FindSimilar.FindSimilarQuery"/>, with the filters set now. Its order and page don't matter.</param>
/// <param name="Groups">The groups of the Filters flyout to count.</param>
public sealed record CountFacetsQuery(IRequest<MediaSearchResults> Search, IReadOnlyCollection<FilterGroup> Groups) : IRequest<FacetCountResults>
{
    /// <summary>
    /// How long counting may take. What's counted by then is returned.
    /// </summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets the values to count of some filters, by filter ID, such as the tag suggestions shown or collections with
    /// their sub-collections (<see cref="SubOptionValue"/>). A filter not in it counts every value it offers, but tags
    /// and collections are counted only when they're in it.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Values { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>
/// The counts of a <see cref="CountFacetsQuery"/>.
/// </summary>
/// <param name="Filters">The counts of each filter counted, by filter ID. When a filter's
/// <see cref="FacetCounts.LimitReached"/> is set, its counts are "at least", and a value not found is missing, as the
/// search may have cut it.</param>
public sealed record FacetCountResults(IReadOnlyDictionary<string, FacetCounts> Filters)
{
    /// <summary>
    /// Gets the answer without counts.
    /// </summary>
    public static FacetCountResults Empty { get; } = new(new Dictionary<string, FacetCounts>());
}

using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Search;

/// <summary>
/// One page of search results.
/// </summary>
/// <param name="Hits">The results of the page, in order.</param>
/// <param name="TotalCount">How many results the query has over all pages. Vector and hybrid results stop at
/// <see cref="SearchRankingOptions.CandidateLimit"/> per list.</param>
/// <param name="Terms">The words the text was split into, for highlighting; empty without text.</param>
/// <param name="VectorSearchSkipped">Whether the query had a vector that couldn't be used yet, because the vector
/// index is still loading or failed (<see cref="ISearchIndex.VectorState"/>). The results then come from the text
/// alone.</param>
public sealed record SearchResults(IReadOnlyList<SearchHit> Hits, int TotalCount, IReadOnlyList<string> Terms, bool VectorSearchSkipped)
{
    /// <summary>
    /// Gets the empty result.
    /// </summary>
    public static SearchResults Empty { get; } = new([], 0, [], false);

    /// <summary>
    /// Gets how many results fall below <see cref="SearchQuery.RelevanceCut"/>. They're left out of
    /// <see cref="Hits"/> and <see cref="TotalCount"/> unless <see cref="SearchQuery.IncludeLessRelevant"/> is set.
    /// </summary>
    public int LessRelevantCount { get; init; }

    /// <summary>
    /// Gets how many items the vector search skipped although they pass the filter, because they only have vectors of
    /// another model than the query's: they were analyzed with an older model and are Outdated (D051, E06-S07-T05).
    /// They can still be found by keyword.
    /// </summary>
    public int SkippedCount { get; init; }

    /// <summary>
    /// Gets how many of the items of a query from items (<see cref="SearchVector.FromItems"/>) have a vector of the
    /// model, so they made up the query; 0 for other queries.
    /// </summary>
    public int QueryItemsUsed { get; init; }

    /// <summary>
    /// Gets a value indicating whether a list of the ranking stopped at <see cref="SearchRankingOptions.CandidateLimit"/>
    /// and may have left results out. A full vector list whose last hit is below <see cref="SearchQuery.RelevanceCut"/>
    /// left out nothing that would show, so it doesn't count.
    /// </summary>
    public bool LimitReached { get; init; }
}

/// <summary>
/// One search result.
/// </summary>
/// <param name="ItemId">The item.</param>
/// <param name="Score">Relevance, higher is better: the RRF score in hybrid queries, the cosine similarity in vector
/// queries, the negated BM25 in keyword queries, and 0 when nothing ranks the items.</param>
/// <param name="KeywordRank">Rank in the keyword list, from 1, or <c>null</c> if the item isn't in it.</param>
/// <param name="Similarity">Cosine similarity of the item's best vector to the query vector, or <c>null</c>.</param>
/// <param name="MatchedFields">Which fields the text matched, for highlighting.</param>
public sealed record SearchHit(
    Id<MediaItem> ItemId,
    double Score,
    int? KeywordRank,
    float? Similarity,
    SearchFields MatchedFields)
{
    /// <summary>
    /// Gets whether only the vector search found the item, with a similarity below the query's
    /// <see cref="SearchQuery.RelevanceCut"/>.
    /// </summary>
    public bool IsLessRelevant { get; init; }

    /// <summary>
    /// Gets the timestamp of the item's keyframe most similar to the query vector (E09-S06-T03), or <c>null</c> when
    /// the vector search didn't find the item or it has no keyframe vectors.
    /// </summary>
    public TimeSpan? KeyframeTime { get; init; }
}

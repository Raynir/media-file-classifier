using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.UseCases.Search.Filters;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.History.GetRecentSearches;

/// <summary>
/// Gets the open library's recent searches, newest first, for the Recent section of the search popup (E09-S08-T02).
/// </summary>
public sealed record GetRecentSearchesQuery : IRequest<IReadOnlyList<RecentSearch>>;

/// <summary>
/// A recent search, ready to show and to run again.
/// </summary>
/// <param name="Id">The entry.</param>
/// <param name="Mode">What was searched for.</param>
/// <param name="Text">The search text; empty for a similar or image search.</param>
/// <param name="SourceName">The first similar item's name or the picture's file name; <see langword="null"/> for text.</param>
/// <param name="Filters">The filters it ran with.</param>
/// <param name="SimilarItemIds">The items of a similar search.</param>
/// <param name="ImageFile">The stored picture copy of an image search.</param>
/// <param name="MatchKey">The entry's match key.</param>
/// <param name="ExecutedAt">When it last ran.</param>
/// <param name="IsAvailable"><see langword="false"/> when a similar search's items or an image search's picture copy are gone.</param>
public sealed record RecentSearch(
    Id<SearchHistoryEntry> Id,
    SearchHistoryMode Mode,
    string Text,
    string? SourceName,
    FilterState Filters,
    IReadOnlyList<Id<MediaItem>> SimilarItemIds,
    string? ImageFile,
    string MatchKey,
    DateTimeOffset ExecutedAt,
    bool IsAvailable);

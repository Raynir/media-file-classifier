using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Search.Filters;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.History.GetRecentSearches;

/// <summary>
/// Handles <see cref="GetRecentSearchesQuery"/>. Whether a similar search's items and an image search's picture still
/// exist is decided here, once per load, so the popup can answer from memory (D778).
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="images">Finds the stored pictures.</param>
/// <param name="serializer">Reads the filters.</param>
/// <param name="customFields">The filters of custom fields, or <see langword="null"/> for none.</param>
public sealed class GetRecentSearchesQueryHandler(ILibrarySession session, ISearchImageStore images, FilterStateSerializer serializer, CustomFieldFilters? customFields = null)
    : IRequestHandler<GetRecentSearchesQuery, IReadOnlyList<RecentSearch>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<RecentSearch>> Handle(GetRecentSearchesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return [];
        }

        if (customFields is not null)
        {
            await customFields.EnsureLoadedAsync().ConfigureAwait(false);
        }

        var entries = await library.SearchHistory.GetRecentAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var similarIds = entries.SelectMany(entry => entry.SimilarItemIds).Distinct().ToList();
        HashSet<Id<MediaItem>> existing = similarIds.Count == 0
            ? []
            : [.. await library.Items.GetExistingIdsAsync(similarIds, cancellationToken).ConfigureAwait(false)];

        var result = new List<RecentSearch>(entries.Count);
        foreach (var entry in entries)
        {
            var available = entry.Mode switch
            {
                SearchHistoryMode.Similar => entry.SimilarItemIds.Any(existing.Contains),
                SearchHistoryMode.Image => entry.ImageFile is { } file && images.Find(library.Layout, file) is not null,
                _ => true,
            };
            result.Add(new RecentSearch(
                entry.Id,
                entry.Mode,
                entry.Text,
                entry.SourceName,
                serializer.Deserialize(entry.FiltersJson),
                entry.SimilarItemIds,
                entry.ImageFile,
                entry.MatchKey,
                entry.ExecutedAt,
                available));
        }

        return result;
    }
}

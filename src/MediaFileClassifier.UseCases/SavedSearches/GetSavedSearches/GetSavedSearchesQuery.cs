using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.SavedSearches.GetSavedSearches;

/// <summary>
/// Lists the saved searches of the open library, A–Z ignoring case in the UI culture (E09-S09, D781).
/// </summary>
public sealed record GetSavedSearchesQuery : IRequest<IReadOnlyList<SavedSearchSummary>>;

/// <summary>
/// A saved search as the navigation panel lists it.
/// </summary>
/// <param name="Id">Its ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="Kind">The kind of search it runs.</param>
/// <param name="Detail">The picture's file name of an image search, or the first item's name of a "find similar" search.</param>
/// <param name="ItemId">The first item of a "find similar" search, for its thumbnail in the entry's tooltip, or <see langword="null"/>
/// for other kinds and when it is gone.</param>
/// <param name="ItemModifiedAt">When that item's file last changed, which names its thumbnail.</param>
public sealed record SavedSearchSummary(
    Id<SavedSearch> Id,
    string Name,
    SavedSearchKind Kind,
    string? Detail = null,
    Id<MediaItem>? ItemId = null,
    DateTimeOffset? ItemModifiedAt = null);

/// <summary>
/// Handles <see cref="GetSavedSearchesQuery"/>.
/// </summary>
/// <param name="session">The open library.</param>
public sealed class GetSavedSearchesQueryHandler(ILibrarySession session) : IRequestHandler<GetSavedSearchesQuery, IReadOnlyList<SavedSearchSummary>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<SavedSearchSummary>> Handle(GetSavedSearchesQuery request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return [];
        }

        var all = await library.SavedSearches.GetListingsAsync(cancellationToken).ConfigureAwait(false);

        // The first item of each "find similar" search, for its thumbnail (E09-S09-T03); one read for all of them.
        var firstIds = all.Where(saved => saved.Kind == SavedSearchKind.Similar && saved.SimilarItemIds.Count > 0)
            .Select(saved => saved.SimilarItemIds[0]).Distinct().ToList();
        var firstItems = firstIds.Count == 0
            ? new Dictionary<Id<MediaItem>, MediaItemSummary>()
            : (await library.Items.GetSummariesByIdsAsync(firstIds, cancellationToken).ConfigureAwait(false)).ToDictionary(item => item.Id);
        var comparer = StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true);
        return
        [
            .. all.Select(saved => Summarize(saved, firstItems)).OrderBy(summary => summary.Name, comparer).ThenBy(summary => summary.Id.Value),
        ];
    }

    private static SavedSearchSummary Summarize(SavedSearchListing saved, Dictionary<Id<MediaItem>, MediaItemSummary> firstItems)
    {
        // As SavedSearchQuery.FromStored reads it: an image search without its picture, or a "find similar" without
        // items, is a text search.
        var kind = saved.Kind switch
        {
            SavedSearchKind.Similar when saved.SimilarItemIds.Count > 0 => SavedSearchKind.Similar,
            SavedSearchKind.Image when saved.HasImage && !string.IsNullOrWhiteSpace(saved.ImageName) => SavedSearchKind.Image,
            _ => SavedSearchKind.Text,
        };
        var detail = kind switch
        {
            SavedSearchKind.Image => saved.ImageName,
            SavedSearchKind.Similar => string.IsNullOrWhiteSpace(saved.SimilarName) ? "?" : saved.SimilarName,
            _ => null,
        };
        var first = kind == SavedSearchKind.Similar && firstItems.TryGetValue(saved.SimilarItemIds[0], out var item) ? item : null;
        return new SavedSearchSummary(saved.Id, saved.Name, kind, detail, first?.Id, first?.FileModifiedAt);
    }
}

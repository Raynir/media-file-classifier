using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediatR;

namespace MediaFileClassifier.UseCases.SavedSearches.CountSavedSearch;

/// <summary>
/// Counts the items a saved text search finds now, for its live count in the navigation panel (E09-S09-T03): the figure
/// the results' notice bar shows when it is opened, over the whole library (DNEW-3).
/// </summary>
/// <param name="Id">The saved search.</param>
public sealed record CountSavedSearchQuery(Id<SavedSearch> Id) : IRequest<int?>;

/// <summary>
/// Handles <see cref="CountSavedSearchQuery"/>: runs the same search as opening it, for one result and without the matched
/// fields, and reads the total. Image and "find similar" searches rank the whole library with no cut (D277, D279), so they
/// have no count.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="converter">Turns the stored search into a search.</param>
/// <param name="sender">Runs the search.</param>
public sealed class CountSavedSearchQueryHandler(ILibrarySession session, SavedSearchConverter converter, ISender sender)
    : IRequestHandler<CountSavedSearchQuery, int?>
{
    /// <inheritdoc />
    public async Task<int?> Handle(CountSavedSearchQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library
            || await library.SavedSearches.GetAsync(request.Id, cancellationToken).ConfigureAwait(false) is not { Query.Kind: SavedSearchKind.Text } saved
            || await converter.ToDefinitionAsync(saved.Query, cancellationToken).ConfigureAwait(false) is not { } search)
        {
            return null;
        }

        var results = await sender.Send(
            new SearchMediaQuery
            {
                Text = search.Text,
                Filters = search.Filters,
                Sort = search.Sort.Mode,
                ReverseSort = search.Sort.ReverseSort,
                SortFieldId = search.Sort.FieldId,
                Limit = 1,
                IncludeMatchedFields = false,
            },
            cancellationToken).ConfigureAwait(false);
        return results.TotalCount;
    }
}

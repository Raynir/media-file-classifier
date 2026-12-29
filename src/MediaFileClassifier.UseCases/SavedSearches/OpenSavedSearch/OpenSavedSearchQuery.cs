using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;

namespace MediaFileClassifier.UseCases.SavedSearches.OpenSavedSearch;

/// <summary>
/// Reads the search a saved search runs, to put it back in the search bar and run it again (E09-S09, D784).
/// </summary>
/// <param name="Id">The saved search.</param>
public sealed record OpenSavedSearchQuery(Id<SavedSearch> Id) : IRequest<OpenedSavedSearch?>;

/// <summary>
/// A saved search to run.
/// </summary>
/// <param name="Name">Its name, for the results header.</param>
/// <param name="Search">The search, or <see langword="null"/> when it can't run: its "find similar" items are all gone.</param>
/// <param name="IsFieldGone">Whether a filter is left out, since its custom field or choice was deleted or the field got another type.</param>
public sealed record OpenedSavedSearch(string Name, SearchDefinition? Search, bool IsFieldGone = false)
{
    /// <summary>
    /// Gets the search as it is stored, with the filters left out of <see cref="Search"/>.
    /// </summary>
    public SavedSearchQuery? Stored { get; init; }
}

/// <summary>
/// Handles <see cref="OpenSavedSearchQuery"/>.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="converter">Turns the stored search into a search.</param>
public sealed class OpenSavedSearchQueryHandler(ILibrarySession session, SavedSearchConverter converter)
    : IRequestHandler<OpenSavedSearchQuery, OpenedSavedSearch?>
{
    /// <inheritdoc />
    public async Task<OpenedSavedSearch?> Handle(OpenSavedSearchQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library
            || await library.SavedSearches.GetAsync(request.Id, cancellationToken).ConfigureAwait(false) is not { } saved)
        {
            return null;
        }

        return new OpenedSavedSearch(
            saved.Name,
            await converter.ToDefinitionAsync(saved.Query, cancellationToken).ConfigureAwait(false),
            await converter.IsFieldGoneAsync(saved.Query).ConfigureAwait(false)) { Stored = saved.Query };
    }
}

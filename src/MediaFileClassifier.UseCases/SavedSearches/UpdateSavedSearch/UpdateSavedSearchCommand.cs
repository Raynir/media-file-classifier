using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.SavedSearches.SaveSearch;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;

namespace MediaFileClassifier.UseCases.SavedSearches.UpdateSavedSearch;

/// <summary>
/// Replaces the search a saved search runs with another one, keeping its name (E09-S09-T02, D784). Undo sends it again
/// with the search it had before.
/// </summary>
/// <param name="Id">The saved search.</param>
/// <param name="Search">The search it runs from now on.</param>
public sealed record UpdateSavedSearchCommand(Id<SavedSearch> Id, SearchDefinition Search) : IRequest<SaveSearchOutcome>
{
    /// <summary>
    /// Gets the stored search an undo puts back as it was, or <see langword="null"/> to store <see cref="Search"/>. It
    /// keeps the filters of deleted custom fields, which work again when the field comes back.
    /// </summary>
    public SavedSearchQuery? Stored { get; init; }
}

/// <summary>
/// Handles <see cref="UpdateSavedSearchCommand"/>.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="converter">Turns the search into what is stored.</param>
/// <param name="clock">The clock.</param>
public sealed class UpdateSavedSearchCommandHandler(ILibrarySession session, SavedSearchConverter converter, TimeProvider clock)
    : IRequestHandler<UpdateSavedSearchCommand, SaveSearchOutcome>
{
    /// <inheritdoc />
    public async Task<SaveSearchOutcome> Handle(UpdateSavedSearchCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return SaveSearchOutcome.NotFound;
        }

        if (request.Stored is null && !request.Search.HasContent)
        {
            return SaveSearchOutcome.NothingToSave;
        }

        if ((request.Stored ?? await converter.ToQueryAsync(request.Search, cancellationToken).ConfigureAwait(false)) is not { } query)
        {
            return SaveSearchOutcome.ImageUnavailable;
        }

        return await library.SavedSearches.UpdateAsync(request.Id, query, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false)
            ? SaveSearchOutcome.Saved
            : SaveSearchOutcome.NotFound;
    }
}

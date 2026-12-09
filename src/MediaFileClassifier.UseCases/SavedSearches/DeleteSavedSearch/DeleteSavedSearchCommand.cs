using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.SavedSearches.DeleteSavedSearch;

/// <summary>
/// Deletes a saved search; only the saved search goes, never media, tags or collections (E09-S09-T02, D785).
/// </summary>
/// <param name="Id">The saved search.</param>
public sealed record DeleteSavedSearchCommand(Id<SavedSearch> Id) : IRequest<bool>;

/// <summary>
/// Handles <see cref="DeleteSavedSearchCommand"/>.
/// </summary>
/// <param name="session">The open library.</param>
public sealed class DeleteSavedSearchCommandHandler(ILibrarySession session) : IRequestHandler<DeleteSavedSearchCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(DeleteSavedSearchCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return session.Current is { } library
            && await library.SavedSearches.DeleteAsync(request.Id, cancellationToken).ConfigureAwait(false);
    }
}

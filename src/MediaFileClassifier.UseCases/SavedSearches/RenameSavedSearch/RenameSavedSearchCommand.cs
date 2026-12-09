using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.SavedSearches.SaveSearch;
using MediatR;

namespace MediaFileClassifier.UseCases.SavedSearches.RenameSavedSearch;

/// <summary>
/// Renames a saved search (E09-S09-T02, D785). The name rule is the one of saving: trimmed, 1 to 100 characters, unique
/// ignoring case; changing only the case of its own name is allowed.
/// </summary>
/// <param name="Id">The saved search.</param>
/// <param name="Name">The new name.</param>
public sealed record RenameSavedSearchCommand(Id<SavedSearch> Id, string Name) : IRequest<SaveSearchOutcome>;

/// <summary>
/// Handles <see cref="RenameSavedSearchCommand"/>.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="clock">The clock.</param>
public sealed class RenameSavedSearchCommandHandler(ILibrarySession session, TimeProvider clock)
    : IRequestHandler<RenameSavedSearchCommand, SaveSearchOutcome>
{
    /// <inheritdoc />
    public async Task<SaveSearchOutcome> Handle(RenameSavedSearchCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return SaveSearchOutcome.NotFound;
        }

        if (!SavedSearch.IsValidName(request.Name))
        {
            return SaveSearchOutcome.InvalidName;
        }

        return await library.SavedSearches.RenameAsync(request.Id, request.Name.Trim(), clock.GetUtcNow(), cancellationToken).ConfigureAwait(false) switch
        {
            SavedSearchWriteOutcome.Done => SaveSearchOutcome.Saved,
            SavedSearchWriteOutcome.NameTaken => SaveSearchOutcome.NameTaken,
            _ => SaveSearchOutcome.NotFound,
        };
    }
}

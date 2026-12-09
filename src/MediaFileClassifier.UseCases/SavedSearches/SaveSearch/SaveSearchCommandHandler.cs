using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.SavedSearches.SaveSearch;

/// <summary>
/// Handles <see cref="SaveSearchCommand"/>.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="converter">Turns the search into what is stored.</param>
/// <param name="clock">The clock.</param>
public sealed class SaveSearchCommandHandler(ILibrarySession session, SavedSearchConverter converter, TimeProvider clock)
    : IRequestHandler<SaveSearchCommand, SaveSearchResult>
{
    /// <inheritdoc />
    public async Task<SaveSearchResult> Handle(SaveSearchCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return new SaveSearchResult(SaveSearchOutcome.NotFound);
        }

        if (!SavedSearch.IsValidName(request.Name))
        {
            return new SaveSearchResult(SaveSearchOutcome.InvalidName);
        }

        if (!request.Search.HasContent)
        {
            return new SaveSearchResult(SaveSearchOutcome.NothingToSave);
        }

        if (await converter.ToQueryAsync(request.Search, cancellationToken).ConfigureAwait(false) is not { } query)
        {
            return new SaveSearchResult(SaveSearchOutcome.ImageUnavailable);
        }

        var search = SavedSearch.Create(request.Name, query, clock.GetUtcNow());
        return await library.SavedSearches.AddAsync(search, cancellationToken).ConfigureAwait(false)
            ? new SaveSearchResult(SaveSearchOutcome.Saved, search.Id)
            : new SaveSearchResult(SaveSearchOutcome.NameTaken);
    }
}

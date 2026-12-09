using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.History.RemoveRecentSearch;

/// <summary>
/// Removes one entry from the open library's search history (E09-S08-T03, D779). Its picture copy goes with it unless
/// another entry uses it.
/// </summary>
/// <param name="Id">The entry.</param>
public sealed record RemoveRecentSearchCommand(Id<SearchHistoryEntry> Id) : IRequest<bool>;

/// <summary>
/// Handles <see cref="RemoveRecentSearchCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="images">Stores the pictures of image searches.</param>
/// <param name="recorder">Told to forget the last recorded search, so running it again is recorded.</param>
public sealed class RemoveRecentSearchCommandHandler(ILibrarySession session, ISearchImageStore images, SearchHistoryRecorder? recorder = null) : IRequestHandler<RemoveRecentSearchCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(RemoveRecentSearchCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return false;
        }

        await SearchImageGate.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var removed = await library.SearchHistory.RemoveAsync(request.Id, cancellationToken).ConfigureAwait(false);
            recorder?.Forget();
            await SearchImageGate.DeleteUnusedAsync(library, images).ConfigureAwait(false);
            return removed;
        }
        finally
        {
            SearchImageGate.Lock.Release();
        }
    }
}

using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.History.ClearRecentSearches;

/// <summary>
/// Clears the open library's search history, and the picture copies of its image searches (E09-S08-T03, D779).
/// </summary>
public sealed record ClearRecentSearchesCommand : IRequest<int>;

/// <summary>
/// Handles <see cref="ClearRecentSearchesCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="images">Stores the pictures of image searches.</param>
/// <param name="recorder">Told to forget the last recorded search, so running it again is recorded.</param>
public sealed class ClearRecentSearchesCommandHandler(ILibrarySession session, ISearchImageStore images, SearchHistoryRecorder? recorder = null) : IRequestHandler<ClearRecentSearchesCommand, int>
{
    /// <inheritdoc />
    public async Task<int> Handle(ClearRecentSearchesCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return 0;
        }

        await SearchImageGate.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var removed = await library.SearchHistory.ClearAsync(cancellationToken).ConfigureAwait(false);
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

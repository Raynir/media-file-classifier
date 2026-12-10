using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Search.Filters;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Search.History.RecordSearch;

/// <summary>
/// Handles <see cref="RecordSearchCommand"/> for the open library. An image search keeps a small copy of its picture
/// (the same picture reuses the copy it has); copies no entry uses any more are deleted after each write.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="images">Stores the pictures of image searches.</param>
/// <param name="clock">Gives the time of the search.</param>
/// <param name="logger">Logs a search that couldn't be recorded.</param>
public sealed partial class RecordSearchCommandHandler(
    ILibrarySession session,
    ISearchImageStore images,
    TimeProvider clock,
    ILogger<RecordSearchCommandHandler> logger) : IRequestHandler<RecordSearchCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(RecordSearchCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return false;
        }

        var search = request.Search;
        await SearchImageGate.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? imageFile = null;
            if (search.Image is { } image)
            {
                var previous = await library.SearchHistory.FindAsync(search.MatchKey, cancellationToken).ConfigureAwait(false);
                imageFile = previous?.ImageFile is { } file && images.Find(library.Layout, file) is not null
                    ? file
                    : await images.SaveAsync(library.Layout, image.Image.Data, cancellationToken).ConfigureAwait(false);
                if (imageFile is null)
                {
                    // Without its picture the search couldn't run again.
                    return false;
                }
            }

            var entry = new SearchHistoryEntry(
                Id<SearchHistoryEntry>.New(),
                search.Mode,
                search.Text,
                search.Filters.IsEmpty ? null : FilterStateSerializer.Serialize(search.Filters),
                search.Similar?.ItemIds ?? (IReadOnlyList<Id<MediaItem>>)[],
                search.Similar?.Name ?? search.Image?.Name,
                imageFile,
                search.MatchKey,
                clock.GetUtcNow());
            await library.SearchHistory.RecordAsync(entry, cancellationToken: cancellationToken).ConfigureAwait(false);
            await SearchImageGate.DeleteUnusedAsync(library, images).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
        {
            // The library closed meanwhile, or its database can't be written: the search itself isn't affected.
            LogRecordFailed(ex);
            return false;
        }
        finally
        {
            SearchImageGate.Lock.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't record the search in the history")]
    private partial void LogRecordFailed(Exception exception);
}

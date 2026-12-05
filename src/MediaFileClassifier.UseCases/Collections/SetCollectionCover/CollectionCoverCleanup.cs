using MediaFileClassifier.Infrastructure.Abstractions.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Collections.SetCollectionCover;

/// <summary>
/// Deletes the stored custom covers no collection uses any more (E11-S03-T03): after a collection with one is deleted,
/// and after a cover is reset or replaced by an item. A file that can't be deleted now is deleted by a later change.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="covers">The stored cover images, or <see langword="null"/> where there is no store (nothing to clean).</param>
/// <param name="logger">Logs a clean-up that failed.</param>
public sealed class CollectionCoverCleanup(ILibrarySession session, ICollectionCoverStore? covers = null, ILogger<CollectionCoverCleanup>? logger = null) : INotificationHandler<CollectionsChanged>
{
    /// <inheritdoc />
    public async Task Handle(CollectionsChanged notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (covers is null || !notification.Change.HasFlag(CollectionChange.Collections) || session.Current is not { } library)
        {
            return;
        }

        await CoverGate.Lock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            covers.DeleteUnused(library.Layout, await library.Collections.GetCoverFilesAsync(CancellationToken.None).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            // The change is committed and other handlers must still run; a later change cleans up.
            logger?.LogWarning(ex, "Couldn't clean up the collection covers");
        }
        finally
        {
            CoverGate.Lock.Release();
        }
    }
}

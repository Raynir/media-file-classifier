using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Viewer;

/// <summary>
/// Loads the viewer's neighbouring items ahead (E14-S08): the screen-sized picture of an image or animation, and only
/// the first keyframe of a video, so there's never a second player. It holds what it was last asked for and no more,
/// one load at a time. Use it on the UI thread.
/// </summary>
/// <param name="details">Reads an item.</param>
/// <param name="previews">Loads pictures.</param>
/// <param name="logger">Notes what couldn't be loaded ahead.</param>
internal sealed partial class ViewerPreloader(
    Func<Id<MediaItem>, CancellationToken, Task<ItemDetails?>> details, PreviewLoader previews, ILogger logger)
{
    private readonly Dictionary<Id<MediaItem>, Entry> entries = [];

    // Every load asked for so far: the next one waits for it.
    private Task queue = Task.CompletedTask;

    /// <summary>
    /// Gets the items held or being loaded, for tests.
    /// </summary>
    internal IReadOnlyCollection<Id<MediaItem>> Ids => entries.Keys;

    /// <summary>
    /// Gets a task for all the loads, for tests.
    /// </summary>
    internal Task Loading => Task.WhenAll(entries.Values.Select(entry => entry.Load));

    /// <summary>
    /// Drops everything but these items, cancelling their loads.
    /// </summary>
    /// <param name="wanted">The items still of use.</param>
    public void Keep(IReadOnlyCollection<Id<MediaItem>> wanted)
    {
        foreach (var id in entries.Keys.Where(id => !wanted.Contains(id)).ToList())
        {
            entries.Remove(id, out var entry);
            Drop(entry!);
        }
    }

    /// <summary>
    /// Holds these items, loading the new ones in this order.
    /// </summary>
    /// <param name="wanted">The items.</param>
    /// <param name="longestEdge">The size pictures are scaled to.</param>
    public void Load(IReadOnlyList<Id<MediaItem>> wanted, int longestEdge)
    {
        Keep(wanted);
        foreach (var id in wanted)
        {
            if (!entries.ContainsKey(id))
            {
                var entry = new Entry();
                entries.Add(id, entry);
                entry.Load = LoadAsync(id, entry, longestEdge, queue);
                queue = Task.WhenAll(queue, entry.Load);
            }
        }
    }

    /// <summary>
    /// Hands over an item's picture, loaded or on its way; the caller then owns it.
    /// </summary>
    /// <param name="item">The item, as it is now.</param>
    /// <param name="cancellationToken">Cancels a load still on its way.</param>
    /// <returns>The load, or <see langword="null"/> if it hasn't started.</returns>
    public Task<PreviewImage?>? Take(ItemDetails item, CancellationToken cancellationToken)
    {
        if (!entries.Remove(item.Id, out var entry))
        {
            return null;
        }

        // Still waiting for its turn, or the file changed since: the caller loads it itself.
        if (entry.ModifiedAt != item.FileModifiedAt)
        {
            Drop(entry);
            return null;
        }

        cancellationToken.Register(entry.Cancel.Cancel);
        return entry.Load;
    }

    /// <summary>
    /// Disposes a picture that was taken and then not shown.
    /// </summary>
    /// <param name="load">What <see cref="Take"/> handed over.</param>
    public static void Discard(Task<PreviewImage?> load) => _ = DisposeLoadedAsync(load);

    /// <summary>
    /// Drops everything.
    /// </summary>
    public void Clear() => Keep([]);

    private static void Drop(Entry entry)
    {
        entry.Cancel.Cancel();
        _ = DisposeLoadedAsync(entry.Load);
    }

    private static async Task DisposeLoadedAsync(Task<PreviewImage?> load) => (await load)?.Dispose();

    // Never faults: what can't be loaded ahead is loaded, and reported, when it's shown.
    private async Task<PreviewImage?> LoadAsync(Id<MediaItem> id, Entry entry, int longestEdge, Task before)
    {
        var token = entry.Cancel.Token;
        try
        {
            await before.WaitAsync(token);
            if (await details(id, token) is not { } item)
            {
                return null;
            }

            if (item.MediaType == MediaType.Video)
            {
                // Into the thumbnail cache.
                (await previews.LoadThumbnailAsync(item, token))?.Dispose();
                return null;
            }

            if (!PreviewLoader.CanShowOriginal(item))
            {
                return null;
            }

            entry.ModifiedAt = item.FileModifiedAt;
            var picture = await previews.LoadOriginalAsync(item, longestEdge, token);
            if (!token.IsCancellationRequested)
            {
                return picture;
            }

            picture.Dispose();
            return null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogAheadFailed(logger, ex);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Couldn't load a neighbouring item ahead")]
    private static partial void LogAheadFailed(ILogger logger, Exception exception);

    private sealed class Entry
    {
        // Not disposed: without timers or linked sources there's nothing to free.
        public CancellationTokenSource Cancel { get; } = new();

        public Task<PreviewImage?> Load { get; set; } = Task.FromResult<PreviewImage?>(null);

        public DateTimeOffset? ModifiedAt { get; set; }
    }
}

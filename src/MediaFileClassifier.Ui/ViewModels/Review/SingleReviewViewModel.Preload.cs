using Avalonia;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Review.GetReviewQueuePage;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// Preloading (E08-S02-T04): the details and the large thumbnail of the next three items are read while the user looks
/// at the current one, and the previous one stays cached, so a step shows at once. The screen-sized image is decoded for
/// the shown item only.
/// </summary>
public sealed partial class SingleReviewViewModel
{
    private readonly Dictionary<Id<MediaItem>, Slot> slots = [];
    private PreviewImage? original;
    private CancellationTokenSource? originalLoading;

    /// <summary>
    /// Gets the number of items whose details and thumbnail are held ready.
    /// </summary>
    internal int PreparedCount => slots.Count;

    /// <summary>
    /// Gets the IDs of the held items, for tests.
    /// </summary>
    internal IReadOnlyCollection<Id<MediaItem>> PreparedIds => [.. slots.Keys];

    // Keeps the previous, the shown and the next items; prepares what is missing and lets go of the rest.
    private void PrepareWindow()
    {
        var keep = new List<Id<MediaItem>>();
        if (cursor > 0 && cursor - 1 < history.Count)
        {
            keep.Add(history[cursor - 1].Position.ItemId);
        }

        if (cursor >= 0 && cursor < history.Count)
        {
            keep.Add(history[cursor].Position.ItemId);
        }

        keep.AddRange(history.Skip(cursor + 1).Select(entry => entry.Position.ItemId).Concat(ahead.Select(position => position.ItemId)).Take(PreparedAhead));
        foreach (var gone in slots.Keys.Where(id => !keep.Contains(id)).ToList())
        {
            DropSlot(gone);
        }

        foreach (var id in keep)
        {
            Prepare(id);
        }
    }

    private Slot Prepare(Id<MediaItem> id)
    {
        if (slots.TryGetValue(id, out var existing))
        {
            return existing;
        }

        var cancellation = new CancellationTokenSource();
        var details = sender.Send(new GetItemDetailsQuery(id), cancellation.Token);
        var slot = new Slot(cancellation, details, LoadThumbnailAsync(details, cancellation.Token));
        slots[id] = slot;
        return slot;
    }

    // The item's details are read again, e.g. after a review action changed its state; the thumbnail stays.
    private void RefreshDetails(Id<MediaItem> id)
    {
        if (slots.TryGetValue(id, out var slot))
        {
            slot.Details = sender.Send(new GetItemDetailsQuery(id), slot.Cancellation.Token);
        }
    }

    private void DropSlot(Id<MediaItem> id)
    {
        if (slots.Remove(id, out var slot))
        {
            slot.Cancellation.Cancel();
            _ = slot.ReleaseAsync();
        }
    }

    private void ClearPrepared()
    {
        foreach (var id in slots.Keys.ToList())
        {
            DropSlot(id);
        }

        originalLoading?.Cancel();
    }

    private async Task<PreviewImage?> LoadThumbnailAsync(Task<ItemDetails?> read, CancellationToken cancellationToken)
    {
        try
        {
            var details = await read.ConfigureAwait(false);
            return details is null ? null : await previews.LoadThumbnailAsync(details, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            LogThumbnailFailed(logger, ex);
            return null;
        }
    }

    // Reads the positions behind the last one walked to, so the next items are known and prepared.
    private async Task<bool> ReadAheadAsync()
    {
        if (history.Count == 0)
        {
            return true;
        }

        var tail = history[^1].Position;
        try
        {
            var page = await sender.Send(new GetReviewQueuePageQuery(scope, order, tail, PreparedAhead));
            if (!IsActive || history.Count == 0 || !ReferenceEquals(history[^1].Position, tail))
            {
                return true;
            }

            ahead = [.. page];
            if (cursor >= 0 && cursor < history.Count)
            {
                PrepareWindow();
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        catch (Exception ex)
        {
            LogLoadFailed(logger, ex);
            return false;
        }
    }

    // The thumbnail shows at once when it is ready; the screen-sized image replaces it when decoded.
    private async Task ShowPreviewAsync(ItemDetails details, Slot slot, int current)
    {
        originalLoading?.Cancel();
        var cancellation = originalLoading = new CancellationTokenSource();
        Video?.Show(details);
        Strip?.Show(details);
        SetImage(null, owned: false);
        IsPreviewLoading = true;
        try
        {
            var thumbnail = await slot.Thumbnail;
            if (current != generation)
            {
                return;
            }

            SetImage(thumbnail, owned: false);
            IsPreviewLoading = false;
            if (!PreviewLoader.CanShowOriginal(details))
            {
                return;
            }

            var decoded = await previews.LoadOriginalAsync(details, ScreenPixels, cancellation.Token);
            if (current != generation)
            {
                decoded.Dispose();
                return;
            }

            SetImage(decoded, owned: true);
        }
        catch (OperationCanceledException)
        {
            // Another item took over.
        }
        catch (Exception ex)
        {
            LogThumbnailFailed(logger, ex);
            if (current == generation)
            {
                IsPreviewLoading = false;
            }
        }
    }

    // A thumbnail belongs to its slot; a decoded image belongs to the view model and is released when replaced.
    private void SetImage(PreviewImage? image, bool owned)
    {
        var old = original;
        original = owned ? image : null;
        PreviewBitmap = image?.Bitmap;
        PreviewOrientation = image?.Orientation ?? ImageOrientation.Normal;
        if (image is not null)
        {
            var shown = TechnicalRows.ShownSize(Item?.Technical);
            if (shown is { } size)
            {
                PreviewImageSize = new Size(size.Width, size.Height);
            }
            else if (image.Kind != PreviewKind.Thumbnail)
            {
                var source = image.SourceSize;
                PreviewImageSize = image.Orientation >= ImageOrientation.Transpose ? new Size(source.Height, source.Width) : new Size(source.Width, source.Height);
            }
            else
            {
                PreviewImageSize = default;
            }
        }

        old?.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not prepare an item for review")]
    private static partial void LogThumbnailFailed(ILogger logger, Exception exception);

    private sealed class Slot(CancellationTokenSource cancellation, Task<ItemDetails?> details, Task<PreviewImage?> thumbnail)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;

        public Task<ItemDetails?> Details { get; set; } = details;

        public Task<PreviewImage?> Thumbnail { get; } = thumbnail;

        public async Task ReleaseAsync()
        {
            try
            {
                (await Thumbnail.ConfigureAwait(false))?.Dispose();
            }
            catch (Exception)
            {
                // The load failed or was cancelled: nothing to release.
            }
        }
    }
}

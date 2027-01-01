using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Ui.Browser.Previews;

/// <summary>
/// One kind of hover preview (E14-S09). Register more with <c>TryAddEnumerable</c>; the first that
/// <see cref="CanPreview"/> an item shows it.
/// </summary>
public interface IHoverPreviewSource
{
    /// <summary>
    /// Checks, without reading anything, whether this source may preview an item. Missing items are never asked about.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns><see langword="true"/> to try <see cref="LoadAsync"/> once the pointer has rested.</returns>
    bool CanPreview(MediaItemSummary item);

    /// <summary>
    /// Loads the preview. Called on the UI thread; it must not block it, and it resumes there.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="cancellationToken">Cancelled when the preview is no longer wanted.</param>
    /// <returns>The preview, which the caller owns, or <see langword="null"/> when the item doesn't move after all.</returns>
    Task<IHoverPreview?> LoadAsync(MediaItemSummary item, CancellationToken cancellationToken);
}

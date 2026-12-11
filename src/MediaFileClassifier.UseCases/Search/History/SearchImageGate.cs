using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;

namespace MediaFileClassifier.UseCases.Search.History;

/// <summary>
/// Lets one history change at a time touch the stored search pictures, so a clean-up never deletes a copy that was just
/// saved for an entry not written yet.
/// </summary>
internal static class SearchImageGate
{
    /// <summary>
    /// Gets the lock to hold while saving a picture, writing its entry and cleaning up.
    /// </summary>
    public static SemaphoreSlim Lock { get; } = new(1, 1);

    /// <summary>
    /// Deletes the stored pictures no entry uses. Call it holding <see cref="Lock"/>, after the history changed.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="images">The picture store.</param>
    /// <returns>A task that completes when the unused pictures are deleted.</returns>
    public static async Task DeleteUnusedAsync(IOpenLibrary library, ISearchImageStore images)
    {
        try
        {
            images.DeleteUnused(library.Layout, await library.SearchHistory.GetImageFilesAsync(CancellationToken.None).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The history is written; a later change removes what is left.
            _ = ex;
        }
    }
}

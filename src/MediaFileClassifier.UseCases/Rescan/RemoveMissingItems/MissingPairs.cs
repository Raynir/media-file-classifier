using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.Rescan.RemoveMissingItems;

/// <summary>
/// Counts the missing items as the user sees them (E03-S08-T06): a RAW and JPEG pair whose files are both missing is one.
/// A missing RAW file whose picture is still there counts, because its record is removed too.
/// </summary>
internal static class MissingPairs
{
    /// <summary>
    /// Counts missing items.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="missing">All missing items, hidden ones included.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of items.</returns>
    public static async Task<int> CountAsync(IOpenLibrary library, HashSet<Id<MediaItem>> missing, CancellationToken cancellationToken)
    {
        var mains = await library.Pairs.GetMainItemsAsync(missing, cancellationToken).ConfigureAwait(false);
        return missing.Count - mains.Values.Count(missing.Contains);
    }
}

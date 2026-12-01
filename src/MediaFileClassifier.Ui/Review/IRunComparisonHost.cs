using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Ui.Review;

/// <summary>
/// Shows the re-analysis comparison of an item (E08-S06-T01), e.g. from Details &gt; Overview's Compare AI runs.
/// </summary>
public interface IRunComparisonHost
{
    /// <summary>
    /// Shows the item's comparison; closing it brings back what was shown before.
    /// </summary>
    /// <param name="itemId">The item.</param>
    void ShowRunComparison(Id<MediaItem> itemId);
}

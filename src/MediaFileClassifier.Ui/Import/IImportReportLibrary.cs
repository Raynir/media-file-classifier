using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Ui.Import;

/// <summary>
/// What the Report page asks of the library view behind it (E07-S09 section 5).
/// </summary>
public interface IImportReportLibrary
{
    /// <summary>
    /// Selects a file, so the details panel and the preview show it while the report stays open. A search or filter
    /// that hides the file is cleared (DNEW-32).
    /// </summary>
    /// <param name="itemId">The library item.</param>
    /// <returns><see langword="false"/> when the item isn't in the library any more.</returns>
    Task<bool> OpenAsync(Id<MediaItem> itemId);

    /// <summary>
    /// Leaves the report and shows the file in the library view, selected.
    /// </summary>
    /// <param name="itemId">The library item.</param>
    /// <returns><see langword="false"/> when the item isn't in the library any more.</returns>
    Task<bool> ShowAsync(Id<MediaItem> itemId);

    /// <summary>
    /// Leaves the report and selects the files in the library view.
    /// </summary>
    /// <param name="itemIds">The library items.</param>
    /// <returns>How many of them were selected.</returns>
    Task<int> SelectAsync(IReadOnlyList<Id<MediaItem>> itemIds);

    /// <summary>
    /// Leaves the report.
    /// </summary>
    void Close();
}

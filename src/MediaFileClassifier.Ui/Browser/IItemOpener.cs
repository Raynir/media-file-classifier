using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Ui.Browser;

/// <summary>
/// Opens an item from the media browser (E14-S01): Enter shows it in the details panel (E14-S05), a double-click in the
/// full-screen viewer (E14-S08).
/// </summary>
public interface IItemOpener
{
    /// <summary>
    /// Opens an item.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns><see langword="true"/> if it opened.</returns>
    Task<bool> OpenAsync(Id<MediaItem> itemId);

    /// <summary>
    /// Shows an item in the full-screen viewer.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns><see langword="true"/> if it opened; <see langword="false"/> if the user stayed on unsaved edits or the
    /// item is gone.</returns>
    Task<bool> ViewAsync(Id<MediaItem> itemId);
}

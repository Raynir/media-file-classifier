using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.ViewModels.Viewer;

namespace MediaFileClassifier.Ui.Viewer;

/// <summary>
/// The two ways to open an item: in the details panel, or in the full-screen viewer (E14-S08).
/// </summary>
/// <param name="details">Shows the item in the panel.</param>
/// <param name="viewer">Gets the viewer, which is made when first used.</param>
public sealed class ItemOpener(DetailsPanelViewModel details, Func<ViewerViewModel> viewer) : IItemOpener
{
    /// <inheritdoc />
    public Task<bool> OpenAsync(Id<MediaItem> itemId) => details.OpenAsync(itemId);

    /// <inheritdoc />
    public Task<bool> ViewAsync(Id<MediaItem> itemId) => viewer().OpenAsync(itemId);
}

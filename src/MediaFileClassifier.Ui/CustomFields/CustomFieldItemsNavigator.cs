using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Search.Filters;

namespace MediaFileClassifier.Ui.CustomFields;

/// <summary>
/// Shows a temporary list of items in the media browser, with a chip that removes it.
/// </summary>
/// <param name="browser">Opens the media browser.</param>
public sealed class CustomFieldItemsNavigator(BrowserNavigator browser)
{
    /// <summary>
    /// Shows All media narrowed to the items.
    /// </summary>
    /// <param name="ids">The items.</param>
    /// <param name="label">What the chip says.</param>
    public void Show(IReadOnlyList<Id<MediaItem>> ids, string label) =>
        browser.Open(BrowseScope.All, FilterState.Empty.Set(ItemListValue.FilterId, new ItemListValue(ids, label)));
}

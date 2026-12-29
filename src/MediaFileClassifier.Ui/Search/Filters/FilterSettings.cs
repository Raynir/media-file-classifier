using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// What the Filters flyout remembers. It isn't offered on the Settings screen.
/// </summary>
public static class FilterSettings
{
    /// <summary>
    /// Gets the open groups' names, comma separated (D1193).
    /// </summary>
    public static readonly TextSetting OpenGroups = new(
        "browse.filterGroups",
        SettingScope.App,
        SettingCategories.Appearance,
        "Setting_FilterGroups",
        string.Join(',', FilterGroup.Media, FilterGroup.Dates, FilterGroup.Content));
}

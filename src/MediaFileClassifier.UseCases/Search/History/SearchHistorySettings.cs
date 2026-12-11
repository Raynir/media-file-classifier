using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.UseCases.Search.History;

/// <summary>
/// The settings of the search history (E09-S08-T03, D779, D780).
/// </summary>
public static class SearchHistorySettings
{
    /// <summary>
    /// Whether searches are remembered for the Recent section of the search popup. App-wide; the history itself is per
    /// library. It isn't registered with the generic settings editor: the Search page shows it with its own prompt for
    /// what to do with the existing history.
    /// </summary>
    public static readonly BooleanSetting RememberRecent = new(
        "search.rememberRecent", SettingScope.App, SettingCategories.Search, "Settings_Search_History", defaultValue: true)
    {
        HelpKey = "Settings_Search_HistoryHelp",
        Order = 100,
    };
}

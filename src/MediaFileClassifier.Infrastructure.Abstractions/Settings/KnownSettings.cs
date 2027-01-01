using MediaFileClassifier.Infrastructure.Abstractions.Playback;

namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>
/// Settings of features that have no project of their own yet. Other Stories define their settings next to their
/// feature, register them with <c>AddSetting</c>, and add their strings to the UI resources.
/// </summary>
public static class KnownSettings
{
    /// <summary>
    /// The longest name of a custom player.
    /// </summary>
    public const int MaxVideoPlayerNameLength = 40;

    /// <summary>
    /// Base URL of an OpenAI-compatible server such as LM Studio or Ollama; empty if none is configured (E06, E17-S02).
    /// </summary>
    public static readonly TextSetting OpenAiCompatibleEndpoint = new(
        "ai.openAiCompatibleEndpoint", SettingScope.App, SettingCategories.AiModels, "Setting_OpenAiCompatibleEndpoint", string.Empty)
    {
        HelpKey = "Setting_OpenAiCompatibleEndpoint_Help",
        PlaceholderKey = "Setting_OpenAiCompatibleEndpoint_Placeholder",
        Validator = TextSetting.EmptyOrHttpUrl,
    };

    /// <summary>
    /// Whether informational notifications show in the app (E15-S01, E17-S05). Errors and warnings always show.
    /// </summary>
    public static readonly BooleanSetting InformationalNotifications = new(
        "general.informationalNotifications", SettingScope.App, SettingCategories.General, "Setting_InformationalNotifications", defaultValue: true)
    {
        HelpKey = "Setting_InformationalNotifications_Help",
        Order = 120,
    };

    /// <summary>
    /// Whether the operating system shows notifications while the app isn't in front (E15-S03, D1353).
    /// </summary>
    public static readonly BooleanSetting WindowsNotifications = new(
        "general.windowsNotifications", SettingScope.App, SettingCategories.General, "Setting_WindowsNotifications", defaultValue: true)
    {
        HelpKey = "Setting_WindowsNotifications_Help",
        Order = 121,
    };

    /// <summary>
    /// The program "Open in player" opens a video in (D1376). It belongs to this computer, as do the three settings
    /// below it.
    /// </summary>
    public static readonly ChoiceSetting<VideoPlayerKind> VideoPlayer = new(
        "playback.player", SettingScope.App, SettingCategories.General, "Setting_VideoPlayer", VideoPlayerKind.Default)
    {
        HelpKey = "Setting_VideoPlayer_Help",
        Order = 130,
    };

    /// <summary>
    /// The chosen player's program, or empty until one is found or chosen.
    /// </summary>
    public static readonly TextSetting VideoPlayerPath = new(
        "playback.playerPath", SettingScope.App, SettingCategories.General, "Setting_VideoPlayerPath", string.Empty)
    {
        Order = 131,
    };

    /// <summary>
    /// What a custom player is called on the buttons.
    /// </summary>
    public static readonly TextSetting VideoPlayerName = new(
        "playback.customName", SettingScope.App, SettingCategories.General, "Setting_VideoPlayerName", string.Empty)
    {
        Order = 132,
        Validator = name => name.Length <= MaxVideoPlayerNameLength ? null : new SettingValidationError("SettingError_TooLong"),
    };

    /// <summary>
    /// A custom player's arguments, see <see cref="ExternalPlayerTemplate"/>.
    /// </summary>
    public static readonly TextSetting VideoPlayerArguments = new(
        "playback.customArguments", SettingScope.App, SettingCategories.General, "Setting_VideoPlayerArguments", string.Empty)
    {
        Order = 133,
        Validator = arguments => arguments.Length == 0
            || ExternalPlayerTemplate.Check(arguments).Problem == ExternalPlayerTemplateProblem.None
            ? null
            : new SettingValidationError("SettingError_PlayerArguments"),
    };

    /// <summary>
    /// What closing the main window does (D1339). It replaced "processing.confirmQuitWhileProcessing", which the
    /// settings file's migration reads.
    /// </summary>
    public static readonly ChoiceSetting<CloseWindowBehavior> CloseWindow = new(
        "general.closeWindow", SettingScope.App, SettingCategories.General, "Setting_CloseWindow", CloseWindowBehavior.Ask)
    {
        HelpKey = "Setting_CloseWindow_Help",
        Order = 111,
    };

    /// <summary>
    /// Whether the app quits by itself once nothing is left to do while its window is hidden (E05-S07-T03). It only
    /// applies with the values of <see cref="CloseWindow"/> that hide the window for work that remains.
    /// </summary>
    public static readonly BooleanSetting QuitWhenDone = new(
        "general.quitWhenDone", SettingScope.App, SettingCategories.General, "Setting_QuitWhenDone", defaultValue: false)
    {
        HelpKey = "Setting_QuitWhenDone_Help",
        Order = 112,
    };

    /// <summary>
    /// Whether new items are analysed automatically after import (spec 1.4). Mirrors
    /// <c>LibrarySettings.AnalyzeAutomatically</c>.
    /// </summary>
    public static readonly BooleanSetting AnalyzeAutomatically = new(
        "library.analyzeAutomatically", SettingScope.Library, SettingCategories.Library, "Setting_AnalyzeAutomatically", defaultValue: true)
    {
        HelpKey = "Setting_AnalyzeAutomatically_Help",
        Order = 100,
    };

    /// <summary>
    /// How many previous analysis runs are kept per item and analyser (D020). Mirrors
    /// <c>LibrarySettings.RetainedPreviousRuns</c>.
    /// </summary>
    public static readonly IntegerSetting RetainedPreviousRuns = new(
        "library.retainedPreviousRuns", SettingScope.Library, SettingCategories.Library, "Setting_RetainedPreviousRuns", defaultValue: 1, minimum: 0, maximum: 10)
    {
        HelpKey = "Setting_RetainedPreviousRuns_Help",
        Order = 200,
    };

    /// <summary>
    /// Whether opening a library runs a quick sync of its Online folders (E04-S03-T01): it picks up the changes made
    /// while the app was closed. Off for very large or slow drives. It's stored in the library.
    /// </summary>
    public static readonly BooleanSetting QuickSyncOnOpen = new(
        "monitoring.quickSyncOnOpen", SettingScope.Library, SettingCategories.Library, "Setting_QuickSyncOnOpen", defaultValue: true)
    {
        HelpKey = "Setting_QuickSyncOnOpen_Help",
        Order = 300,
    };

    /// <summary>
    /// Whether XMP sidecars are written next to the media files (E07-S10-T03), off by default (D017). It's stored in the
    /// library; a folder can differ.
    /// </summary>
    public static readonly BooleanSetting SidecarsEnabled = new(
        "sidecars.enabled", SettingScope.Library, SettingCategories.Library, "Setting_SidecarsEnabled", defaultValue: false)
    {
        HelpKey = "Setting_SidecarsEnabled_Help",
        Order = 310,
    };

    /// <summary>
    /// Whether new files take their title, description and keywords from an XMP sidecar next to them (E07-S10-T05). It's
    /// stored in the library and doesn't depend on <see cref="SidecarsEnabled"/>.
    /// </summary>
    public static readonly BooleanSetting ReadsSidecars = new(
        "sidecars.read", SettingScope.Library, SettingCategories.Library, "Setting_ReadsSidecars", defaultValue: true)
    {
        HelpKey = "Setting_ReadsSidecars_Help",
        Order = 305,
    };

    /// <summary>
    /// Whether the library's folders are monitored for changes (E04-S06-T01): turned off, no folder is watched, and the
    /// library only changes through rescans. It's stored in the library; each folder's own mode comes on top.
    /// </summary>
    public static readonly BooleanSetting MonitoringEnabled = new(
        "monitoring.enabled", SettingScope.Library, SettingCategories.Library, "Setting_MonitoringEnabled", defaultValue: true)
    {
        HelpKey = "Setting_MonitoringEnabled_Help",
        Order = 290,
    };

    /// <summary>
    /// The percentage below which an AI value's confidence is highlighted as low (E08-S05-T02). Mirrors
    /// <c>LibrarySettings.ConfidenceThreshold</c>, which holds it as a share from 0 to 1.
    /// </summary>
    public static readonly IntegerSetting ConfidenceThreshold = new(
        "review.confidenceThreshold", SettingScope.Library, SettingCategories.Library, "Setting_ConfidenceThreshold", defaultValue: 50, minimum: 0, maximum: 100)
    {
        HelpKey = "Setting_ConfidenceThreshold_Help",
        Order = 400,
    };

    /// <summary>
    /// The filters in force when the library was last used, as the search's filter-state JSON (D314). Mirrors
    /// <c>LibrarySettings.LastFilters</c>. It isn't registered, so the settings window doesn't list it.
    /// </summary>
    public static readonly TextSetting LastFilters = new(
        "search.lastFilters", SettingScope.Library, SettingCategories.Library, "Setting_LastFilters", defaultValue: string.Empty);

    /// <summary>
    /// The order by a custom field last used while searching (E07-S06). Mirrors <c>LibrarySettings.SearchFieldSort</c>. It
    /// isn't registered, so the settings window doesn't list it.
    /// </summary>
    public static readonly TextSetting SearchFieldSort = new(
        "search.fieldSort", SettingScope.Library, SettingCategories.Library, "Setting_SearchSort", defaultValue: string.Empty);

    /// <summary>
    /// The order by a custom field last used while browsing, like <see cref="SearchFieldSort"/>.
    /// </summary>
    public static readonly TextSetting BrowseFieldSort = new(
        "browse.fieldSort", SettingScope.Library, SettingCategories.Library, "Setting_BrowseSort", defaultValue: string.Empty);

    /// <summary>
    /// The collections expanded in the navigation panel's tree (E11-S04, D706), as IDs separated by commas. Mirrors
    /// <c>LibrarySettings.CollectionsExpanded</c>. It isn't registered, so the settings window doesn't list it.
    /// </summary>
    public static readonly TextSetting CollectionsExpanded = new(
        "collections.expanded", SettingScope.Library, SettingCategories.Library, "Setting_CollectionsExpanded", defaultValue: string.Empty);

    /// <summary>
    /// The order of the Tags page's list (E07-S05-T01). It isn't registered, so the settings window doesn't list it.
    /// </summary>
    public static readonly TextSetting TagsSort = new(
        "tags.sort", SettingScope.Library, SettingCategories.Library, "Setting_TagsSort", defaultValue: string.Empty);
}

namespace MediaFileClassifier.Ui.Guide;

/// <summary>A group of the topic list.</summary>
/// <param name="TitleKey">Resource key of the group's name in <c>Strings.resx</c>.</param>
/// <param name="Topics">The group's topics, in order.</param>
public sealed record GuideGroup(string TitleKey, IReadOnlyList<GuideTopicInfo> Topics);

/// <summary>A topic's place in the guide. Its texts are in <c>Guide.resx</c>.</summary>
/// <param name="Id">Stable ID, used by links and resource keys.</param>
/// <param name="Related">IDs of two to four related topics.</param>
public sealed record GuideTopicInfo(string Id, params string[] Related);

/// <summary>
/// The guide's 32 topics in 7 groups (D1504). A topic shows once <c>Guide.resx</c> has its English texts.
/// </summary>
public static class GuideCatalog
{
    /// <summary>The topic the guide opens on the first time (D1518).</summary>
    public const string FirstTopic = "what-the-app-does";

    /// <summary>Gets the groups, in order. The first one is open from the start.</summary>
    public static IReadOnlyList<GuideGroup> Groups { get; } =
    [
        new("Guide_Group_GettingStarted",
        [
            new(FirstTopic, "set-up", "window-tour"),
            new("set-up", "add-files", "ai-models"),
            new("window-tour", "browse", "shortcuts"),
        ]),
        new("Guide_Group_Files",
        [
            new("add-files", "keep-up-to-date", "missing-items", "find-similar", "libraries"),
            new("keep-up-to-date", "add-files", "missing-items"),
            new("missing-items", "keep-up-to-date", "add-files", "problems"),
            new("libraries", "backups", "add-files"),
            new("backups", "libraries", "export-import"),
        ]),
        new("Guide_Group_Find",
        [
            new("search", "search-operators", "filters", "find-similar"),
            new("search-operators", "search", "filters"),
            new("find-similar", "search", "duplicates"),
            new("filters", "search", "saved-searches"),
            new("saved-searches", "search", "filters"),
        ]),
        new("Guide_Group_Media",
        [
            new("browse", "viewer", "filters"),
            new("viewer", "browse", "videos"),
            new("videos", "viewer", "transcripts"),
            new("transcripts", "videos", "search"),
        ]),
        new("Guide_Group_Ai",
        [
            new("ai-results", "review", "background-work", "ai-models"),
            new("review", "ai-results", "edit-details"),
            new("background-work", "ai-models", "dashboard"),
            new("ai-models", "background-work", "set-up"),
        ]),
        new("Guide_Group_Organize",
        [
            new("edit-details", "tags", "custom-fields"),
            new("tags", "edit-details", "filters"),
            new("collections", "tags", "saved-searches"),
            new("custom-fields", "edit-details", "filters"),
            new("duplicates", "find-similar", "missing-items"),
            new("export-import", "backups", "edit-details"),
        ]),
        new("Guide_Group_App",
        [
            new("dashboard", "background-work", "problems"),
            new("shortcuts", "window-tour", "settings"),
            new("settings", "shortcuts", "updates"),
            new("updates", "settings", "backups"),
            new("problems", "search", "missing-items", "background-work"),
        ]),
    ];

    /// <summary>Gets every topic, in the list's order.</summary>
    public static IReadOnlyList<GuideTopicInfo> Topics { get; } = [.. Groups.SelectMany(group => group.Topics)];

    /// <summary>
    /// Gets the names of the pictures that topics may show, as <c>topic/name</c>. A topic's markup names only the part
    /// after the slash.
    /// </summary>
    public static IReadOnlySet<string> Pictures { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "add-files/main",
        "add-files/drop",
        "add-files/folders",
    };

    /// <summary>Finds a topic.</summary>
    /// <param name="id">The topic's ID.</param>
    /// <returns>The topic, or <see langword="null"/>.</returns>
    public static GuideTopicInfo? Find(string? id) => Topics.FirstOrDefault(topic => topic.Id == id);
}

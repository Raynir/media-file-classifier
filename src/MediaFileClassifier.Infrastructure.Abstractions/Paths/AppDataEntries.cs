namespace MediaFileClassifier.Infrastructure.Abstractions.Paths;

/// <summary>
/// The files and folders the app creates in its data folder (<see cref="IAppPaths.DataDirectory"/>), the one list of
/// them (MFC-865, D832). "Remove app data" deletes exactly these and measures their size; anything else the user put
/// in the folder stays. A new file or folder the app writes there must be added here.
/// </summary>
public static class AppDataEntries
{
    /// <summary>The settings file.</summary>
    public const string SettingsFileName = "settings.json";

    /// <summary>The folder with the rolling log files.</summary>
    public const string LogsFolderName = "logs";

    /// <summary>The folder for data the app can rebuild, such as thumbnails.</summary>
    public const string CacheFolderName = "cache";

    /// <summary>The folder with the downloaded AI models.</summary>
    public const string ModelsFolderName = "models";

    /// <summary>The latest benchmark report.</summary>
    public const string BenchmarkFileName = "benchmark.json";

    /// <summary>The folder with the markers of the running app windows, for unclean-exit detection (D851).</summary>
    public const string RunMarkersFolderName = "running";

    /// <summary>The folder with the notification history (D1346).</summary>
    public const string NotificationsFolderName = "notifications";

    /// <summary>
    /// The folder where the user puts FFmpeg so that updates don't touch it (MFC-1166). It is the user's, not the app's:
    /// it isn't in <see cref="All"/>, so "Remove app data" keeps it.
    /// </summary>
    public const string FfmpegFolderName = "ffmpeg";

    /// <summary>
    /// Gets every entry the app creates in the data folder, by name, with whether it is a folder; also the temporary
    /// and backup copies written next to the files.
    /// </summary>
    public static IReadOnlyList<AppDataEntry> All { get; } =
    [
        new(SettingsFileName, IsFolder: false),
        new(SettingsFileName + ".tmp", IsFolder: false),
        new(SettingsFileName + ".corrupt", IsFolder: false),
        new(BenchmarkFileName, IsFolder: false),
        new(BenchmarkFileName + ".tmp", IsFolder: false),
        new(LogsFolderName, IsFolder: true),
        new(CacheFolderName, IsFolder: true),
        new(ModelsFolderName, IsFolder: true),
        new(RunMarkersFolderName, IsFolder: true),
        new(NotificationsFolderName, IsFolder: true),
    ];
}

/// <summary>
/// A file or folder the app creates in its data folder.
/// </summary>
/// <param name="Name">Its name in the data folder.</param>
/// <param name="IsFolder">Whether it is a folder.</param>
public sealed record AppDataEntry(string Name, bool IsFolder);

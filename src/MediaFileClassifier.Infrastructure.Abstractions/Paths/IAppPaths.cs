namespace MediaFileClassifier.Infrastructure.Abstractions.Paths;

/// <summary>
/// Per-user locations the app writes to (D061). <see cref="Platform.IPlatformServices"/> exposes them to the other layers.
/// </summary>
public interface IAppPaths
{
    /// <summary>
    /// Root of the app's per-user data.
    /// </summary>
    string DataDirectory { get; }

    /// <summary>
    /// Folder for data the app can rebuild, such as thumbnails. Safe to delete.
    /// </summary>
    string CacheDirectory { get; }

    /// <summary>
    /// Folder with the rolling log files.
    /// </summary>
    string LogsDirectory { get; }

    /// <summary>
    /// Full path of the app settings file.
    /// </summary>
    string SettingsFile { get; }

    /// <summary>
    /// Gets the folder with the downloaded AI models.
    /// </summary>
    string ModelsDirectory => Path.Combine(DataDirectory, AppDataEntries.ModelsFolderName);

    /// <summary>
    /// Gets the folder where the user can put FFmpeg, which an app update doesn't replace (MFC-1166). The app never
    /// creates its contents and "Remove app data" keeps them.
    /// </summary>
    string FfmpegDirectory => Path.Combine(DataDirectory, AppDataEntries.FfmpegFolderName);

    /// <summary>
    /// Gets the full path of the latest benchmark report.
    /// </summary>
    string BenchmarkFile => Path.Combine(DataDirectory, AppDataEntries.BenchmarkFileName);
}

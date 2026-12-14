using MediaFileClassifier.Infrastructure.Abstractions.Paths;

namespace MediaFileClassifier.Infrastructure.Paths;

/// <summary>
/// App paths under the local application data folder, e.g. <c>%LOCALAPPDATA%\MediaFileClassifier</c> (D061).
/// </summary>
public sealed class AppPaths : IAppPaths
{
    /// <summary>
    /// Name of the app's folder inside the local application data folder.
    /// </summary>
    public const string AppFolderName = "MediaFileClassifier";

    /// <summary>
    /// Initializes a new instance of the <see cref="AppPaths"/> class in the current user's local application data folder.
    /// </summary>
    public AppPaths()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            AppFolderName))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AppPaths"/> class with an explicit data directory.
    /// </summary>
    /// <param name="dataDirectory">Root of the app's data.</param>
    public AppPaths(string dataDirectory)
    {
        DataDirectory = dataDirectory;
        CacheDirectory = Path.Combine(dataDirectory, AppDataEntries.CacheFolderName);
        LogsDirectory = Path.Combine(dataDirectory, AppDataEntries.LogsFolderName);
        SettingsFile = Path.Combine(dataDirectory, AppDataEntries.SettingsFileName);
        ModelsDirectory = Path.Combine(dataDirectory, AppDataEntries.ModelsFolderName);
        BenchmarkFile = Path.Combine(dataDirectory, AppDataEntries.BenchmarkFileName);
    }

    /// <inheritdoc />
    public string DataDirectory { get; }

    /// <inheritdoc />
    public string CacheDirectory { get; }

    /// <inheritdoc />
    public string LogsDirectory { get; }

    /// <inheritdoc />
    public string SettingsFile { get; }

    /// <inheritdoc />
    public string ModelsDirectory { get; }

    /// <inheritdoc />
    public string BenchmarkFile { get; }
}

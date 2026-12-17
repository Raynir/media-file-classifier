namespace MediaFileClassifier.Infrastructure.Media.Metadata;

/// <summary>
/// Finds the folders of the <c>ffprobe</c> and <c>ffmpeg</c> executables, in the same places as the FFmpeg startup probe: an
/// <c>ffmpeg</c> folder next to the app (or its <c>bin</c> subfolder), then <c>PATH</c>, then the app-data <c>ffmpeg</c> folder (D068, MFC-1166).
/// </summary>
/// <param name="searchDirectories">Folders to look in, in order.</param>
public sealed class FfprobeLocator(IReadOnlyList<string> searchDirectories)
{
    /// <summary>
    /// Gets the default search order: the <c>ffmpeg</c> folder next to the app, its <c>bin</c> subfolder (where FFmpeg downloads unpack), then every folder on <c>PATH</c>, then the <c>ffmpeg</c> folder in the app data (and its <c>bin</c>), which updates don't replace (MFC-1166).
    /// </summary>
    /// <param name="appDataFfmpegDirectory">The app-data <c>ffmpeg</c> folder, or <see langword="null"/> to leave it out.</param>
    /// <returns>The folders to search.</returns>
    public static IReadOnlyList<string> GetDefaultSearchDirectories(string? appDataFfmpegDirectory = null)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return
        [
            Path.Combine(AppContext.BaseDirectory, "ffmpeg"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin"),
            .. path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(directory => directory.Trim('"')),
            .. appDataFfmpegDirectory is null ? Array.Empty<string>() : new[] { appDataFfmpegDirectory, Path.Combine(appDataFfmpegDirectory, "bin") },
        ];
    }

    /// <summary>
    /// Finds the folder that holds <c>ffprobe</c>.
    /// </summary>
    /// <returns>The folder, or <see langword="null"/> when <c>ffprobe</c> isn't installed.</returns>
    public string? FindFolder() => FindFolder("ffprobe");

    /// <summary>
    /// Finds the folder that holds <c>ffmpeg</c>, for reading video frames.
    /// </summary>
    /// <returns>The folder, or <see langword="null"/> when <c>ffmpeg</c> isn't installed.</returns>
    public string? FindFfmpegFolder() => FindFolder("ffmpeg");

    private string? FindFolder(string executable)
    {
        var fileName = OperatingSystem.IsWindows() ? executable + ".exe" : executable;
        return searchDirectories.FirstOrDefault(directory => File.Exists(Path.Combine(directory, fileName)));
    }
}

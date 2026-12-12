using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Libraries;

namespace MediaFileClassifier.Infrastructure.Paths;

/// <summary>
/// Measures the app data the app created (<see cref="AppDataEntries.All"/>, what "Remove app data" deletes) by summing
/// their files' sizes on a thread-pool thread (MFC-865). Other files in the folder don't count. Files that vanish or
/// can't be read during the walk are skipped, and links are not followed.
/// </summary>
/// <param name="paths">Per-user app folders.</param>
public sealed class AppDataUsageMeter(IAppPaths paths) : IAppDataUsage
{
    /// <inheritdoc />
    public Task<long> MeasureAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => AppDataEntries.All.Sum(entry => EntrySize(Path.Combine(paths.DataDirectory, entry.Name), entry.IsFolder)), cancellationToken);

    private static long EntrySize(string path, bool isFolder)
    {
        if (isFolder)
        {
            return LibraryDiskUsageMeter.FolderSize(path);
        }

        try
        {
            var file = new FileInfo(path);
            return file.Exists ? file.Length : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}

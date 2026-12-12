using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Libraries;

namespace MediaFileClassifier.Infrastructure.Paths;

/// <summary>
/// Measures the app data folder by summing its files' sizes on a thread-pool thread (MFC-865). Files that vanish or
/// can't be read during the walk are skipped, and links are not followed.
/// </summary>
/// <param name="paths">Per-user app folders.</param>
public sealed class AppDataUsageMeter(IAppPaths paths) : IAppDataUsage
{
    /// <inheritdoc />
    public Task<long> MeasureAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => LibraryDiskUsageMeter.FolderSize(paths.DataDirectory), cancellationToken);
}

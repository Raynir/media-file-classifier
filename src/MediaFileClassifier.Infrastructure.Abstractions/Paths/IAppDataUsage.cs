namespace MediaFileClassifier.Infrastructure.Abstractions.Paths;

/// <summary>
/// Measures how much disk space the app's own data folder (<see cref="IAppPaths.DataDirectory"/>) takes (MFC-865).
/// </summary>
public interface IAppDataUsage
{
    /// <summary>
    /// Sums the sizes of the files in the data folder, on a background thread.
    /// </summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The total size in bytes; 0 when the folder doesn't exist.</returns>
    Task<long> MeasureAsync(CancellationToken cancellationToken = default);
}

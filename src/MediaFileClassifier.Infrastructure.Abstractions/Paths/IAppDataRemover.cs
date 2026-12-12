namespace MediaFileClassifier.Infrastructure.Abstractions.Paths;

/// <summary>
/// Removes the app's own data folder (<see cref="IAppPaths.DataDirectory"/>: settings, logs, caches and downloaded
/// models) once the app has exited (MFC-865, D832). The folder can't be deleted while the app runs, because the log
/// file and the model files are open, so removal is only scheduled here and happens after the process ends.
/// Libraries are never removed: a folder that holds a library is refused.
/// </summary>
public interface IAppDataRemover
{
    /// <summary>
    /// Checks whether the data folder may be removed: it must be the app's own folder, not a drive root, the user
    /// profile or the local application data folder, and no library may be inside it.
    /// </summary>
    /// <param name="libraryFolders">The library folders the app knows, such as the recent and the open library.</param>
    /// <returns>Whether removal is allowed, and why not.</returns>
    AppDataRemovalCheck Check(IReadOnlyCollection<string> libraryFolders);

    /// <summary>
    /// Checks again and, if allowed, schedules the data folder to be deleted after the app exits. The caller then
    /// closes the app.
    /// </summary>
    /// <param name="libraryFolders">The library folders the app knows, such as the recent and the open library.</param>
    /// <returns>The check; removal is scheduled only when it is <see cref="AppDataRemovalStatus.Allowed"/>.</returns>
    AppDataRemovalCheck ScheduleRemovalOnExit(IReadOnlyCollection<string> libraryFolders);

    /// <summary>
    /// Drops a scheduled removal, when the app didn't close after all.
    /// </summary>
    void CancelScheduledRemoval();
}

/// <summary>
/// Whether the app data folder may be removed.
/// </summary>
public enum AppDataRemovalStatus
{
    /// <summary>The folder may be removed.</summary>
    Allowed,

    /// <summary>The folder is not one the app may delete, such as a drive root or the user profile.</summary>
    UnsafeFolder,

    /// <summary>A library is inside the folder.</summary>
    LibraryInside,
}

/// <summary>
/// The result of <see cref="IAppDataRemover.Check"/>.
/// </summary>
/// <param name="Status">Whether the folder may be removed.</param>
/// <param name="Library">The library inside the folder, for <see cref="AppDataRemovalStatus.LibraryInside"/>.</param>
public sealed record AppDataRemovalCheck(AppDataRemovalStatus Status, string? Library = null)
{
    /// <summary>
    /// Gets the result that allows removal.
    /// </summary>
    public static AppDataRemovalCheck Allowed { get; } = new(AppDataRemovalStatus.Allowed);
}

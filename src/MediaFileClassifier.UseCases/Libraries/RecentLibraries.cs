using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Libraries.RecentLibraryList;

namespace MediaFileClassifier.UseCases.Libraries;

/// <summary>
/// Keeps the recent-libraries list and the last library in the app settings (E02-S02-T02).
/// </summary>
public static class RecentLibraries
{
    /// <summary>
    /// The most entries the list keeps.
    /// </summary>
    public const int MaxCount = 10;

    /// <summary>
    /// Removes a library from the recent list, and forgets it as the last library.
    /// </summary>
    /// <param name="settings">The app settings.</param>
    /// <param name="path">The library folder.</param>
    public static void Remove(ISettingsService settings, string path)
        => settings.Update(current => current with
        {
            LastLibraryPath = current.LastLibraryPath is { } last && SamePath(last, path) ? null : current.LastLibraryPath,
            RecentLibraries = [.. (current.RecentLibraries ?? []).Where(entry => !SamePath(entry.Path, path))],
        });

    /// <summary>
    /// Puts a library first in the recent list, keeping at most <see cref="MaxCount"/> entries, and makes it the last
    /// opened one.
    /// </summary>
    /// <param name="settings">The app settings.</param>
    /// <param name="library">The library just created or opened.</param>
    /// <param name="now">The current time.</param>
    public static void Record(ISettingsService settings, IOpenLibrary library, DateTimeOffset now)
    {
        var path = library.Layout.RootDirectory;
        settings.Update(current => current with
        {
            LastLibraryPath = path,
            RecentLibraries =
            [
                new RecentLibrary(path, library.Library.Name, now) { LibraryId = library.Library.Id.Value },
                .. (current.RecentLibraries ?? []).Where(entry => !SamePath(entry.Path, path)).Take(MaxCount - 1),
            ],
        });
    }

    /// <summary>
    /// Puts a removed entry back in its place: the list is ordered by when a library was last opened. Nothing happens
    /// when its library was added again meanwhile.
    /// </summary>
    /// <param name="settings">The app settings.</param>
    /// <param name="removed">What <see cref="Take"/> removed.</param>
    public static void PutBack(ISettingsService settings, RemovedRecentLibrary removed)
        => settings.Update(current =>
        {
            var entries = (current.RecentLibraries ?? []).ToList();
            if (entries.Exists(entry => SamePath(entry.Path, removed.Library.Path)))
            {
                return current;
            }

            var index = entries.FindIndex(entry => entry.LastOpenedAt < removed.Library.LastOpenedAt);
            entries.Insert(index < 0 ? entries.Count : index, removed.Library);
            return current with
            {
                LastLibraryPath = removed.WasLast ? current.LastLibraryPath ?? removed.Library.Path : current.LastLibraryPath,
                RecentLibraries = [.. entries.Take(MaxCount)],
            };
        });

    /// <summary>
    /// Removes a library from the recent list, as <see cref="Remove"/> does, and tells what was removed.
    /// </summary>
    /// <param name="settings">The app settings.</param>
    /// <param name="path">The library folder.</param>
    /// <returns>What <see cref="PutBack"/> needs, or <see langword="null"/> when the library wasn't in the list.</returns>
    public static RemovedRecentLibrary? Take(ISettingsService settings, string path)
    {
        var before = settings.Current;
        var entry = Find(settings, path);
        Remove(settings, path);
        return entry is null ? null : new RemovedRecentLibrary(entry, before.LastLibraryPath is { } last && SamePath(last, path));
    }

    /// <summary>
    /// Finds the entry of a library folder.
    /// </summary>
    /// <param name="settings">The app settings.</param>
    /// <param name="path">The library folder.</param>
    /// <returns>The entry, or <see langword="null"/>.</returns>
    public static RecentLibrary? Find(ISettingsService settings, string path)
        => (settings.Current.RecentLibraries ?? []).FirstOrDefault(entry => SamePath(entry.Path, path));

    /// <summary>
    /// Changes one entry in its place. An entry that already has the new path is dropped, so no library is listed twice.
    /// </summary>
    /// <param name="settings">The app settings.</param>
    /// <param name="path">The library folder of the entry.</param>
    /// <param name="change">Makes the new entry.</param>
    public static void Change(ISettingsService settings, string path, Func<RecentLibrary, RecentLibrary> change)
        => settings.Update(current =>
        {
            var entries = current.RecentLibraries ?? [];
            if (entries.FirstOrDefault(entry => SamePath(entry.Path, path)) is not { } old)
            {
                return current;
            }

            var changed = change(old);
            return current with
            {
                LastLibraryPath = current.LastLibraryPath is { } last && SamePath(last, path) ? changed.Path : current.LastLibraryPath,
                RecentLibraries =
                [
                    .. entries
                        .Where(entry => ReferenceEquals(entry, old) || !SamePath(entry.Path, changed.Path))
                        .Select(entry => ReferenceEquals(entry, old) ? changed : entry),
                ],
            };
        });

    /// <summary>
    /// Compares library paths the way the file system does: Windows paths ignore case.
    /// </summary>
    /// <param name="a">A path.</param>
    /// <param name="b">Another path.</param>
    /// <returns><c>true</c> if both name the same folder.</returns>
    public static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(a),
        Path.TrimEndingDirectorySeparator(b),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

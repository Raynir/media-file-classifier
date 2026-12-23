using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.LibraryPackages;

/// <summary>
/// The backups that metadata imports make for Undo.
/// </summary>
internal static class ImportBackups
{
    /// <summary>
    /// Gets the path of a backup the report names, or <c>null</c> when it isn't a backup's name: the report is data in
    /// the library file, and nothing outside the backups folder is restored or deleted on its word.
    /// </summary>
    /// <param name="layout">The library.</param>
    /// <param name="name">The file name from the report.</param>
    /// <returns>The path, or <c>null</c>.</returns>
    public static string? PathOf(LibraryLayout layout, string name) =>
        Path.GetFileName(name) == name && LibraryLayout.IsBackupFileName(name)
            ? Path.Combine(layout.BackupsDirectory, name)
            : null;
}

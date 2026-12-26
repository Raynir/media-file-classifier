using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// The words for backups that the window, the toasts and the status bar share.
/// </summary>
public static class BackupTexts
{
    /// <summary>
    /// Says why a backup failed.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="failure">Why.</param>
    /// <param name="folder">The backup folder.</param>
    /// <param name="missingBytes">How much space was missing, when known.</param>
    /// <returns>The reason.</returns>
    public static string Failure(Localizer localizer, BackUpLibraryFailure failure, string folder, long? missingBytes)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(folder);

        return failure switch
        {
            BackUpLibraryFailure.FolderNotFound => localizer.Get("Backup_Failed_FolderNotFound"),
            BackUpLibraryFailure.NotWritable => localizer.Get("Backup_Failed_NotWritable"),
            BackUpLibraryFailure.NoSpace when missingBytes is { } missing =>
                localizer.Format("Backup_Failed_NoSpace", Drive(folder), Format.FileSize(missing)),
            BackUpLibraryFailure.NoSpace => localizer.Format("Backup_Failed_Full", Drive(folder)),
            BackUpLibraryFailure.CheckFailed => localizer.Get("Backup_Failed_Check"),
            _ => localizer.Get("Backup_Failed_Other"),
        };
    }

    /// <summary>
    /// Names the drive of a folder, such as <c>D:</c>.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The drive, or the folder when it has none.</returns>
    public static string Drive(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var root = Path.GetPathRoot(folder);
        return string.IsNullOrEmpty(root) ? folder : root.TrimEnd('\\', '/');
    }
}

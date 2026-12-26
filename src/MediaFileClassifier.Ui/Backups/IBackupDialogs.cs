namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Opens the backup and restore windows (E02-S09).
/// </summary>
public interface IBackupDialogs
{
    /// <summary>
    /// Shows the Back up window over the main window, on the running backup when there is one.
    /// </summary>
    /// <returns>A task that completes when it is closed.</returns>
    Task ShowBackUpAsync();

    /// <summary>
    /// Shows the Restore window with the open library's backups.
    /// </summary>
    /// <returns>A task that completes when it is closed.</returns>
    Task ShowRestoreAsync();

    /// <summary>
    /// Asks to undo the open library's last restore, and does it.
    /// </summary>
    /// <param name="restoreId">The restore.</param>
    /// <returns>A task that completes when the window is closed.</returns>
    Task ShowUndoRestoreAsync(string restoreId);

    /// <summary>
    /// Restores a backup as a new library (design section 5).
    /// </summary>
    /// <param name="backupPath">The backup, or <see langword="null"/> to ask for a file first.</param>
    /// <returns>A task that completes when the window is closed, or no file was chosen.</returns>
    Task ShowRestoreAsNewAsync(string? backupPath);
}

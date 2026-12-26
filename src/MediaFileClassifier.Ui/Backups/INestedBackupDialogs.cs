namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Backup windows that open one another, so a wrapper has to see those openings too.
/// </summary>
public interface INestedBackupDialogs : IBackupDialogs
{
    /// <summary>
    /// Gets or sets what shows a window another one asks for: the wrapper, or else these windows.
    /// </summary>
    IBackupDialogs Outer { get; set; }
}

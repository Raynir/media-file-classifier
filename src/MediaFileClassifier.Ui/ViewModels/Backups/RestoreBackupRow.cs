namespace MediaFileClassifier.Ui.ViewModels.Backups;

/// <summary>
/// One backup in the Restore window's list.
/// </summary>
/// <param name="Path">The file.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="Title">The date, or the file name of a picked file.</param>
/// <param name="Kind">What made it, empty for a backup made by hand.</param>
/// <param name="Items">The item count, empty when unknown.</param>
/// <param name="Size">The file's size.</param>
/// <param name="AccessibleName">What a screen reader says.</param>
public sealed record RestoreBackupRow(string Path, DateTimeOffset CreatedAt, string Title, string Kind, string Items, string Size, string AccessibleName);

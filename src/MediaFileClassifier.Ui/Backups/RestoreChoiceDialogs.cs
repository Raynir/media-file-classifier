using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Shows the backup windows and tells <see cref="RestoreChoice"/> while a restore window is open, so automatic backups
/// and their pruning wait (MFC-368).
/// </summary>
/// <param name="inner">Shows the windows.</param>
/// <param name="choice">Told about the restore windows.</param>
public sealed class RestoreChoiceDialogs(IBackupDialogs inner, RestoreChoice choice) : IBackupDialogs
{
    /// <inheritdoc />
    public Task ShowBackUpAsync() => inner.ShowBackUpAsync();

    /// <inheritdoc />
    public async Task ShowRestoreAsync()
    {
        using var open = choice.Begin();
        await inner.ShowRestoreAsync();
    }

    /// <inheritdoc />
    public async Task ShowUndoRestoreAsync(string restoreId)
    {
        using var open = choice.Begin();
        await inner.ShowUndoRestoreAsync(restoreId);
    }
}

using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Shows the backup windows and tells <see cref="RestoreChoice"/> while a restore window is open, so automatic backups
/// and their pruning wait (MFC-368).
/// </summary>
public sealed class RestoreChoiceDialogs : IBackupDialogs
{
    private readonly IBackupDialogs inner;
    private readonly RestoreChoice choice;

    /// <summary>
    /// Initializes a new instance of the <see cref="RestoreChoiceDialogs"/> class.
    /// </summary>
    /// <param name="inner">Shows the windows.</param>
    /// <param name="choice">Told about the restore windows.</param>
    public RestoreChoiceDialogs(IBackupDialogs inner, RestoreChoice choice)
    {
        this.inner = inner;
        this.choice = choice;
        if (inner is INestedBackupDialogs nested)
        {
            nested.Outer = this;
        }
    }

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

    /// <inheritdoc />
    public async Task ShowRestoreAsNewAsync(string? backupPath)
    {
        using var open = choice.Begin();
        await inner.ShowRestoreAsNewAsync(backupPath);
    }
}

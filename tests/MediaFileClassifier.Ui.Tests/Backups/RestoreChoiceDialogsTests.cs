using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

namespace MediaFileClassifier.Ui.Tests.Backups;

public sealed class RestoreChoiceDialogsTests
{
    private readonly RestoreChoice choice = new();

    [Fact]
    public async Task RestoreAsNew_HoldsTheChoice_UntilItsWindowCloses()
    {
        var windows = new NestedDialogs();
        var shown = new RestoreChoiceDialogs(windows, choice).ShowRestoreAsNewAsync(null);

        Assert.True(choice.IsOpen);
        windows.RestoreAsNewClosed.SetResult();
        await shown;

        Assert.False(choice.IsOpen);
    }

    [Fact]
    public async Task RestoreAsNewOpenedByTheRestoreWindow_HoldsTheChoice_AfterThatWindowClosed()
    {
        var windows = new NestedDialogs();
        await new RestoreChoiceDialogs(windows, choice).ShowRestoreAsync();

        Assert.True(choice.IsOpen);
        windows.RestoreAsNewClosed.SetResult();
        await windows.RestoreAsNew;

        Assert.False(choice.IsOpen);
    }

    // The restore window closes at once, after asking for the Restore as a new library window.
    private sealed class NestedDialogs : INestedBackupDialogs
    {
        public IBackupDialogs Outer { get; set; } = null!;

        public TaskCompletionSource RestoreAsNewClosed { get; } = new();

        public Task RestoreAsNew { get; private set; } = Task.CompletedTask;

        public Task ShowBackUpAsync() => Task.CompletedTask;

        public Task ShowRestoreAsync()
        {
            RestoreAsNew = Outer.ShowRestoreAsNewAsync("backup.mfcbackup");
            return Task.CompletedTask;
        }

        public Task ShowUndoRestoreAsync(string restoreId) => Task.CompletedTask;

        public Task ShowRestoreAsNewAsync(string? backupPath) => RestoreAsNewClosed.Task;
    }
}

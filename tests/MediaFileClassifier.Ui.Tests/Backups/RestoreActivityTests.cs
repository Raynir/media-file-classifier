using MediaFileClassifier.Ui.Backups;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// What the quit guard learns about a running restore.
/// </summary>
public sealed class RestoreActivityTests
{
    [Fact]
    public void Finished_IsIncompleteOnlyWhileARestoreRuns()
    {
        var activity = new RestoreActivity();
        Assert.True(activity.Finished.IsCompleted);

        var running = activity.Begin();
        var first = activity.Finished;
        Assert.False(first.IsCompleted);
        running.Dispose();
        running.Dispose();

        Assert.True(first.IsCompletedSuccessfully);
        using var second = activity.Begin();
        Assert.False(activity.Finished.IsCompleted);
    }
}

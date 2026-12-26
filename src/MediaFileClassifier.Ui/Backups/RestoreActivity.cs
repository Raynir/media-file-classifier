namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Tells the quit guard about a restore that is running, so the app closes only after it (E02-S09). Use it on the UI
/// thread.
/// </summary>
public sealed class RestoreActivity
{
    /// <summary>
    /// Gets a task that completes when no restore runs.
    /// </summary>
    public Task Finished { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Says that a restore starts.
    /// </summary>
    /// <returns>Dispose it when the restore has ended.</returns>
    public IDisposable Begin()
    {
        var finished = new TaskCompletionSource();
        Finished = finished.Task;
        return new Running(finished);
    }

    private sealed class Running(TaskCompletionSource finished) : IDisposable
    {
        public void Dispose() => finished.TrySetResult();
    }
}

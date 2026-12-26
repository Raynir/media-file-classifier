namespace MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

/// <summary>
/// Knows whether the user is choosing a backup to restore. No automatic backup is made or deleted meanwhile, so the
/// chosen file can't disappear (MFC-368). Thread-safe.
/// </summary>
public sealed class RestoreChoice
{
    private int open;

    /// <summary>
    /// Gets a value indicating whether a restore window is open.
    /// </summary>
    public bool IsOpen => Volatile.Read(ref open) > 0;

    /// <summary>
    /// Says that a restore window opens.
    /// </summary>
    /// <returns>Dispose it when the window has closed.</returns>
    public IDisposable Begin()
    {
        Interlocked.Increment(ref open);
        return new Choice(this);
    }

    private sealed class Choice(RestoreChoice owner) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                Interlocked.Decrement(ref owner.open);
            }
        }
    }
}

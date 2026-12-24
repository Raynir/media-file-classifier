using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Testing.Platform;

/// <summary>
/// User activity that tests set, measured with their clock. The user is active when it's created.
/// </summary>
/// <param name="clock">The clock.</param>
public sealed class FakeUserActivityMonitor(TimeProvider clock) : IUserActivityMonitor
{
    private DateTimeOffset lastInput = clock.GetUtcNow();
    private bool locked;
    private int readCount;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public bool IsAvailable { get; set; } = true;

    /// <summary>
    /// Gets how often the activity was read.
    /// </summary>
    public int ReadCount => Volatile.Read(ref readCount);

    /// <inheritdoc />
    public UserActivity Read()
    {
        Interlocked.Increment(ref readCount);
        return new UserActivity(clock.GetUtcNow() - lastInput, locked);
    }

    /// <summary>
    /// Presses a key: like the real one, it raises no event.
    /// </summary>
    public void Input() => lastInput = clock.GetUtcNow();

    /// <summary>
    /// Locks the session.
    /// </summary>
    public void Lock()
    {
        locked = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Unlocks the session, which takes input.
    /// </summary>
    public void Unlock()
    {
        locked = false;
        Input();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Wakes the computer from sleep, which counts as input.
    /// </summary>
    public void Wake()
    {
        Input();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

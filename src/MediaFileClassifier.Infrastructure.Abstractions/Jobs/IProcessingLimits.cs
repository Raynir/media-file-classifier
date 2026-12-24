namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// The limits of background processing on battery and while the user uses the computer (E05-S06), and the way to
/// ignore them for now. The limits apply while a library is open; without one the state is full speed.
/// </summary>
public interface IProcessingLimits
{
    /// <summary>
    /// Raised, on any thread and without holding a lock, after <see cref="Current"/> changed.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets the level in force, its reason, and whether the limits are ignored.
    /// </summary>
    ProcessingLimitState Current { get; }

    /// <summary>
    /// Ignores every limit until no work is left that can run, the library closes or the app quits (D1025). It isn't
    /// saved, and it doesn't lift the user's own pause. Does nothing without an open library.
    /// </summary>
    void IgnoreLimits();

    /// <summary>
    /// Ends <see cref="IgnoreLimits"/> early.
    /// </summary>
    void UseLimitsAgain();
}

namespace MediaFileClassifier.Infrastructure.Abstractions.Platform;

/// <summary>
/// Tells how long the user hasn't used the computer (E05-S06-T01). Platforms that can't tell register nothing and get
/// an implementation that isn't available.
/// </summary>
public interface IUserActivityMonitor
{
    /// <summary>
    /// Raised, on any thread, when the session is locked or unlocked and when the computer wakes from sleep. Input
    /// doesn't raise it: read <see cref="Read"/> again when it matters.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets a value indicating whether the platform reports user activity.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Reads the current activity. It's cheap enough to call every second.
    /// </summary>
    /// <returns>The activity.</returns>
    UserActivity Read();
}

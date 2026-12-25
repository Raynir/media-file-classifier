namespace MediaFileClassifier.Infrastructure.Abstractions.Platform;

/// <summary>
/// Tells whether the computer runs on battery (E05-S06-T01). Platforms that can't tell register nothing and get an
/// implementation that isn't available.
/// </summary>
public interface IPowerStatus
{
    /// <summary>
    /// Raised, on any thread, when the power source may have changed, also after the computer wakes from sleep.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Raised, on any thread, when the computer woke from sleep, before <see cref="Changed"/>.
    /// </summary>
    event EventHandler? Resumed;

    /// <summary>
    /// Gets a value indicating whether the platform reports its power source.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Gets the current power source.
    /// </summary>
    PowerSource Source { get; }

    /// <summary>
    /// Gets a value indicating whether the computer has a battery. It's <see langword="false"/> when the platform can't
    /// tell. A battery may come and go, so read it again on <see cref="Changed"/>.
    /// </summary>
    bool HasBattery { get; }
}

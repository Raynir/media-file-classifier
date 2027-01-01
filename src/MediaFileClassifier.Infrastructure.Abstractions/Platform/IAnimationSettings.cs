namespace MediaFileClassifier.Infrastructure.Abstractions.Platform;

/// <summary>
/// The system's animation setting (E14-S09-T03): on Windows, "Animation effects". Platforms that can't tell register
/// nothing, and animations then count as on.
/// </summary>
public interface IAnimationSettings
{
    /// <summary>
    /// Raised when <see cref="AreAnimationsEnabled"/> changes while the app runs, on the UI thread.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets a value indicating whether the system wants animations.
    /// </summary>
    bool AreAnimationsEnabled { get; }
}

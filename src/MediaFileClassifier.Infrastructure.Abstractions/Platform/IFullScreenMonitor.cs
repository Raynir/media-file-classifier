namespace MediaFileClassifier.Infrastructure.Abstractions.Platform;

/// <summary>
/// Tells whether an app is in full screen, e.g. a game or a film (E05-S06). Platforms that can't tell register nothing
/// and get an implementation that isn't available.
/// </summary>
public interface IFullScreenMonitor
{
    /// <summary>
    /// Gets a value indicating whether the platform can tell.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Checks whether any app, this one included, is in full screen on any monitor now. A screen saver doesn't count.
    /// It's cheap enough to call every two seconds.
    /// </summary>
    /// <returns><see langword="true"/> if there is one.</returns>
    bool IsAnyAppFullScreen();
}

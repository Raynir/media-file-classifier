using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Infrastructure.Platform;

/// <summary>
/// The full-screen detection of a platform that can't tell.
/// </summary>
internal sealed class NoFullScreenMonitor : IFullScreenMonitor
{
    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public bool IsAnyAppFullScreen() => false;
}

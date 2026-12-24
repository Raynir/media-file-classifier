using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Testing.Platform;

/// <summary>
/// Full-screen detection that tests set. Nothing is in full screen when it's created.
/// </summary>
public sealed class FakeFullScreenMonitor : IFullScreenMonitor
{
    /// <inheritdoc />
    public bool IsAvailable { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether an app is in full screen.
    /// </summary>
    public bool IsFullScreen { get; set; }

    /// <inheritdoc />
    public bool IsAnyAppFullScreen() => IsFullScreen;
}

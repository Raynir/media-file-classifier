using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Infrastructure.Platform;

/// <summary>
/// The user activity of a platform that doesn't report it: the user always counts as active.
/// </summary>
internal sealed class NoUserActivityMonitor : IUserActivityMonitor
{
    /// <inheritdoc />
    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public UserActivity Read() => new(TimeSpan.Zero, IsLocked: false);
}

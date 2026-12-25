using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Infrastructure.Platform;

/// <summary>
/// The power status of a platform that doesn't report one.
/// </summary>
internal sealed class NoPowerStatus : IPowerStatus
{
    /// <inheritdoc />
    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event EventHandler? Resumed
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public PowerSource Source => PowerSource.Unknown;

    /// <inheritdoc />
    public bool HasBattery => false;
}

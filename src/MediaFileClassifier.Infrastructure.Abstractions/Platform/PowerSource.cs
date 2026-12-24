namespace MediaFileClassifier.Infrastructure.Abstractions.Platform;

/// <summary>
/// What the computer runs on.
/// </summary>
public enum PowerSource
{
    /// <summary>
    /// The platform can't tell.
    /// </summary>
    Unknown,

    /// <summary>
    /// Mains power. A computer without a battery is always on mains power.
    /// </summary>
    Mains,

    /// <summary>
    /// A battery, including an uninterruptible power supply during a power cut.
    /// </summary>
    Battery,
}

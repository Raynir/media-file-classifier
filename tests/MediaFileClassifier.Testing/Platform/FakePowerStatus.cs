using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Testing.Platform;

/// <summary>
/// A power status that tests set.
/// </summary>
public sealed class FakePowerStatus : IPowerStatus
{
    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public event EventHandler? Resumed;

    /// <inheritdoc />
    public bool IsAvailable { get; set; } = true;

    /// <inheritdoc />
    public PowerSource Source { get; private set; } = PowerSource.Mains;

    /// <inheritdoc />
    public bool HasBattery { get; set; } = true;

    /// <summary>
    /// Gets whether anything listens to the events.
    /// </summary>
    public bool HasListeners => Changed is not null || Resumed is not null;

    /// <summary>
    /// Wakes the computer from sleep.
    /// </summary>
    public void Wake()
    {
        Resumed?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Changes the power source and tells the listeners.
    /// </summary>
    /// <param name="source">The new power source.</param>
    public void Set(PowerSource source)
    {
        Source = source;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

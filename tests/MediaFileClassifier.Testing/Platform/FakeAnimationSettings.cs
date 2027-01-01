using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Testing.Platform;

/// <summary>
/// The system's animation setting, as the test sets it.
/// </summary>
public sealed class FakeAnimationSettings : IAnimationSettings
{
    private bool enabled = true;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public bool AreAnimationsEnabled
    {
        get => enabled;
        set
        {
            enabled = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

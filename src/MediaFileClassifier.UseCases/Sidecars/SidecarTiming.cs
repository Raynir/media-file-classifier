namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// When sidecars are written after a change (DNEW-566).
/// </summary>
/// <param name="Quiet">How long the changes must have paused.</param>
/// <param name="Longest">How long after the first change the writing starts at the latest.</param>
public sealed record SidecarTiming(TimeSpan Quiet, TimeSpan Longest)
{
    /// <summary>
    /// Gets the timing of the app: 3 seconds after the last change, at most 30 seconds after the first.
    /// </summary>
    public static SidecarTiming Default { get; } = new(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30));

    /// <summary>
    /// Gets how many changes, or items, are handled before the position is stored.
    /// </summary>
    public int BatchSize { get; init; } = 500;
}

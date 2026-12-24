namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// The processing level in force and why (E05-S06). It doesn't include the user's own pause, which comes first:
/// see <see cref="IJobScheduler.IsPaused"/>.
/// </summary>
/// <param name="Level">The level in force; full speed while the limits are ignored.</param>
/// <param name="Reason">Why, or <see cref="ProcessingLimitReason.None"/> at full speed.</param>
/// <param name="IsIgnored">Whether the user chose to ignore the limits for now.</param>
/// <param name="Until">When the limit ends, or <see langword="null"/> when that isn't known, e.g. on battery.</param>
public sealed record ProcessingLimitState(
    ProcessingLevel Level,
    ProcessingLimitReason Reason,
    bool IsIgnored = false,
    DateTimeOffset? Until = null)
{
    /// <summary>
    /// Full speed, with nothing to ignore.
    /// </summary>
    public static readonly ProcessingLimitState FullSpeed = new(ProcessingLevel.FullSpeed, ProcessingLimitReason.None);
}

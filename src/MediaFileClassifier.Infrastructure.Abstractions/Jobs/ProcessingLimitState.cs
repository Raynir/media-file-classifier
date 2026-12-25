namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// The processing level in force and why (E05-S06). It doesn't include the user's own pause, which comes first:
/// see <see cref="IJobScheduler.IsPaused"/>.
/// </summary>
/// <param name="Level">The level in force; full speed while the limits are ignored.</param>
/// <param name="Reason">Why, or <see cref="ProcessingLimitReason.None"/> at full speed.</param>
/// <param name="IsIgnored">Whether the user chose to ignore the limits for now.</param>
/// <param name="Until">When the limit ends, or <see langword="null"/> when that isn't known, e.g. on battery.</param>
/// <param name="FilesAtFullSpeed">
/// Whether file and thumbnail jobs run at full speed although <paramref name="Level"/> holds AI analysis: only the
/// schedule limits processing, and it's for AI analysis alone (D1024).
/// </param>
public sealed record ProcessingLimitState(
    ProcessingLevel Level,
    ProcessingLimitReason Reason,
    bool IsIgnored = false,
    DateTimeOffset? Until = null,
    bool FilesAtFullSpeed = false)
{
    /// <summary>
    /// Full speed, with nothing to ignore.
    /// </summary>
    public static readonly ProcessingLimitState FullSpeed = new(ProcessingLevel.FullSpeed, ProcessingLimitReason.None);
}

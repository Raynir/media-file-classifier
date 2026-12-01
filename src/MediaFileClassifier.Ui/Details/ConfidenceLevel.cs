namespace MediaFileClassifier.Ui.Details;

/// <summary>
/// How sure the AI was of a value (E08-S05, DNEW-15): shown as a three-level dot. A value without a score has no level
/// and no mark at all, so nothing implies reliability.
/// </summary>
public enum ConfidenceLevel
{
    /// <summary>The value has no confidence score: no mark.</summary>
    None,

    /// <summary>From the threshold up to <see cref="ConfidenceLevels.HighFrom"/>.</summary>
    Medium,

    /// <summary>Below the threshold: highlighted.</summary>
    Low,

    /// <summary>At or above <see cref="ConfidenceLevels.HighFrom"/>.</summary>
    High,
}

/// <summary>
/// Maps a confidence score to its <see cref="ConfidenceLevel"/>.
/// </summary>
public static class ConfidenceLevels
{
    /// <summary>
    /// The score from which a value is high: 80%.
    /// </summary>
    public const double HighFrom = 0.8;

    /// <summary>
    /// Gets the level of a score.
    /// </summary>
    /// <param name="confidence">The score from 0 to 1, or <see langword="null"/> when the provider reports none.</param>
    /// <param name="threshold">The library's low-confidence threshold, from 0 to 1.</param>
    /// <returns>The level.</returns>
    public static ConfidenceLevel Of(double? confidence, double threshold) => confidence switch
    {
        null => ConfidenceLevel.None,
        { } value when value < threshold => ConfidenceLevel.Low,
        { } value when value >= HighFrom => ConfidenceLevel.High,
        _ => ConfidenceLevel.Medium,
    };
}

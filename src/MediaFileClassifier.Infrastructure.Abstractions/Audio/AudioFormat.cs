namespace MediaFileClassifier.Infrastructure.Abstractions.Audio;

/// <summary>
/// The audio format transcription works on: 16 kHz mono, the input Whisper expects (E06-S09-T01).
/// </summary>
public static class AudioFormat
{
    /// <summary>
    /// Samples per second.
    /// </summary>
    public const int SampleRate = 16_000;

    /// <summary>
    /// Converts a sample count to a duration.
    /// </summary>
    /// <param name="samples">The number of samples.</param>
    /// <returns>Their duration.</returns>
    public static TimeSpan ToTime(long samples) => TimeSpan.FromTicks(samples * TimeSpan.TicksPerSecond / SampleRate);

    /// <summary>
    /// Converts a duration to a sample count, rounded down.
    /// </summary>
    /// <param name="duration">The duration.</param>
    /// <returns>The number of samples.</returns>
    public static long ToSamples(TimeSpan duration) => duration.Ticks * SampleRate / TimeSpan.TicksPerSecond;
}

namespace MediaFileClassifier.Infrastructure.Abstractions.Audio;

/// <summary>
/// A stretch of audio in which a voice was detected (E06-S09-T03), timed from the start of the media.
/// </summary>
/// <param name="Start">Where the speech starts.</param>
/// <param name="End">Where the speech ends.</param>
public sealed record SpeechSpan(TimeSpan Start, TimeSpan End);

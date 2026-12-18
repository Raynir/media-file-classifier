namespace MediaFileClassifier.Infrastructure.Abstractions.AI;

/// <summary>
/// How to transcribe audio.
/// </summary>
/// <param name="Language">The spoken language as an ISO 639-1 code, e.g. <c>en</c> or <c>ru</c> (D029), or
/// <see langword="null"/> to detect it.</param>
public sealed record TranscriptionOptions(string? Language = null)
{
    /// <summary>
    /// Gets the default options: the language is detected.
    /// </summary>
    public static TranscriptionOptions Default { get; } = new();
}

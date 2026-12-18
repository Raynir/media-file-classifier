using MediaFileClassifier.Infrastructure.Abstractions.Audio;

namespace MediaFileClassifier.Infrastructure.Abstractions.AI;

/// <summary>
/// Joins the transcripts of an item's audio windows into one (E06-S09-T02).
/// </summary>
/// <remarks>
/// Windows overlap (<see cref="AudioExtractionOptions.Overlap"/>), so speech in an overlap is transcribed twice. The
/// middle of each overlap is the cut: a segment that starts before it comes from the earlier window, one that starts
/// at or after it from the later window. The language is the one detected in the windows with the most text.
/// </remarks>
public sealed class TranscriptBuilder
{
    private readonly List<TranscriptSegment> segments = [];
    private readonly Dictionary<string, int> languageWeights = new(StringComparer.Ordinal);
    private TimeSpan? previousEnd;
    private TimeSpan cut;

    /// <summary>
    /// Adds the transcript of the next window.
    /// </summary>
    /// <param name="window">The window, in time order after the one added before.</param>
    /// <param name="transcript">Its transcript, with times from the start of the media.</param>
    /// <exception cref="ArgumentException">The window doesn't follow the one added before.</exception>
    public void Add(AudioWindow window, Transcript transcript)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(transcript);
        if (previousEnd is { } end)
        {
            if (window.Start > end || window.End <= end)
            {
                throw new ArgumentException("The window must start within the one added before and end after it.", nameof(window));
            }

            cut = window.Start + ((end - window.Start) / 2);
            segments.RemoveAll(segment => segment.Start >= cut);
        }

        segments.AddRange(transcript.Segments.Where(segment => segment.Start >= cut));
        if (transcript.Language is { Length: > 0 } language)
        {
            languageWeights[language] = languageWeights.GetValueOrDefault(language) + transcript.Text.Length + 1;
        }

        previousEnd = window.End;
    }

    /// <summary>
    /// Builds the joined transcript.
    /// </summary>
    /// <returns>The transcript; its text is the segments' text joined with spaces.</returns>
    public Transcript Build()
    {
        var language = languageWeights.Count == 0 ? null : languageWeights.MaxBy(pair => pair.Value).Key;
        var text = string.Join(' ', segments.Select(segment => segment.Text.Trim()).Where(part => part.Length > 0));
        return new Transcript(text, language, segments.ToArray());
    }
}

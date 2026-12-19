using MediaFileClassifier.Infrastructure.Abstractions.Audio;

namespace MediaFileClassifier.Infrastructure.Abstractions.AI;

/// <summary>
/// Joins the transcripts of an item's audio windows into one (E06-S09-T02).
/// </summary>
/// <remarks>
/// Windows overlap (<see cref="AudioExtractionOptions.Overlap"/>), so speech in an overlap is transcribed twice. The
/// middle of each overlap is the cut: the earlier window keeps its segments that start before it, and the later window
/// adds those that start once the earlier window's kept speech has ended (where its last kept segment ends, or where the
/// later window starts if that's later). Both windows time the same speech a little
/// differently, so this neither drops nor repeats a segment near the cut. The language is the one detected in the windows with the most text.
/// </remarks>
public sealed class TranscriptBuilder
{
    private readonly List<TranscriptSegment> segments = [];
    private readonly Dictionary<string, int> languageWeights = new(StringComparer.Ordinal);
    private TimeSpan? previousEnd;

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
        var from = TimeSpan.Zero;
        if (previousEnd is { } end)
        {
            if (window.Start > end || window.End <= end)
            {
                throw new ArgumentException("The window must start within the one added before and end after it.", nameof(window));
            }

            var cut = window.Start + ((end - window.Start) / 2);
            segments.RemoveAll(segment => segment.Start >= cut);
            from = segments.Count == 0 ? window.Start : Max(segments[^1].End, window.Start);
        }

        segments.AddRange(transcript.Segments.Where(segment => segment.Start >= from));
        if (transcript.Language is { Length: > 0 } language)
        {
            languageWeights[language] = languageWeights.GetValueOrDefault(language) + transcript.Text.Length + 1;
        }

        previousEnd = window.End;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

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

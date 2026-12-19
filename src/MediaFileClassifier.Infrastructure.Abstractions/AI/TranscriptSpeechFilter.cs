using System.Text.RegularExpressions;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;

namespace MediaFileClassifier.Infrastructure.Abstractions.AI;

/// <summary>
/// Removes what a transcriber writes for sounds that aren't speech (E06-S09-T03): segments outside the detected speech,
/// and sound tags such as "(upbeat music)", "[BLANK_AUDIO]" or "♪".
/// </summary>
public static partial class TranscriptSpeechFilter
{
    /// <summary>
    /// How far a segment may lie from detected speech and still be kept. Whisper times segments loosely (the first one
    /// starts at the window's start even over leading silence), so a segment is kept when it overlaps speech widened by
    /// this much on each side.
    /// </summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Keeps the segments that overlap detected speech, with sound tags taken out of their text; a segment that is only
    /// sound tags is dropped.
    /// </summary>
    /// <param name="segments">The transcriber's segments.</param>
    /// <param name="speech">The detected speech, timed like the segments.</param>
    /// <returns>The segments left, in their order.</returns>
    public static IReadOnlyList<TranscriptSegment> Keep(IEnumerable<TranscriptSegment> segments, IReadOnlyList<SpeechSpan> speech)
    {
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(speech);
        var kept = new List<TranscriptSegment>();
        foreach (var segment in segments)
        {
            var text = WithoutSoundTags(segment.Text);
            if (text.Length > 0 && speech.Any(span => segment.Start < span.End + Tolerance && span.Start - Tolerance < segment.End))
            {
                kept.Add(text == segment.Text ? segment : segment with { Text = text });
            }
        }

        return kept;
    }

    /// <summary>
    /// Takes the sound tags out of a segment's text: bracketed or parenthesised notes, text between asterisks, and music
    /// symbols. Text left with no letter or digit becomes empty.
    /// </summary>
    /// <param name="text">The segment's text.</param>
    /// <returns>The text without sound tags, trimmed; empty when nothing spoken is left.</returns>
    public static string WithoutSoundTags(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var spoken = Spaces().Replace(SoundTags().Replace(text, " "), " ").Trim();
        return spoken.Any(char.IsLetterOrDigit) ? spoken : string.Empty;
    }

    [GeneratedRegex(@"\([^()]*\)|\[[^\[\]]*\]|\*[^*]*\*|[♪♫♬♩]", RegexOptions.CultureInvariant)]
    private static partial Regex SoundTags();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}

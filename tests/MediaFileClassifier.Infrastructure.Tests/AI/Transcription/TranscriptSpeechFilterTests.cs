using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;

namespace MediaFileClassifier.Infrastructure.Tests.AI.Transcription;

/// <summary>
/// Tests for <see cref="TranscriptSpeechFilter"/> (E06-S09-T03): what Whisper writes for sounds that aren't speech is
/// dropped.
/// </summary>
public sealed class TranscriptSpeechFilterTests
{
    [Theory]
    [InlineData("(upbeat music)")]
    [InlineData("[BLANK_AUDIO]")]
    [InlineData("[Music]")]
    [InlineData("(Bell)")]
    [InlineData("♪ ♪")]
    [InlineData("*applause*")]
    [InlineData("(музыка)")]
    [InlineData("[Music] (laughs) ...")]
    [InlineData("")]
    public void WithoutSoundTags_OnlySoundTags_IsEmpty(string text) => Assert.Equal(string.Empty, TranscriptSpeechFilter.WithoutSoundTags(text));

    [Theory]
    [InlineData("The quick brown fox.", "The quick brown fox.")]
    [InlineData("[Music] Hello there (laughs) again", "Hello there again")]
    [InlineData("♪ Мама мыла раму ♪", "Мама мыла раму")]
    [InlineData("Room 42", "Room 42")]
    public void WithoutSoundTags_Speech_KeepsTheWords(string text, string expected) => Assert.Equal(expected, TranscriptSpeechFilter.WithoutSoundTags(text));

    [Fact]
    public void Keep_SegmentsOutsideTheSpeech_AreDropped()
    {
        TranscriptSegment[] segments =
        [
            Segment(0, 2.6, "Made-up words over the intro."),
            Segment(10, 14, "The quick brown fox."),
            Segment(30, 36, "More made-up words."),
        ];

        var kept = TranscriptSpeechFilter.Keep(segments, [Span(11, 13.5)]);

        Assert.Equal(["The quick brown fox."], kept.Select(segment => segment.Text));
    }

    [Fact]
    public void Keep_SegmentWithinTheToleranceOfSpeech_IsKept()
    {
        // Whisper starts the first segment at the window's start even when the voice starts a second later.
        TranscriptSegment[] segments = [Segment(0, 0.5, "Hello."), Segment(5.5, 7, "Bye."), Segment(8, 9, "Far away.")];

        var kept = TranscriptSpeechFilter.Keep(segments, [Span(1.09, 4.6)]);

        Assert.Equal(["Hello.", "Bye."], kept.Select(segment => segment.Text));
    }

    [Fact]
    public void Keep_SoundTagsInsideSpeech_AreTakenOutOrDropped()
    {
        TranscriptSegment[] segments = [Segment(1, 2, "(upbeat music)"), Segment(2, 4, "[Music] Hello there")];

        var kept = TranscriptSpeechFilter.Keep(segments, [Span(1, 4)]);

        var only = Assert.Single(kept);
        Assert.Equal("Hello there", only.Text);
        Assert.Equal(TimeSpan.FromSeconds(2), only.Start);
    }

    [Fact]
    public void Keep_NoSpeech_KeepsNothing() => Assert.Empty(TranscriptSpeechFilter.Keep([Segment(0, 5, "Words.")], []));

    private static TranscriptSegment Segment(double start, double end, string text) => new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), text);

    private static SpeechSpan Span(double start, double end) => new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end));
}

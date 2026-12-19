using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Transcripts;

namespace MediaFileClassifier.Domain.Tests.Transcripts;

/// <summary>
/// Tests for <see cref="ItemTranscript"/>, <see cref="Transcript"/> and <see cref="TranscriptSegment"/> (E06-S09-T04).
/// </summary>
public sealed class ItemTranscriptTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private static readonly AnalysisRun Run = AnalysisRun.Start(Id<MediaItem>.New(), AnalyzerKeys.Transcript, ModelRegistration.Create("native", "whisper", "1", null, null, Now), null, Now);

    [Fact]
    public void For_Speech_NumbersTheSegmentsAndJoinsTheText()
    {
        var transcript = ItemTranscript.For(
            Run,
            TranscriptKind.Speech,
            "ru",
            [(TimeSpan.Zero, TimeSpan.FromSeconds(2), "Привет"), (TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), "как дела")],
            Now);

        Assert.Equal((Run.ItemId, Run.Id, "ru", Now), (transcript.Transcript.ItemId, transcript.Transcript.RunId, transcript.Transcript.Language, transcript.Transcript.CreatedAt));
        Assert.Equal([0, 1], transcript.Segments.Select(segment => segment.SegmentIndex));
        Assert.All(transcript.Segments, segment => Assert.Equal(Run.ItemId, segment.ItemId));
        Assert.Equal("Привет\nкак дела", transcript.Text);
    }

    [Theory]
    [InlineData(TranscriptKind.NoSpeech)]
    [InlineData(TranscriptKind.NoAudio)]
    public void For_WithoutSpeech_HasNoSegmentsTextOrLanguage(TranscriptKind kind)
    {
        var transcript = ItemTranscript.For(Run, kind, "en", [], Now);

        Assert.Empty(transcript.Segments);
        Assert.Empty(transcript.Text);
        Assert.Null(transcript.Transcript.Language);
    }

    [Fact]
    public void Speech_WithoutSegments_IsRejected() =>
        Assert.Throws<ArgumentException>(() => ItemTranscript.For(Run, TranscriptKind.Speech, "en", [], Now));

    [Fact]
    public void NoSpeech_WithSegments_IsRejected() =>
        Assert.Throws<ArgumentException>(() => ItemTranscript.For(Run, TranscriptKind.NoSpeech, null, [(TimeSpan.Zero, TimeSpan.FromSeconds(1), "hi")], Now));

    [Fact]
    public void Segments_OutOfOrderOrOfAnotherItem_AreRejected()
    {
        var transcript = new Transcript(Run.ItemId, Run.Id, TranscriptKind.Speech, "en", Now);

        Assert.Throws<ArgumentException>(() => new ItemTranscript(transcript, [new TranscriptSegment(Run.ItemId, 1, TimeSpan.Zero, TimeSpan.Zero, "hi")]));
        Assert.Throws<ArgumentException>(() => new ItemTranscript(transcript, [new TranscriptSegment(Id<MediaItem>.New(), 0, TimeSpan.Zero, TimeSpan.Zero, "hi")]));
    }

    [Theory]
    [InlineData(-1, 0, 1, "hi")]
    [InlineData(0, -1, 1, "hi")]
    [InlineData(0, 2, 1, "hi")]
    [InlineData(0, 0, 1, " ")]
    public void Segment_Invalid_IsRejected(int index, int startSeconds, int endSeconds, string text) =>
        Assert.ThrowsAny<ArgumentException>(() => new TranscriptSegment(Run.ItemId, index, TimeSpan.FromSeconds(startSeconds), TimeSpan.FromSeconds(endSeconds), text));

    [Fact]
    public void Transcript_UnknownKind_IsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Transcript(Run.ItemId, Run.Id, (TranscriptKind)7, null, Now));
}

using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;

namespace MediaFileClassifier.Infrastructure.Tests.AI.Transcription;

/// <summary>
/// Tests for <see cref="TranscriptBuilder"/> (E06-S09-T02): joining the transcripts of overlapping audio windows.
/// </summary>
public sealed class TranscriptBuilderTests
{
    [Fact]
    public void Build_OneWindow_KeepsItsTranscript()
    {
        var builder = new TranscriptBuilder();

        builder.Add(Window(0, 0, 10), Part("en", (1, 3, "Hello"), (4, 6, " there ")));
        var transcript = builder.Build();

        Assert.Equal("Hello there", transcript.Text);
        Assert.Equal("en", transcript.Language);
        Assert.Equal(2, transcript.Segments.Count);
    }

    [Fact]
    public void Build_OverlappingWindows_CutsInTheMiddleOfTheOverlap()
    {
        // Windows 0–10 s and 8–18 s: the overlap is 8–10 s, so the cut is at 9 s.
        var builder = new TranscriptBuilder();

        builder.Add(Window(0, 0, 10), Part("en", (1, 4, "one"), (7, 8.9, "two"), (9, 10, "thr")));
        builder.Add(Window(1, 8, 10), Part("en", (8.2, 8.9, "wo"), (9, 11, "three"), (12, 14, "four")));
        var transcript = builder.Build();

        Assert.Equal("one two three four", transcript.Text);
        Assert.Equal(
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(12)],
            transcript.Segments.Select(segment => segment.Start));
    }

    [Fact]
    public void Build_SpeechTimedOnBothSidesOfTheCut_IsKeptOnce()
    {
        // The earlier window times "near" just after the 9 s cut (so it's removed), the later window just before it.
        var builder = new TranscriptBuilder();

        builder.Add(Window(0, 0, 10), Part("en", (1, 4, "one"), (9.1, 9.8, "near")));
        builder.Add(Window(1, 8, 10), Part("en", (8.9, 9.6, "near"), (12, 14, "four")));

        Assert.Equal("one near four", builder.Build().Text);
    }

    [Fact]
    public void Build_Languages_TakesTheOneWithTheMostText()
    {
        var builder = new TranscriptBuilder();

        builder.Add(Window(0, 0, 10), Part("en", (1, 2, "Hi")));
        builder.Add(Window(1, 9, 10), Part("ru", (10, 18, "Длинная русская речь")));
        builder.Add(Window(2, 18, 10), Part(null, (20, 21, "...")));

        Assert.Equal("ru", builder.Build().Language);
    }

    [Fact]
    public void Build_Nothing_IsEmpty()
    {
        var transcript = new TranscriptBuilder().Build();

        Assert.Equal((string.Empty, (string?)null), (transcript.Text, transcript.Language));
        Assert.Empty(transcript.Segments);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(0)]
    public void Add_WindowThatDoesNotFollow_Throws(double start)
    {
        var builder = new TranscriptBuilder();
        builder.Add(Window(0, 0, 10), Part("en"));

        Assert.Throws<ArgumentException>(() => builder.Add(Window(1, start, 10), Part("en")));
    }

    private static AudioWindow Window(int index, double startSeconds, double seconds) =>
        new(index, TimeSpan.FromSeconds(startSeconds), new float[(int)(seconds * AudioFormat.SampleRate)], IsLast: false);

    private static Transcript Part(string? language, params (double Start, double End, string Text)[] segments) => new(
        string.Join(' ', segments.Select(segment => segment.Text.Trim())),
        language,
        segments.Select(segment => new TranscriptSegment(TimeSpan.FromSeconds(segment.Start), TimeSpan.FromSeconds(segment.End), segment.Text)).ToArray());
}

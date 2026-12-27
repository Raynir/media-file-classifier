using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;

namespace MediaFileClassifier.UseCases.Analysis.Pipeline;

/// <summary>
/// The transcript of a video's speech (E06-S09-T04, DNEW-11): FFmpeg reads the audio in overlapping windows, the
/// transcription provider detects speech and transcribes each window, <see cref="TranscriptBuilder"/> joins them, and
/// the transcript is stored with its run: the segments in their own tables and keyword index, and the full text as the
/// run's <see cref="DescriptiveField.Transcript"/> value, which search and provenance use. Videos only.
/// </summary>
/// <remarks>
/// <para>
/// A video without audio or without speech is Done, with a transcript of that kind and no text; the run still replaces
/// an earlier run's text. Without FFmpeg the analyzer fails as retryable without failing the item, as the embedding
/// does without frames (D881): the item is redone once FFmpeg is installed. Audio FFmpeg can't read fails the
/// analyzer for good, but not the item.
/// </para>
/// <para>
/// It doesn't decide whether the item is Indexed; only the embedding does.
/// </para>
/// </remarks>
/// <param name="registry">The provider registry.</param>
/// <param name="audio">Reads the audio; without it the analyzer has no provider.</param>
/// <param name="clock">The clock.</param>
internal sealed class TranscriptItemAnalyzer(IAiProviderRegistry registry, IAudioExtractor? audio, TimeProvider clock) : IItemAnalyzer
{
    /// <inheritdoc />
    public string Key => AnalyzerKeys.Transcript;

    /// <inheritdoc />
    /// <remarks>It decodes no pictures.</remarks>
    public InputSize InputSize { get; } = new(0, 0);

    /// <inheritdoc />
    public async Task<AnalyzerResult> RunAsync(AnalyzerContext context, CancellationToken cancellationToken)
    {
        var itemId = context.Item.Id;
        if (context.Inputs.Format.MediaType != MediaType.Video)
        {
            return new AnalyzerResult(AnalyzerState.NotApplicable(itemId, Key, AnalyzerReasons.NotVideo, clock.GetUtcNow()));
        }

        // Transcription is local, so the breaker isn't checked, as for the embedding.
        if (ProviderSelection.Select<ITranscriptionProvider>(registry, context.Settings, null, out var reason, out _) is not { } provider)
        {
            return ProviderSelection.Skip(context, Key, reason!, clock.GetUtcNow());
        }

        if (audio is null)
        {
            return ProviderSelection.Skip(context, Key, AnalyzerReasons.NoProvider, clock.GetUtcNow());
        }

        var startedAt = clock.GetUtcNow();
        var builder = new TranscriptBuilder();
        var identity = provider.Model;
        var sizeChanged = false;
        var transcribedAny = false;
        var extraction = await audio.ExtractAsync(
            context.Inputs.Content,
            context.Inputs.Metadata,
            AudioExtractionOptions.Default,
            async (window, token) =>
            {
                var output = await provider.TranscribeAsync(window, TranscriptionOptions.Default, token).ConfigureAwait(false);
                if (transcribedAny && output.Model != identity)
                {
                    // The size was switched during this video: one transcript must come from one model.
                    sizeChanged = true;
                }

                transcribedAny = true;
                identity = output.Model;
                builder.Add(window, output.Value);
            },
            cancellationToken).ConfigureAwait(false);

        switch (extraction.Status)
        {
            case AudioExtractionStatus.FfmpegUnavailable:
                return new AnalyzerResult(AnalyzerState.Failed(itemId, Key, AnalyzerReasons.FfmpegUnavailable, null, null, isRetryable: true, clock.GetUtcNow()));
            case AudioExtractionStatus.Failed:
                return new AnalyzerResult(AnalyzerState.Failed(itemId, Key, AnalyzerReasons.AudioFailed, extraction.Detail, null, isRetryable: false, clock.GetUtcNow()));
        }

        if (sizeChanged)
        {
            // Retryable, and the video counts as outdated for the new size, so it is transcribed again from the start.
            return new AnalyzerResult(AnalyzerState.Failed(itemId, Key, AnalyzerReasons.ModelChanged, null, null, isRetryable: true, clock.GetUtcNow()));
        }

        var now = clock.GetUtcNow();
        var model = await context.Library.Models.GetOrAddAsync(identity, now, cancellationToken).ConfigureAwait(false);
        var run = AnalysisRun.Start(itemId, Key, model, null, startedAt);
        run.Complete(now);

        var transcript = ToItemTranscript(run, extraction.Status, builder.Build(), now);
        List<AiFieldValue> values = transcript.Transcript.Kind == TranscriptKind.Speech
            ? [AiFieldValue.For(run, DescriptiveField.Transcript, FieldValue.FromText(transcript.Text), null, now)]
            : [];
        var state = AnalyzerState.Done(itemId, Key, run.Id, now);
        await context.Library.AnalyzerStates.StoreTranscriptRunAsync(
            run,
            values,
            context.Library.Library.Settings.RetainedPreviousRuns,
            state,
            transcript,
            context.Staged,
            context.JobId,
            cancellationToken).ConfigureAwait(false);
        return new AnalyzerResult(state, IsStored: true);
    }

    /// <summary>
    /// Turns what the provider heard into the stored transcript: segments without words are dropped, and a segment
    /// never ends before it starts.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="status">How the audio extraction ended: extracted or no audio.</param>
    /// <param name="heard">The joined transcript.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The transcript to store.</returns>
    internal static ItemTranscript ToItemTranscript(AnalysisRun run, AudioExtractionStatus status, Infrastructure.Abstractions.AI.Transcript heard, DateTimeOffset now)
    {
        if (status == AudioExtractionStatus.NoAudio)
        {
            return ItemTranscript.For(run, TranscriptKind.NoAudio, null, [], now);
        }

        var segments = heard.Segments
            .Where(segment => !string.IsNullOrWhiteSpace(segment.Text))
            .Select(segment =>
            {
                var start = segment.Start < TimeSpan.Zero ? TimeSpan.Zero : segment.Start;
                return (start, segment.End < start ? start : segment.End, segment.Text.Trim());
            })
            .ToList();
        return segments.Count == 0
            ? ItemTranscript.For(run, TranscriptKind.NoSpeech, null, [], now)
            : ItemTranscript.For(run, TranscriptKind.Speech, heard.Language, segments, now);
    }
}

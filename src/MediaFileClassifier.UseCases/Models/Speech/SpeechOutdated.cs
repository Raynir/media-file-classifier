using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Analysis.Outdated;

namespace MediaFileClassifier.UseCases.Models.Speech;

/// <summary>
/// Finds the videos that were transcribed with another model than the one in use (E06-S09-T05, D891). Videos that were
/// never transcribed are outdated too (the profile's outdated count includes them), but the model settings offer only
/// the transcripts that another size made.
/// </summary>
internal static class SpeechOutdated
{
    private static readonly string[] TranscriptOnly = [AnalyzerKeys.Transcript];

    public static async Task<IReadOnlyList<Id<MediaItem>>> FindAsync(IOpenLibrary library, IAiProviderRegistry registry, CancellationToken cancellationToken)
    {
        var current = CurrentProvenance.Resolve(library.Library.Settings.AnalysisProfile, registry)
            .Where(provenance => provenance.Analyzer == AnalyzerKeys.Transcript)
            .ToList();
        var outdated = await library.AnalyzerStates.GetOutdatedAsync(current, cancellationToken).ConfigureAwait(false);
        var candidates = outdated.For(AnalyzerKeys.Transcript);
        return candidates.Count == 0
            ? []
            : await library.Transcripts.FilterTranscribedAsync(candidates, cancellationToken).ConfigureAwait(false);
    }

    public static IReadOnlyCollection<string> Analyzers => TranscriptOnly;
}

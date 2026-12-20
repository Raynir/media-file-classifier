using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.UseCases.Analysis.Pipeline;

namespace MediaFileClassifier.UseCases.Analysis.Outdated;

/// <summary>
/// Works out what each analyzer of a profile uses now (E06-S07-T01): the provider the next analysis would pick, as
/// <see cref="ProviderSelection"/> picks it, its model, and the prompt version the analyzer stores.
/// </summary>
public static class CurrentProvenance
{
    /// <summary>
    /// Resolves a profile. A disabled analyzer, or one without a provider that runs here, is left out, so its results
    /// are never outdated: analyzing again wouldn't change them.
    /// </summary>
    /// <param name="profile">The profile.</param>
    /// <param name="registry">The provider registry.</param>
    /// <returns>One provenance per analyzer that can run, in the profile's order.</returns>
    public static IReadOnlyList<AnalyzerProvenance> Resolve(AnalysisProfile profile, IAiProviderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(registry);

        var result = new List<AnalyzerProvenance>();
        foreach (var settings in profile.Analyzers.Where(settings => settings.Enabled))
        {
            // The circuit breaker is ignored: a paused provider is still the one the analysis waits for.
            IAiProvider? provider = settings.Analyzer switch
            {
                AnalyzerKeys.Embedding => ProviderSelection.Select<IImageEmbeddingProvider>(registry, settings, null, out _, out _),
                AnalyzerKeys.Describer => ProviderSelection.Select<IImageDescriber>(registry, settings, null, out _, out _),
                AnalyzerKeys.Ocr => ProviderSelection.Select<IOcrProvider>(registry, settings, null, out _, out _),
                AnalyzerKeys.Transcript => ProviderSelection.Select<ITranscriptionProvider>(registry, settings, null, out _, out _),
                _ => null,
            };
            if (provider is null)
            {
                continue;
            }

            // A speech provider without an installed model reports no file hash: transcripts made earlier aren't outdated
            // because the model was deleted (E06-S09-T05).
            if (provider is ITranscriptionProvider && provider.Model.FileHash is null)
            {
                continue;
            }

            // The describer stores the prompt version the profile asks for, as its provider resolves it (E06-S04-T04);
            // OCR and the embedding store none.
            var promptVersion = (provider as IImageDescriber)?.GetPromptVersion(settings.PromptVersion);
            var model = provider.Model;
            result.Add(new AnalyzerProvenance(settings.Analyzer, model.ProviderId, model.ModelName, model.Version, promptVersion));
        }

        return result;
    }
}

using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Errors;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.AI.Embeddings;
using MediaFileClassifier.Infrastructure.AI.Models;
using MediaFileClassifier.Infrastructure.AI.Onnx;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaFileClassifier.Infrastructure.AI;

/// <summary>
/// Registers the AI provider infrastructure (E01-S05).
/// </summary>
public static class AiModule
{
    /// <summary>
    /// Adds the provider registry, the model store and the provider-kind helpers. Concrete providers (E06) register
    /// themselves as <see cref="IAiProvider"/>, or are added to the registry at run time.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddAi(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new OnnxSessionFactory(
            provider.GetService<Microsoft.Extensions.Logging.ILogger<OnnxSessionFactory>>(),
            provider.GetService<IHardwareInfo>(),
            () => provider.GetService<ProcessingSettings>() is { } processing && provider.GetService<ISettingsStore>() is { } settings
                ? settings.Get(processing.AiConcurrency)
                : ProcessingSettings.DefaultAiConcurrency));
        services.TryAddSingleton<IExecutionProviderStatus, ExecutionProviderStatus>();
        services.TryAddSingleton<IAiProviderRegistry, AiProviderRegistry>();
        services.TryAddSingleton<IModelStore, ModelStore>();
        services.TryAddSingleton<IAnalysisImageDecoder, Imaging.SkiaAnalysisImageDecoder>();
        services.TryAddSingleton(new Siglip2Options());
        services.TryAddSingleton<Siglip2EmbeddingProvider>();
        services.AddSingleton<IAiProvider>(provider => provider.GetRequiredService<Siglip2EmbeddingProvider>());
        // The default OCR engine on every hardware class: registered before endpoint providers, so it's chosen first.
        services.TryAddSingleton(new Ocr.RapidOcrOptions());
        services.TryAddSingleton<Ocr.RapidOcrProvider>();
        services.AddSingleton<IAiProvider>(provider => provider.GetRequiredService<Ocr.RapidOcrProvider>());
        // The in-process describers (E06-S04-T01), base first. A configured server describer is preferred over them
        // when the profile names none (ProviderSelection).
        services.TryAddSingleton(new Describers.Florence2Options());
        foreach (var variant in (Describers.Florence2Variant[])[Describers.Florence2Model.Base, Describers.Florence2Model.Large])
        {
            services.AddSingleton<IAiProvider>(provider => new Describers.Florence2Describer(
                variant,
                provider.GetRequiredService<IModelStore>(),
                provider.GetRequiredService<OnnxSessionFactory>(),
                provider.GetRequiredService<Describers.Florence2Options>()));
        }

        // Speech recognition (E06-S09-T05): Whisper with the size the settings choose, behind the bundled speech detector.
        // Whisper threads follow D870, as ONNX sessions do.
        // The settings store is resolved on first use: it reaches the library session, which reaches the providers.
        services.TryAddSingleton(provider => new Transcription.SpeechModelSelection(
            provider.GetRequiredService<IModelCatalog>(),
            provider.GetRequiredService<IModelStore>(),
            new Lazy<ISettingsStore>(provider.GetRequiredService<ISettingsStore>),
            provider.GetService<IHardwareInfo>(),
            provider.GetService<Microsoft.Extensions.Logging.ILogger<Transcription.SpeechModelSelection>>()));
        services.TryAddSingleton<Abstractions.Audio.ISpeechDetector>(provider => new Transcription.SileroSpeechDetector(
            Transcription.SileroSpeechDetector.DefaultModelPath,
            () => SpeechThreads(provider)));
        services.AddSingleton<IAiProvider>(provider => new Transcription.WhisperTranscriptionProvider(
            provider.GetRequiredService<Transcription.SpeechModelSelection>().Resolve,
            provider.GetRequiredService<Abstractions.Audio.ISpeechDetector>(),
            () => SpeechThreads(provider),
            provider.GetRequiredService<TimeProvider>()));

        services.TryAddSingleton<IAiEndpointService, OpenAiCompatible.AiEndpointService>();
        services.TryAddSingleton<IModelCatalog, ModelCatalog>();
        services.TryAddSingleton<ModelCatalogUpdater>();
        services.TryAddSingleton<Benchmarks.BenchmarkResultStore>();
        services.TryAddSingleton<IBenchmarkResults>(provider => provider.GetRequiredService<Benchmarks.BenchmarkResultStore>());
        services.TryAddSingleton<IThroughputHints>(provider => provider.GetRequiredService<Benchmarks.BenchmarkResultStore>());
        services.TryAddSingleton<IBenchmarkRunner, Benchmarks.Siglip2Benchmark>();
        services.TryAddSingleton<IModelDownloader, ModelDownloader>();
        services.TryAddSingleton<IModelAvailability, ModelAvailability>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionClassifier, AiExceptionClassifier>());
        return services;
    }

    private static int SpeechThreads(IServiceProvider provider)
    {
        var processors = provider.GetService<IHardwareInfo>()?.Profile.LogicalProcessorCount ?? Environment.ProcessorCount;
        var concurrency = provider.GetService<ProcessingSettings>() is { } processing && provider.GetService<ISettingsStore>() is { } settings
            ? settings.Get(processing.AiConcurrency)
            : ProcessingSettings.DefaultAiConcurrency;
        return OnnxSessionFactory.CpuThreadsPerSession(processors, concurrency);
    }
}

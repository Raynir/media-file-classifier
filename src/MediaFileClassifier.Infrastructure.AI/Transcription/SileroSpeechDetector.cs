using System.Security.Cryptography;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;
using Whisper.net;

namespace MediaFileClassifier.Infrastructure.AI.Transcription;

/// <summary>
/// Detects speech with the Silero voice activity model through Whisper.net's VAD (E06-S09-T03). The model
/// (<c>ggml-silero-v5.1.2.bin</c>, 885 KB, MIT) ships with the app in the <c>speech</c> folder next to its binaries,
/// unlike the downloaded models, so transcription never lacks it.
/// </summary>
/// <remarks>
/// On the sample clips it finds no speech in music, noise, silence or a tone, where Whisper alone makes up text, and
/// finds all of the English and Russian speech, also over music (docs/video-transcripts.md). It reads 10 minutes of
/// audio in about 10 seconds on the CPU. The model is checked against its SHA-256 and loaded on first use; each call
/// makes its own VAD state, so calls may run in parallel.
/// </remarks>
public sealed class SileroSpeechDetector : ISpeechDetector, IDisposable
{
    /// <summary>
    /// The bundled model's file name.
    /// </summary>
    public const string ModelFileName = "ggml-silero-v5.1.2.bin";

    /// <summary>
    /// The bundled model's SHA-256, as published by ggml-org/whisper-vad on Hugging Face.
    /// </summary>
    public const string ModelSha256 = "29940d98d42b91fbd05ce489f3ecf7c72f0a42f027e4875919a28fb4c04ea2cf";

    private readonly string modelPath;
    private readonly Func<int> threads;
    private readonly Lock gate = new();
    private WhisperVadFactory? factory;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SileroSpeechDetector"/> class.
    /// </summary>
    /// <param name="modelPath">The model file; <see cref="DefaultModelPath"/> is the bundled one.</param>
    /// <param name="threads">The CPU threads of one call.</param>
    public SileroSpeechDetector(string modelPath, Func<int> threads)
    {
        ArgumentException.ThrowIfNullOrEmpty(modelPath);
        ArgumentNullException.ThrowIfNull(threads);
        this.modelPath = modelPath;
        this.threads = threads;
    }

    /// <summary>
    /// Gets where the bundled model is: <c>speech\ggml-silero-v5.1.2.bin</c> next to the app's binaries.
    /// </summary>
    public static string DefaultModelPath => Path.Combine(AppContext.BaseDirectory, "speech", ModelFileName);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SpeechSpan>> DetectAsync(AudioWindow window, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(window);
        cancellationToken.ThrowIfCancellationRequested();
        var processor = GetFactory().CreateBuilder().WithThreads(Math.Max(1, threads())).Build();
        await using (processor.ConfigureAwait(false))
        {
            var spans = new List<SpeechSpan>();
            foreach (var segment in await processor.DetectSpeechAsync(window.Samples, cancellationToken).ConfigureAwait(false))
            {
                if (segment.End > segment.Start)
                {
                    spans.Add(new SpeechSpan(window.Start + segment.Start, window.Start + segment.End));
                }
            }

            return spans;
        }
    }

    /// <summary>
    /// Releases the loaded model. Call it only when no detection is running.
    /// </summary>
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            factory?.Dispose();
            factory = null;
        }
    }

    private WhisperVadFactory GetFactory()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (factory is not null)
            {
                return factory;
            }

            if (!File.Exists(modelPath))
            {
                throw new AiProviderException(AiFailureKind.ModelMissing, WhisperTranscriptionProvider.ProviderId, $"The speech detection model is missing: {modelPath}");
            }

            using (var stream = File.OpenRead(modelPath))
            {
                if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), ModelSha256, StringComparison.Ordinal))
                {
                    throw new AiProviderException(AiFailureKind.ProviderError, WhisperTranscriptionProvider.ProviderId, $"The speech detection model is damaged: {modelPath}");
                }
            }

            factory = WhisperVadFactory.FromPath(modelPath);
            return factory;
        }
    }
}

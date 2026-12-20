using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;
using Whisper.net;

namespace MediaFileClassifier.Infrastructure.AI.Transcription;

/// <summary>
/// Transcribes speech in process with Whisper through Whisper.net (E06-S09-T02, D007), on the CPU runtime for now.
/// The spoken language is detected per window unless the options name it; English and Russian are the languages the
/// app supports (D029), but Whisper's multilingual models detect any.
/// </summary>
/// <remarks>
/// Speech detection comes first (E06-S09-T03): a window without speech gives an empty transcript without running
/// Whisper, which would make up text for music or noise and take minutes doing it. In a window with speech, only the
/// segments that overlap the detected speech are kept, without sound tags such as "(upbeat music)"
/// (<see cref="TranscriptSpeechFilter"/>).
/// </remarks>
/// <remarks>
/// <para>
/// The model is loaded on first use and kept; each call makes its own Whisper state, so calls may run in parallel (up
/// to the AI concurrency), each with <c>threads</c> CPU threads (D870: the logical processors but one, shared by the AI
/// tasks). Which model file is used comes from <c>modelSource</c>; the model catalogue and size choice are E06-S09-T05.
/// </para>
/// </remarks>
public sealed class WhisperTranscriptionProvider : ITranscriptionProvider, IDisposable
{
    /// <summary>
    /// The provider's ID.
    /// </summary>
    public const string ProviderId = ProviderIds.NativeLibrary + ":whisper";

    private static readonly ModelIdentity NotInstalledIdentity = new(ProviderId, "whisper");

    private readonly Func<WhisperModelFile?> modelSource;
    private readonly ISpeechDetector speechDetector;
    private readonly Func<int> threads;
    private readonly TimeProvider time;
    private readonly Lock gate = new();
    private readonly List<LoadedModel> retired = [];
    private LoadedModel? loaded;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="WhisperTranscriptionProvider"/> class.
    /// </summary>
    /// <param name="modelSource">Finds the installed model, or returns <see langword="null"/> when none is.</param>
    /// <param name="speechDetector">Finds the speech in a window before Whisper runs.</param>
    /// <param name="threads">The CPU threads of one call.</param>
    /// <param name="time">Clock for the call's duration.</param>
    public WhisperTranscriptionProvider(Func<WhisperModelFile?> modelSource, ISpeechDetector speechDetector, Func<int> threads, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(modelSource);
        ArgumentNullException.ThrowIfNull(speechDetector);
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(time);
        this.modelSource = modelSource;
        this.speechDetector = speechDetector;
        this.threads = threads;
        this.time = time;
    }

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public string DisplayName => "Whisper (in-process)";

    /// <inheritdoc />
    public AiProviderKind Kind => AiProviderKind.NativeLibrary;

    /// <inheritdoc />
    public ModelIdentity Model => FindModel()?.Model ?? NotInstalledIdentity;

    /// <inheritdoc />
    public bool IsSupportedOnCurrentPlatform => OperatingSystem.IsWindows();

    /// <inheritdoc />
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        if (FindModel() is null)
        {
            return Task.FromResult(new ProviderHealth(
                ProviderHealthStatus.ModelMissing,
                "The Whisper speech model isn't installed. Download it in the model settings.",
                "No Whisper model file was found."));
        }

        try
        {
            Load(acquire: false);
            return Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return Task.FromResult(new ProviderHealth(ProviderHealthStatus.NativeLibraryMissing, "The Whisper runtime couldn't be loaded.", ex.Message));
        }
        catch (Exception ex) when (ex is AiProviderException or WhisperModelLoadException or IOException)
        {
            return Task.FromResult(new ProviderHealth(ProviderHealthStatus.Unhealthy, "The Whisper model couldn't be loaded.", ex.Message));
        }
    }

    /// <inheritdoc />
    public async Task<AiOutput<Transcript>> TranscribeAsync(AudioWindow audio, TranscriptionOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(options);
        var model = Load(acquire: true);
        try
        {
            return await TranscribeCoreAsync(model, audio, options, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Release(model);
        }
    }

    private async Task<AiOutput<Transcript>> TranscribeCoreAsync(LoadedModel model, AudioWindow audio, TranscriptionOptions options, CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        var segments = new List<TranscriptSegment>();
        string? language = null;
        try
        {
            var speech = await speechDetector.DetectAsync(audio, cancellationToken).ConfigureAwait(false);
            if (speech.Count == 0)
            {
                return new AiOutput<Transcript>(new Transcript(string.Empty, options.Language, []), Id, model.File.Model, null, time.GetElapsedTime(started));
            }

            var processor = model.Factory.CreateBuilder()
                .WithThreads(Math.Max(1, threads()))
                .WithLanguage(options.Language ?? "auto")
                .Build();
            await using (processor.ConfigureAwait(false))
            {
                await foreach (var segment in processor.ProcessAsync(audio.Samples, cancellationToken).ConfigureAwait(false))
                {
                    language ??= segment.Language;
                    var text = segment.Text.Trim();
                    if (text.Length > 0)
                    {
                        segments.Add(new TranscriptSegment(audio.Start + segment.Start, audio.Start + segment.End, text));
                    }
                }
            }

            segments = [.. TranscriptSpeechFilter.Keep(segments, speech)];
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or AiProviderException))
        {
            throw new AiProviderException(AiFailureKind.ProviderError, Id, $"Whisper couldn't transcribe the audio: {ex.Message}", innerException: ex);
        }

        var transcript = new Transcript(string.Join(' ', segments.Select(segment => segment.Text)), language ?? options.Language, segments);
        return new AiOutput<Transcript>(transcript, Id, model.File.Model, null, time.GetElapsedTime(started));
    }

    /// <summary>
    /// Releases the loaded model. Call it only when no transcription is running.
    /// </summary>
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            loaded?.Factory.Dispose();
            loaded = null;
            retired.ForEach(model => model.Factory.Dispose());
            retired.Clear();
        }
    }

    // Load failures become provider errors, as the interface promises; a missing model stays ModelMissing.
    private LoadedModel Load(bool acquire)
    {
        try
        {
            return GetLoaded(acquire);
        }
        catch (Exception ex) when (ex is not (AiProviderException or ObjectDisposedException))
        {
            throw new AiProviderException(AiFailureKind.ProviderError, Id, $"The Whisper model couldn't be loaded: {ex.Message}", innerException: ex);
        }
    }

    // A size that was replaced is released as soon as the last call that uses it ends, so switching sizes doesn't keep
    // several models in memory while later calls already run on the new one.
    private void Release(LoadedModel model)
    {
        lock (gate)
        {
            model.Users--;
            if (model.Users == 0 && retired.Remove(model))
            {
                model.Factory.Dispose();
            }
        }
    }

    // Called under the lock.
    private void Retire(LoadedModel model)
    {
        if (model.Users == 0)
        {
            model.Factory.Dispose();
        }
        else
        {
            retired.Add(model);
        }
    }

    private WhisperModelFile? FindModel() => modelSource() is { } file && File.Exists(file.Path) ? file : null;

    private LoadedModel GetLoaded(bool acquire)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            // Looked up under the lock, so a call that resolved an older size can't swap the newer model out again.
            var file = FindModel();
            if (file is null)
            {
                // The model was deleted or no size is in use: the loaded one is released once no call runs.
                if (loaded is not null)
                {
                    Retire(loaded);
                    loaded = null;
                }

                throw new AiProviderException(AiFailureKind.ModelMissing, Id, "The Whisper speech model isn't installed.");
            }

            if (loaded is { } current && current.File == file)
            {
                current.Users += acquire ? 1 : 0;
                return current;
            }

            // A different file (another size chosen) replaces the loaded model. Calls that still use the old one finish
            // on it, and the last of them releases it.
            var factory = WhisperFactory.FromPath(file.Path, new WhisperFactoryOptions { UseGpu = false });
            if (loaded is not null)
            {
                Retire(loaded);
            }

            loaded = new LoadedModel(file, factory) { Users = acquire ? 1 : 0 };
            return loaded;
        }
    }

    private sealed class LoadedModel(WhisperModelFile file, WhisperFactory factory)
    {
        public WhisperModelFile File { get; } = file;

        public WhisperFactory Factory { get; } = factory;

        // Calls using this model, changed under the provider's lock.
        public int Users { get; set; }
    }
}

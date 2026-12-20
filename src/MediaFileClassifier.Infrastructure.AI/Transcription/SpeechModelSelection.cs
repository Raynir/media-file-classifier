using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.AI.Transcription;

/// <summary>
/// Tells which installed Whisper size is in use (E06-S09-T05, D891): the one <see cref="SpeechSettings.Model"/> names.
/// While nothing was chosen yet, the first size that gets installed is chosen (the recommended one if several are).
/// Choosing a size that isn't installed, or deleting the one in use, means no model: there's no silent switch.
/// </summary>
public sealed partial class SpeechModelSelection : IDisposable
{
    private const string ModelRole = "model";

    private readonly IModelCatalog catalog;
    private readonly IModelStore store;
    private readonly Lazy<ISettingsStore> settingsSource;
    private readonly IHardwareInfo? hardware;
    private readonly ILogger logger;
    private readonly object gate = new();
    private WhisperModelFile? cached;
    private readonly SemaphoreSlim autoSelectGate = new(1, 1);
    private bool isFresh;
    private int generation;
    private int inflightGeneration;
    private Task<WhisperModelFile?>? inflight;
    private bool isSubscribed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SpeechModelSelection"/> class.
    /// </summary>
    /// <param name="catalog">The model catalogue.</param>
    /// <param name="store">The model store.</param>
    /// <param name="settings">The settings store, resolved on first use: the settings reach the library session, which reaches the providers.</param>
    /// <param name="hardware">The detected hardware, which decides the recommended size, or <see langword="null"/>.</param>
    /// <param name="logger">Logger, or <see langword="null"/>.</param>
    public SpeechModelSelection(IModelCatalog catalog, IModelStore store, Lazy<ISettingsStore> settings, IHardwareInfo? hardware = null, ILogger<SpeechModelSelection>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(settings);

        this.catalog = catalog;
        this.store = store;
        settingsSource = settings;
        this.hardware = hardware;
        this.logger = logger ?? (ILogger)NullLogger.Instance;
        store.ModelsChanged += OnModelsChanged;
    }

    private ISettingsStore Settings => settingsSource.Value;

    /// <summary>
    /// Gets the model in use, for <see cref="WhisperTranscriptionProvider"/>. It reads the model store the first time and
    /// after the store or the setting changed; otherwise it answers from memory.
    /// </summary>
    /// <returns>The model file, or <see langword="null"/> when no installed size is in use.</returns>
    public WhisperModelFile? Resolve()
    {
        lock (gate)
        {
            if (!isSubscribed)
            {
                Settings.Changed += OnSettingChanged;
                isSubscribed = true;
            }

            if (isFresh)
            {
                return cached;
            }
        }

        // A change already started a refresh on the pool, so this mostly joins one that is nearly done.
        return StartResolve().GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        store.ModelsChanged -= OnModelsChanged;
        if (isSubscribed)
        {
            Settings.Changed -= OnSettingChanged;
        }

        autoSelectGate.Dispose();
    }

    private async Task<WhisperModelFile?> ResolveAsync(CancellationToken cancellationToken)
    {
        var modelId = Settings.Get(SpeechSettings.Model);
        if (modelId.Length == 0)
        {
            modelId = await AutoSelectAsync(cancellationToken).ConfigureAwait(false) ?? string.Empty;
        }

        if (modelId.Length == 0 || catalog.Find(modelId) is not { Purpose: ModelPurpose.Transcription } entry)
        {
            return null;
        }

        var installed = await store.FindAsync(entry.ModelId, entry.Version, entry.DefaultTier, cancellationToken).ConfigureAwait(false);
        return installed is not null && installed.GetFilePaths().TryGetValue(ModelRole, out var path)
            ? new WhisperModelFile(path, new ModelIdentity(WhisperTranscriptionProvider.ProviderId, entry.ModelId, entry.Version, installed.ContentHash))
            : null;
    }

    // Nothing was chosen yet: the recommended size if it is installed, else the first installed one. The choice is stored,
    // so deleting that model later doesn't make another one the choice.
    private async Task<string?> AutoSelectAsync(CancellationToken cancellationToken)
    {
        var installed = await store.GetInstalledAsync(cancellationToken).ConfigureAwait(false);
        var candidates = catalog.Entries
            .Where(entry => entry.Purpose == ModelPurpose.Transcription
                && installed.Any(model => model.ModelId == entry.ModelId && model.Version == entry.Version && model.TierId == entry.DefaultTier))
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        var recommended = SpeechModels.RecommendedFor(hardware?.Profile.TotalMemoryBytes ?? long.MaxValue);
        var chosen = candidates.FirstOrDefault(entry => entry.ModelId == recommended) ?? candidates[0];
        try
        {
            Settings.SetValue(SpeechSettings.Model, chosen.ModelId);
            LogAutoSelected(chosen.ModelId);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
        {
            LogAutoSelectFailed(ex, chosen.ModelId);
        }

        return chosen.ModelId;
    }

    // Resolves once per generation: callers that arrive while it runs share it. The result is kept only if nothing
    // changed meanwhile.
    private Task<WhisperModelFile?> StartResolve()
    {
        lock (gate)
        {
            if (inflight is not null && inflightGeneration == generation)
            {
                return inflight;
            }

            var startGeneration = generation;
            inflightGeneration = startGeneration;
            inflight = Task.Run(() => ResolveAndKeepAsync(startGeneration));
            return inflight;
        }
    }

    private async Task<WhisperModelFile?> ResolveAndKeepAsync(int startGeneration)
    {
        await autoSelectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var file = await ResolveAsync(CancellationToken.None).ConfigureAwait(false);
            lock (gate)
            {
                if (generation == startGeneration)
                {
                    cached = file;
                    isFresh = true;
                }
            }

            return file;
        }
        finally
        {
            autoSelectGate.Release();
        }
    }

    // Something changed: refresh in the background so the next Resolve() usually finds the answer ready (and the
    // first one after a Use click doesn't read the store on the UI thread).
    private void Invalidate()
    {
        lock (gate)
        {
            isFresh = false;
            generation++;
        }

        _ = StartResolve().ContinueWith(
            task => LogBackgroundResolveFailed(task.Exception!.GetBaseException()),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void OnModelsChanged(object? sender, EventArgs e) => Invalidate();

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting == SpeechSettings.Model)
        {
            Invalidate();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing the speech model choice failed")]
    private partial void LogBackgroundResolveFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "No speech model was chosen, so {ModelId} is used")]
    private partial void LogAutoSelected(string modelId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Choosing the speech model {ModelId} failed")]
    private partial void LogAutoSelectFailed(Exception exception, string modelId);
}

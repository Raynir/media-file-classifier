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
        int startGeneration;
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

            startGeneration = generation;
        }

        // The store reads manifests asynchronously and the provider asks synchronously, so this runs on the pool.
        var file = Task.Run(async () =>
        {
            await autoSelectGate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await ResolveAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                autoSelectGate.Release();
            }
        }).GetAwaiter().GetResult();
        lock (gate)
        {
            // A change while the store was read makes this result stale: return it, but don't keep it as fresh.
            if (generation == startGeneration)
            {
                cached = file;
                isFresh = true;
            }

            return file;
        }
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

    private void Invalidate()
    {
        lock (gate)
        {
            isFresh = false;
            generation++;
        }
    }

    private void OnModelsChanged(object? sender, EventArgs e)
    {
        Invalidate();
        if (Settings.Get(SpeechSettings.Model).Length == 0)
        {
            // Lets the settings page show the first installed size as in use without waiting for a transcription.
            _ = Task.Run(RefreshInBackgroundAsync);
        }
    }

    private async Task RefreshInBackgroundAsync()
    {
        try
        {
            await autoSelectGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await ResolveAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                autoSelectGate.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            LogBackgroundResolveFailed(ex);
        }
    }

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

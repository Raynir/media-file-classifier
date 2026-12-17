using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;

namespace MediaFileClassifier.UseCases.Models;

/// <summary>
/// Picks the model tier to download from the hardware (E19-S03-T04): the tier that suits the execution provider the
/// app will run on, so a CPU-only computer gets the CPU tier and a computer with a suitable graphics card gets the GPU
/// tier, without the user choosing. The setup wizard's hardware step and the first-use download (the model banner and
/// its consent) both use it.
/// </summary>
/// <param name="providers">The detected execution provider, or <see langword="null"/> where the app runs without AI.</param>
/// <param name="overrides">The hardware settings' overrides, or <see langword="null"/> for none.</param>
public sealed class ModelTierAdvisor(IExecutionProviderStatus? providers = null, IHardwareOverrides? overrides = null)
{
    /// <summary>
    /// Gets the execution provider models will run on: the one chosen in the hardware settings, else the detected one,
    /// else the CPU. Reading the detected provider may load the native runtime, so call it off the UI thread.
    /// </summary>
    public ExecutionProvider Provider => overrides?.ExecutionProvider ?? providers?.Detected ?? ExecutionProvider.Cpu;

    /// <summary>
    /// Gets the tier of a model that suits an execution provider: the default tier if it suits, else the first tier
    /// in catalogue order that does, else the default tier.
    /// </summary>
    /// <param name="entry">The catalogue model.</param>
    /// <param name="provider">The execution provider.</param>
    /// <returns>The recommended tier.</returns>
    public static ModelTier Recommend(ModelCatalogEntry entry, ExecutionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var preferred = entry.Default;
        return preferred.Suits(provider) ? preferred : entry.Tiers.FirstOrDefault(tier => tier.Suits(provider)) ?? preferred;
    }

    /// <summary>
    /// Gets whether a tier can run on an execution provider: a tier meant for a GPU can't run on the CPU (D289).
    /// </summary>
    /// <param name="tier">The tier.</param>
    /// <param name="provider">The execution provider.</param>
    /// <returns><c>true</c> if the tier can run there.</returns>
    public static bool CanRun(ModelTier tier, ExecutionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(tier);
        return tier.PreferredExecutionProvider == ExecutionProvider.Cpu || provider != ExecutionProvider.Cpu;
    }

    /// <summary>
    /// Gets the tier the first-use download gets when no tier was named: the embedding tier chosen in the hardware
    /// settings if the catalogue has it, else the tier recommended for <paramref name="provider"/>.
    /// </summary>
    /// <param name="entry">The catalogue model.</param>
    /// <param name="provider">The execution provider.</param>
    /// <returns>The tier to download.</returns>
    public ModelTier ChooseDownload(ModelCatalogEntry entry, ExecutionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // The tier setting is the embedding model's (D297); other models share tier IDs only by chance.
        if (entry.Purpose == ModelPurpose.Embedding
            && overrides?.TierId is { } chosen
            && entry.Tiers.FirstOrDefault(tier => string.Equals(tier.TierId, chosen, StringComparison.Ordinal)) is { } configured)
        {
            return configured;
        }

        return Recommend(entry, provider);
    }

    /// <summary>
    /// Gets the tier the first-use download gets when no tier was named, reading the execution provider on the thread
    /// pool.
    /// </summary>
    /// <param name="entry">The catalogue model.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tier to download.</returns>
    public async Task<ModelTier> ChooseDownloadAsync(ModelCatalogEntry entry, CancellationToken cancellationToken)
    {
        var provider = await GetProviderAsync(cancellationToken).ConfigureAwait(false);
        return ChooseDownload(entry, provider);
    }

    /// <summary>
    /// Reads <see cref="Provider"/> on the thread pool, since the first read loads the native runtime.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The execution provider.</returns>
    public Task<ExecutionProvider> GetProviderAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Provider, cancellationToken);
}

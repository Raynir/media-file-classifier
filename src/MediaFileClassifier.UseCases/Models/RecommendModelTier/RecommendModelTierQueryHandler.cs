using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediatR;

namespace MediaFileClassifier.UseCases.Models.RecommendModelTier;

/// <summary>
/// Handles <see cref="RecommendModelTierQuery"/>.
/// </summary>
/// <param name="catalog">The model catalogue.</param>
/// <param name="store">The model store.</param>
/// <param name="advisor">Picks the tier from the hardware.</param>
/// <param name="providers">The detected graphics adapter, or <see langword="null"/> where the app runs without AI.</param>
/// <param name="hardware">The detected processors and memory, or <see langword="null"/> when not available.</param>
/// <param name="overrides">The hardware settings' overrides, or <see langword="null"/> for none.</param>
public sealed class RecommendModelTierQueryHandler(
    IModelCatalog catalog,
    IModelStore store,
    ModelTierAdvisor advisor,
    IExecutionProviderStatus? providers = null,
    IHardwareInfo? hardware = null,
    IHardwareOverrides? overrides = null) : IRequestHandler<RecommendModelTierQuery, TierRecommendation?>
{
    /// <inheritdoc />
    public async Task<TierRecommendation?> Handle(RecommendModelTierQuery request, CancellationToken cancellationToken)
    {
        if (catalog.GetDefault(ModelPurpose.Embedding) is not { } entry)
        {
            return null;
        }

        var provider = await advisor.GetProviderAsync(cancellationToken).ConfigureAwait(false);
        var installed = await store.FindTiersAsync(entry.ModelId, entry.Version, cancellationToken).ConfigureAwait(false);
        var installedIds = installed.Select(tier => tier.TierId).ToHashSet(StringComparer.Ordinal);
        var recommended = ModelTierAdvisor.Recommend(entry, provider);
        var tiers = entry.Tiers
            .Select(tier => new TierOption(
                tier.TierId,
                tier.DisplayName,
                tier.Size,
                tier.TierId == recommended.TierId,
                ModelTierAdvisor.CanRun(tier, provider),
                installedIds.Contains(tier.TierId)))
            .ToList();
        var configured = overrides?.TierId is { } chosen && tiers.Any(tier => tier.TierId == chosen) ? chosen : null;
        var profile = hardware?.Profile is { LogicalProcessorCount: > 0 } detected ? detected : null;
        return new TierRecommendation(provider, providers?.Gpu, profile, recommended.TierId, configured, tiers);
    }
}

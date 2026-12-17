using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediatR;

namespace MediaFileClassifier.UseCases.Models.RecommendModelTier;

/// <summary>
/// Gets the hardware and the recommended tier of the embedding model, as the setup wizard's hardware step shows them
/// (E19-S03-T04, D845).
/// </summary>
public sealed record RecommendModelTierQuery : IRequest<TierRecommendation?>;

/// <summary>
/// The hardware and the tiers of the embedding model, with the one that suits the hardware.
/// </summary>
/// <param name="Provider">The execution provider models will run on.</param>
/// <param name="Gpu">The graphics adapter GPU providers run on, or <see langword="null"/> when none qualifies.</param>
/// <param name="Hardware">The detected processors and memory, or <see langword="null"/> when they couldn't be read.</param>
/// <param name="RecommendedTierId">The tier that suits <paramref name="Provider"/>.</param>
/// <param name="ConfiguredTierId">The tier chosen in the hardware settings, or <see langword="null"/> for Automatic.</param>
/// <param name="Tiers">Every catalogue tier, in catalogue order.</param>
public sealed record TierRecommendation(
    ExecutionProvider Provider,
    GpuInfo? Gpu,
    HardwareProfile? Hardware,
    string RecommendedTierId,
    string? ConfiguredTierId,
    IReadOnlyList<TierOption> Tiers);

/// <summary>
/// One tier of the embedding model, as a choice on the hardware step.
/// </summary>
/// <param name="TierId">Tier ID, e.g. <c>compact</c>.</param>
/// <param name="DisplayName">Tier name.</param>
/// <param name="Size">Download size in bytes.</param>
/// <param name="IsRecommended">Whether it suits the execution provider.</param>
/// <param name="CanRun">Whether it can run here: a tier meant for a GPU can't run on the CPU.</param>
/// <param name="IsInstalled">Whether it's installed.</param>
public sealed record TierOption(string TierId, string DisplayName, long Size, bool IsRecommended, bool CanRun, bool IsInstalled);

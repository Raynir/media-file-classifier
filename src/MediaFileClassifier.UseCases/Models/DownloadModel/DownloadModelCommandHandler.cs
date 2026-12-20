using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediatR;

namespace MediaFileClassifier.UseCases.Models.DownloadModel;

/// <summary>
/// Handles <see cref="DownloadModelCommand"/>.
/// </summary>
/// <param name="catalog">The model catalogue.</param>
/// <param name="downloader">The model downloader.</param>
/// <param name="activity">Counts the downloads under way, for the update restart (E19-S05-T02).</param>
/// <param name="advisor">Picks the tier from the hardware (E19-S03-T04), or <see langword="null"/> for the catalogue's default tier.</param>
public sealed class DownloadModelCommandHandler(IModelCatalog catalog, IModelDownloader downloader, ModelDownloadActivity? activity = null, ModelTierAdvisor? advisor = null) : IRequestHandler<DownloadModelCommand, InstalledModel>
{
    /// <inheritdoc />
    public async Task<InstalledModel> Handle(DownloadModelCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entry = (request.ModelId is not null ? catalog.Find(request.ModelId) : catalog.GetDefault(request.Purpose))
            ?? throw new InvalidOperationException($"The model catalogue has no {request.Purpose} model.");
        if (entry.Purpose != request.Purpose)
        {
            throw new InvalidOperationException($"The model {entry.ModelId} is a {entry.Purpose} model, not a {request.Purpose} model.");
        }
        var tier = request.TierId is not null ? entry.GetTier(request.TierId)
            : advisor is not null ? await advisor.ChooseDownloadAsync(entry, cancellationToken).ConfigureAwait(false)
            : entry.Default;
        using (activity?.Begin())
        {
            return await downloader.DownloadAsync(entry, tier.TierId, request.Progress, cancellationToken).ConfigureAwait(false);
        }
    }
}

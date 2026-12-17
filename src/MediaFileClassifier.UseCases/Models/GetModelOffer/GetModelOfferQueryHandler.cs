using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediatR;

namespace MediaFileClassifier.UseCases.Models.GetModelOffer;

/// <summary>
/// Handles <see cref="GetModelOfferQuery"/>.
/// </summary>
/// <param name="catalog">The model catalogue.</param>
/// <param name="availability">Which models are installed.</param>
/// <param name="advisor">Picks the tier from the hardware (E19-S03-T04), or <see langword="null"/> for the catalogue's default tier.</param>
public sealed class GetModelOfferQueryHandler(IModelCatalog catalog, IModelAvailability availability, ModelTierAdvisor? advisor = null) : IRequestHandler<GetModelOfferQuery, ModelOffer?>
{
    /// <inheritdoc />
    public async Task<ModelOffer?> Handle(GetModelOfferQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (catalog.GetDefault(request.Purpose) is not { } entry)
        {
            return null;
        }

        var installed = await availability.IsInstalledAsync(request.Purpose, cancellationToken).ConfigureAwait(false);
        var tier = advisor is null ? entry.Default : await advisor.ChooseDownloadAsync(entry, cancellationToken).ConfigureAwait(false);
        return new ModelOffer(entry.DisplayName, tier.Size, entry.License, entry.LicenseUrl, entry.Source, installed);
    }
}

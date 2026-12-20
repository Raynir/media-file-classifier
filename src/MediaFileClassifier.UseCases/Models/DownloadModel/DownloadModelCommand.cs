using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediatR;

namespace MediaFileClassifier.UseCases.Models.DownloadModel;

/// <summary>
/// Downloads a tier of the catalogue's model for a purpose into the model store (E06-S12). The user has
/// already agreed to its size and license.
/// </summary>
/// <param name="Purpose">The purpose.</param>
/// <param name="Progress">Receives progress, or <see langword="null"/>.</param>
public sealed record DownloadModelCommand(ModelPurpose Purpose, IProgress<ModelDownloadProgress>? Progress) : IRequest<InstalledModel>
{
    /// <summary>
    /// Gets the tier to download, e.g. <c>compact</c> from the model management page (E17-S08-T01), or
    /// <see langword="null"/> for the tier that suits the hardware (E19-S03-T04).
    /// </summary>
    public string? TierId { get; init; }

    /// <summary>
    /// Gets the ID of the catalogue entry to download, when the purpose has several (the Whisper sizes, the describers);
    /// <see langword="null"/> for the purpose's default entry.
    /// </summary>
    public string? ModelId { get; init; }
}

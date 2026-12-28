using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediatR;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// Published when items need a sidecar at their place although their metadata didn't change, so the edit history doesn't
/// name them: a RAW file was paired with a picture, or a file was moved or renamed outside the app (E07-S10-T03).
/// </summary>
/// <param name="ItemIds">The items.</param>
public sealed record SidecarsNeeded(IReadOnlyList<Id<MediaItem>> ItemIds) : INotification;

using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// Published after sidecars were written, or couldn't be (E07-S10-T03).
/// </summary>
/// <param name="Library">The library.</param>
/// <param name="Folders">What happened, one entry per folder with something to tell.</param>
public sealed record SidecarsSynchronized(IOpenLibrary Library, IReadOnlyList<SidecarTally> Folders) : INotification;

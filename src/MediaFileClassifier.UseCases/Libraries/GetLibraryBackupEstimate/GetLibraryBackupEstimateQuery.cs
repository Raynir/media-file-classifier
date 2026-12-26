using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediatR;

namespace MediaFileClassifier.UseCases.Libraries.GetLibraryBackupEstimate;

/// <summary>
/// How big a backup of the open library would be (E02-S09). <see langword="null"/> when no library is open.
/// </summary>
public sealed record GetLibraryBackupEstimateQuery : IRequest<LibraryBackupEstimate?>;

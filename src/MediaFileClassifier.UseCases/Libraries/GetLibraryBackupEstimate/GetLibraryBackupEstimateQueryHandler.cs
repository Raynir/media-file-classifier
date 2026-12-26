using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediatR;

namespace MediaFileClassifier.UseCases.Libraries.GetLibraryBackupEstimate;

/// <summary>
/// Handles <see cref="GetLibraryBackupEstimateQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="files">Counts the parts.</param>
public sealed class GetLibraryBackupEstimateQueryHandler(ILibrarySession session, ILibraryBackupFiles files) : IRequestHandler<GetLibraryBackupEstimateQuery, LibraryBackupEstimate?>
{
    /// <inheritdoc />
    public async Task<LibraryBackupEstimate?> Handle(GetLibraryBackupEstimateQuery request, CancellationToken cancellationToken) =>
        session.Current is { } library ? await files.EstimateAsync(library, cancellationToken).ConfigureAwait(false) : null;
}

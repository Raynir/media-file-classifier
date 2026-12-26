using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediatR;

namespace MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

/// <summary>
/// Tells whether the drive or network share of a backup folder is there (MFC-368). The folder itself may be missing.
/// </summary>
/// <param name="Folder">The backup folder.</param>
public sealed record IsBackupDriveConnectedQuery(string Folder) : IRequest<bool>;

/// <summary>
/// Handles <see cref="IsBackupDriveConnectedQuery"/>.
/// </summary>
/// <param name="files">Looks for the drive.</param>
public sealed class IsBackupDriveConnectedQueryHandler(ILibraryBackupFiles files) : IRequestHandler<IsBackupDriveConnectedQuery, bool>
{
    /// <inheritdoc />
    public Task<bool> Handle(IsBackupDriveConnectedQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return files.IsDriveConnectedAsync(request.Folder, cancellationToken);
    }
}

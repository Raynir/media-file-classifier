using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediatR;

namespace MediaFileClassifier.UseCases.Maintenance.RestoreBackup;

/// <summary>
/// Restores a backup over the open library's damaged database, after the integrity check found it damaged
/// (E02-S06-T03). It is <see cref="RestoreLibraryFromBackupCommand"/> for the backup the check offered.
/// </summary>
/// <param name="Backup">The backup, from <see cref="CheckIntegrity.IntegrityReport.Backup"/>.</param>
public sealed record RestoreIntegrityBackupCommand(LibraryBackup Backup) : IRequest<RestoreLibraryResult>;

/// <summary>
/// Handles <see cref="RestoreIntegrityBackupCommand"/>.
/// </summary>
/// <param name="sender">Restores the backup.</param>
public sealed class RestoreIntegrityBackupCommandHandler(ISender sender) : IRequestHandler<RestoreIntegrityBackupCommand, RestoreLibraryResult>
{
    /// <inheritdoc />
    public Task<RestoreLibraryResult> Handle(RestoreIntegrityBackupCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return sender.Send(new RestoreLibraryFromBackupCommand(request.Backup.Path), cancellationToken);
    }
}

using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediatR;

namespace MediaFileClassifier.UseCases.Libraries.GetLibraryBackupFiles;

/// <summary>
/// Lists the <c>.mfcbackup</c> files directly in a folder, newest first, from their info parts (MFC-362). Damaged files
/// aren't listed; backups of a newer version are, when their info part can be read.
/// </summary>
/// <param name="Folder">The folder.</param>
/// <param name="LibraryId">Only the backups of this library (D1015), or <c>null</c> for all.</param>
public sealed record GetLibraryBackupFilesQuery(string Folder, Id<Library>? LibraryId = null) : IRequest<LibraryBackupFileList>;

/// <summary>
/// The backups in a folder.
/// </summary>
/// <param name="FolderFound"><c>false</c> when the folder can't be read, e.g. its drive isn't connected.</param>
/// <param name="Backups">The backups, newest first.</param>
public sealed record LibraryBackupFileList(bool FolderFound, IReadOnlyList<LibraryBackupFile> Backups);

/// <summary>
/// Handles <see cref="GetLibraryBackupFilesQuery"/>.
/// </summary>
/// <param name="files">Reads the backups.</param>
public sealed class GetLibraryBackupFilesQueryHandler(ILibraryBackupFiles files) : IRequestHandler<GetLibraryBackupFilesQuery, LibraryBackupFileList>
{
    /// <inheritdoc />
    public async Task<LibraryBackupFileList> Handle(GetLibraryBackupFilesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var backups = await files.ListAsync(request.Folder, request.LibraryId, cancellationToken).ConfigureAwait(false);
        return new LibraryBackupFileList(backups is not null, backups ?? []);
    }
}

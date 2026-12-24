using System.Collections.Concurrent;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediatR;

namespace MediaFileClassifier.UseCases.Libraries.BackUpLibrary;

/// <summary>
/// Handles <see cref="BackUpLibraryCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="files">Writes the backup.</param>
/// <param name="work">Told about the backup, which ends when the library closes.</param>
public sealed class BackUpLibraryCommandHandler(ILibrarySession session, ILibraryBackupFiles files, LibraryWorkRegistry work) : IRequestHandler<BackUpLibraryCommand, BackUpLibraryResult>
{
    /// <summary>
    /// The libraries being backed up: a second backup would remove the first one's temporary files.
    /// </summary>
    private static readonly ConcurrentDictionary<Id<Library>, byte> Running = new();

    /// <summary>
    /// Jobs a restore mustn't start again (D981): both need a file or a request that is gone by then.
    /// </summary>
    private static readonly string[] LeftOutJobs = [PackageImportJobs.Job, PackageExportJobs.Job];

    /// <inheritdoc />
    public async Task<BackUpLibraryResult> Handle(BackUpLibraryCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Folder);

        if (session.Current is not { } library)
        {
            return new BackUpLibraryResult(null, BackUpLibraryFailure.NoLibrary);
        }

        if (!Running.TryAdd(library.Library.Id, 0))
        {
            return new BackUpLibraryResult(null, BackUpLibraryFailure.AlreadyRunning);
        }

        using var running = work.Begin(library, LibraryWorkKind.Backup, cancellationToken);
        try
        {
            var options = new LibraryBackupOptions(request.Folder, request.IncludeThumbnails, request.IsAutomatic, LeftOutJobs);
            return new BackUpLibraryResult(await files.WriteAsync(library, options, request.Progress, running.Token).ConfigureAwait(false));
        }
        catch (LibraryBackupException exception)
        {
            var failure = exception.Problem switch
            {
                LibraryBackupProblem.FolderNotFound => BackUpLibraryFailure.FolderNotFound,
                LibraryBackupProblem.NotWritable => BackUpLibraryFailure.NotWritable,
                LibraryBackupProblem.NoSpace => BackUpLibraryFailure.NoSpace,
                LibraryBackupProblem.CheckFailed => BackUpLibraryFailure.CheckFailed,
                _ => BackUpLibraryFailure.Other,
            };
            return new BackUpLibraryResult(null, failure, exception.MissingBytes);
        }
        finally
        {
            Running.TryRemove(library.Library.Id, out _);
        }
    }
}

using System.IO.Compression;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// Library backups as ZIP files (D1013); the format is in <c>docs/library-backup-format.md</c>. The file work is
/// synchronous, on a thread-pool thread.
/// </summary>
/// <param name="store">Prepares and checks the database copy, and names write problems.</param>
/// <param name="timeProvider">Clock.</param>
/// <param name="logger">Logger.</param>
internal sealed partial class LibraryBackupFiles(ILibraryStore store, TimeProvider timeProvider, ILogger<LibraryBackupFiles> logger) : ILibraryBackupFiles
{
    private const int BufferSize = 1 << 20;

    /// <summary>
    /// Gets or sets how the free space of a folder's drive is read, which tests replace.
    /// </summary>
    internal Func<string, long?> FreeSpace { get; set; } = LibraryMaintenance.AvailableDiskBytes;

    /// <inheritdoc />
    public Task<LibraryBackupFile> WriteAsync(
        IOpenLibrary library,
        LibraryBackupOptions options,
        IProgress<LibraryBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Folder);

        return Task.Run(() => WriteCoreAsync(library, options, progress, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<LibraryBackupFile>?> ListAsync(string folder, Id<Library>? libraryId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        return Task.Run(() => List(folder, libraryId, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<LibraryBackupReading> ReadInfoAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return Task.Run(
            () =>
            {
                using var stream = OpenBackup(path);
                return LibraryBackupReader.ReadInfo(stream);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<LibraryBackupReading> CheckAsync(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return Task.Run(
            () =>
            {
                using var stream = OpenBackup(path);
                return LibraryBackupReader.ReadAll(stream, _ => null, progress, cancellationToken);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<LibraryBackupReading> ExtractAsync(
        string path,
        string destinationDirectory,
        IProgress<double>? progress = null,
        Func<string, bool>? skip = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        return Task.Run(
            () =>
            {
                var destination = Path.GetFullPath(destinationDirectory);
                using var stream = OpenBackup(path);
                Directory.CreateDirectory(destination);
                return LibraryBackupReader.ReadAll(stream, entry => skip?.Invoke(entry) == true ? null : CreateLibraryFile(destination, entry), progress, cancellationToken);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<long> MeasureAsync(string path, Func<string, bool>? skip = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return Task.Run(
            () =>
            {
                using var stream = OpenBackup(path);
                try
                {
                    using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                    return archive.Entries
                        .Where(entry => LibraryBackupNames.IsLibraryFile(entry.FullName) && skip?.Invoke(entry.FullName) != true)
                        .Sum(entry => entry.Length);
                }
                catch (InvalidDataException)
                {
                    return 0;
                }
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<LibraryBackupEstimate> EstimateAsync(IOpenLibrary library, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);

        return Task.Run(
            async () =>
            {
                var space = await library.Maintenance.GetSpaceAsync(cancellationToken).ConfigureAwait(false);
                var layout = library.Layout;
                var pictures = new[] { layout.CoversDirectory, layout.SearchImagesDirectory }
                    .Sum(directory => ListFolder(directory, folder => folder.EnumerateFiles().Where(file => LibraryBackupNames.IsPicture(file.Name)))
                        .Sum(file => file.Length));
                var thumbnails = FindThumbnails(layout, cancellationToken).Sum(thumbnail => thumbnail.Length);
                return new LibraryBackupEstimate(space.FileBytes - space.FreeBytes, pictures, thumbnails);
            },
            cancellationToken);
    }

    // Other programs may read the backup meanwhile, but not change it.
    private static FileStream OpenBackup(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);

    // Only files a library folder has: parts a later version adds are checked but not unpacked, and no name leads elsewhere.
    private static FileStream? CreateLibraryFile(string directory, string entry)
    {
        if (!LibraryBackupNames.IsLibraryFile(entry))
        {
            return null;
        }

        var path = Path.Combine([directory, .. entry.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    private IReadOnlyList<LibraryBackupFile>? List(string folder, Id<Library>? libraryId, CancellationToken cancellationToken)
    {
        List<FileInfo> files;
        try
        {
            files = [.. new DirectoryInfo(folder)
                .EnumerateFiles("*" + LibraryBackupFormat.Extension)
                .Where(file => file.Extension.Equals(LibraryBackupFormat.Extension, StringComparison.OrdinalIgnoreCase))];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogFolderNotRead(exception, folder);
            return null;
        }

        var backups = new List<LibraryBackupFile>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var stream = OpenBackup(file.FullName);
                var reading = LibraryBackupReader.ReadInfo(stream);
                if (reading.State is not (LibraryBackupState.Ok or LibraryBackupState.NewerVersion) || reading.Info is null)
                {
                    LogNotListed(file.FullName, reading.State, reading.Problem);
                }
                else if (libraryId is null || reading.Info.LibraryId == libraryId)
                {
                    backups.Add(new LibraryBackupFile(file.FullName, stream.Length, reading.Info));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Deleted meanwhile, or in use by another program: the others are still listed.
                LogNotRead(exception, file.FullName);
            }
        }

        return [.. backups.OrderByDescending(backup => backup.Info.CreatedAt).ThenByDescending(backup => backup.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <inheritdoc />
    public Task<bool> DeleteAutomaticAsync(string path, Id<Library> libraryId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return Task.Run(() => DeleteAutomatic(path, libraryId), cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> IsDriveConnectedAsync(string folder, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        return Task.Run(() => Path.GetPathRoot(Path.GetFullPath(folder)) is { Length: > 0 } root && Directory.Exists(root), cancellationToken);
    }

    private bool DeleteAutomatic(string path, Id<Library> libraryId)
    {
        try
        {
            // Held open while it's deleted, so what is deleted is what was read.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 0);
            var reading = LibraryBackupReader.ReadInfo(stream);
            if (reading is not { State: LibraryBackupState.Ok, Info.IsAutomatic: true } || reading.Info.LibraryId != libraryId)
            {
                LogKept(path, reading.State);
                return false;
            }

            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotDeleted(exception, path);
            return false;
        }

        LogDeleted(path);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted the older automatic backup {Path}")]
    private partial void LogDeleted(string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Didn't delete {Path}: it isn't an automatic backup of this library any more ({State})")]
    private partial void LogKept(string path, LibraryBackupState state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the older automatic backup {Path}")]
    private partial void LogNotDeleted(Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backed up library {Directory} to {BackupPath}: {Items} items, {Bytes} bytes")]
    private partial void LogWritten(string directory, string backupPath, int items, long bytes);

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't back up library {Directory} to {Folder}: {Problem}")]
    private partial void LogFailed(Exception exception, string directory, string folder, LibraryBackupProblem problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Left {Path} out of the backup, because it couldn't be read")]
    private partial void LogPictureSkipped(Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't remove the temporary backup file {Path}")]
    private partial void LogNotRemoved(Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read the backup folder {Folder}")]
    private partial void LogFolderNotRead(Exception exception, string folder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read the backup {Path}")]
    private partial void LogNotRead(Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path} isn't listed as a backup: {State}. {Problem}")]
    private partial void LogNotListed(string path, LibraryBackupState state, string? problem);
}

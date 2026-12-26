using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// Restoring library backups. The file work is synchronous, on a thread-pool thread. The backup is unpacked and checked
/// first, on the library's own drive, so the library is replaced by renaming only (<see cref="LibraryReplacement"/>).
/// </summary>
/// <param name="backups">Reads <c>.mfcbackup</c> files.</param>
/// <param name="store">Checks databases, and names write problems.</param>
/// <param name="timeProvider">Clock.</param>
/// <param name="logger">Logger.</param>
internal sealed partial class LibraryRestoreFiles(
    ILibraryBackupFiles backups,
    ILibraryStore store,
    TimeProvider timeProvider,
    ILogger<LibraryRestoreFiles> logger) : ILibraryRestoreFiles
{
    private const int BufferSize = 1 << 20;

    private static readonly string[] PictureFolders = [LibraryLayout.CoversFolderName, LibraryLayout.SearchImagesFolderName];

    /// <summary>
    /// Gets or sets how the free space of a folder's drive is read, which tests replace.
    /// </summary>
    internal Func<string, long?> FreeSpace { get; set; } = LibraryMaintenance.AvailableDiskBytes;

    /// <summary>
    /// Gets or sets how the file system of a folder's drive is read, which tests replace.
    /// </summary>
    internal Func<string, string?> FileSystem { get; set; } = ReadFileSystem;

    /// <summary>
    /// Gets or sets the largest file FAT32 holds, which tests make smaller.
    /// </summary>
    internal long MaxFat32FileBytes { get; set; } = uint.MaxValue;

    /// <summary>
    /// Gets or sets how to find out whether a file can still be read, which tests replace.
    /// </summary>
    internal Func<string, bool> CanRead { get; set; } = TryReadStart;

    /// <summary>
    /// Gets or sets what runs before each change to the library's files, where tests stop a restore.
    /// </summary>
    internal Action? BeforeStep { get; set; }

    /// <inheritdoc />
    public Task<RestoreSource> IdentifyAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return Task.Run(async () => (await ReadSourceAsync(path, cancellationToken).ConfigureAwait(false)).Source, cancellationToken);
    }

    /// <inheritdoc />
    public Task<RestoreSource> InspectAsync(string path, LibraryLayout? library, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return Task.Run(
            async () =>
            {
                var file = await ReadSourceAsync(path, cancellationToken).ConfigureAwait(false);
                var source = file.Source;
                if (source.State != RestoreSourceState.Ok)
                {
                    return source;
                }

                if (file.IsArchive)
                {
                    var reading = await backups.CheckAsync(path, progress, cancellationToken).ConfigureAwait(false);
                    if (reading.State != LibraryBackupState.Ok)
                    {
                        return source with { State = ToSourceState(reading.State), Problem = reading.Problem };
                    }
                }
                else if (await store.CheckBackupAsync(path, cancellationToken).ConfigureAwait(false) is { IsOk: false } check)
                {
                    return source with
                    {
                        State = check.CouldNotRun ? RestoreSourceState.NotReadable : RestoreSourceState.Damaged,
                        Problem = string.Join(" | ", check.Problems.Take(5)),
                    };
                }

                return source with
                {
                    RequiredBytes = await MeasureAsync(file, library, cancellationToken).ConfigureAwait(false),
                    FreeBytes = library is null ? null : FreeSpace(library.RootDirectory),
                };
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<PreparedRestore> PrepareAsync(
        string path,
        LibraryLayout library,
        Id<Library> libraryId,
        IReadOnlyList<string> leaveOutUnfinishedJobs,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(leaveOutUnfinishedJobs);

        return Task.Run(
            async () =>
            {
                var file = await IdentifyToRestoreAsync(path, cancellationToken).ConfigureAwait(false);
                if (file.Source.LibraryId != libraryId)
                {
                    throw new LibraryRestoreException(LibraryRestoreProblem.OtherLibrary, $"{path} is a backup of another library.") { LibraryName = file.Source.LibraryName };
                }

                var name = LibraryStore.NewRestoringFolder();
                var folder = Path.Combine(library.BackupsDirectory, name);
                try
                {
                    await UnpackAsync(file, folder, library, leaveOutUnfinishedJobs, progress, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    RestoreFolders.TryDelete(folder, logger);
                    throw;
                }

                return new PreparedRestore(library, name, file.IsArchive || file.PicturesFolder is not null, file.Source.CreatedAt ?? timeProvider.GetUtcNow());
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<KeptLibraryData> ReplaceAsync(PreparedRestore prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        return Task.Run(async () =>
        {
            var library = prepared.Library;
            var folder = Path.Combine(library.BackupsDirectory, prepared.Folder);
            using var heldLock = LibraryLock.Acquire(library, timeProvider.GetUtcNow());
            if (!prepared.HasPictures)
            {
                // The backup may name covers that are still there. They are copied, so the kept data has them all.
                CopyPictures(library.RootDirectory, folder, CancellationToken.None);
            }

            var kept = await SwapAsync(library, prepared.Folder, new RestoreInfo(prepared.CreatedAt)).ConfigureAwait(false);
            AddThumbnails(folder, library);
            RestoreFolders.TryDelete(folder, logger);
            LogReplaced(library.RootDirectory, prepared.CreatedAt, kept.Id);
            return kept;
        });
    }

    /// <inheritdoc />
    public Task<KeptLibraryData> UndoAsync(LibraryLayout library, KeptLibraryData kept)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(kept);

        return Task.Run(async () =>
        {
            using var heldLock = LibraryLock.Acquire(library, timeProvider.GetUtcNow());
            var replaced = await SwapAsync(library, kept.Id, new RestoreInfo(RestoredBackupAt: null)).ConfigureAwait(false);
            LogUndone(library.RootDirectory, kept.Id, replaced.Id);
            return replaced;
        });
    }

    /// <inheritdoc />
    public Task PutBackAsync(LibraryLayout library, KeptLibraryData replaced, KeptLibraryData? returnTo = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(replaced);

        return Task.Run(async () =>
        {
            using var heldLock = LibraryLock.Acquire(library, timeProvider.GetUtcNow());
            var target = returnTo?.Id ?? LibraryStore.NewRestoringFolder();
            await new LibraryReplacement(library, logger) { BeforeStep = BeforeStep }.SwapAsync(replaced.Id, target, withPictures: true, finishAfterCrash: true).ConfigureAwait(false);
            DeleteEmptied(library, replaced.Id);
            if (returnTo is null)
            {
                RestoreFolders.TryDelete(Path.Combine(library.BackupsDirectory, target), logger);
            }

            LogPutBack(library.RootDirectory, replaced.Id);
        });
    }

    /// <inheritdoc />
    public Task DiscardAsync(PreparedRestore prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        // While a swap waits to be turned back, its files are still needed.
        return Task.Run(() => LibraryReplacement.IsPending(prepared.Library)
            || RestoreFolders.TryDelete(Path.Combine(prepared.Library.BackupsDirectory, prepared.Folder), logger));
    }

    /// <inheritdoc />
    public string FindDatabase(LibraryLayout library)
    {
        ArgumentNullException.ThrowIfNull(library);
        return LibraryReplacement.FindDatabase(library);
    }

    /// <inheritdoc />
    public IReadOnlyList<KeptLibraryData> GetKept(LibraryLayout library)
    {
        ArgumentNullException.ThrowIfNull(library);

        var kept = new List<KeptLibraryData>();
        foreach (var folder in RestoreFolders.List(library, name => LibraryLayout.TryParseBeforeRestoreFolderName(name, out _)))
        {
            var database = Path.Combine(folder, LibraryLayout.DatabaseFileName);
            if (File.Exists(database) && LibraryLayout.TryParseBeforeRestoreFolderName(Path.GetFileName(folder), out var keptAt))
            {
                kept.Add(new KeptLibraryData(Path.GetFileName(folder), database, keptAt, RestoreInfo.Read(folder).RestoredBackupAt, SizeOf(folder)));
            }
        }

        return [.. kept.OrderByDescending(data => data.KeptAt)];
    }

    /// <inheritdoc />
    public Task DeleteUnfinishedAsync(LibraryLayout library)
    {
        ArgumentNullException.ThrowIfNull(library);

        return Task.Run(() =>
        {
            if (LibraryReplacement.IsPending(library))
            {
                return;
            }

            foreach (var folder in RestoreFolders.List(library, LibraryLayout.IsRestoringFolderName))
            {
                if (RestoreFolders.TryDelete(folder, logger))
                {
                    LogUnfinishedDeleted(folder);
                }
            }
        });
    }

    private static bool TryReadStart(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
            return stream.ReadByte() >= 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? ReadFileSystem(string folder)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(folder)) is { Length: > 0 } root ? new DriveInfo(root).DriveFormat : null;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void CopyPictures(string from, string to, CancellationToken cancellationToken)
    {
        foreach (var name in PictureFolders)
        {
            var source = Path.Combine(from, name);
            if (!Directory.Exists(source))
            {
                continue;
            }

            var target = Path.Combine(to, name);
            Directory.CreateDirectory(target);
            foreach (var file in Directory.EnumerateFiles(source).Where(file => LibraryBackupNames.IsPicture(Path.GetFileName(file))))
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }
        }
    }

    // Only the ones the library doesn't have: a present one is at least as new, and the rest can be made again.
    private void AddThumbnails(string folder, LibraryLayout library)
    {
        var thumbnails = Path.Combine(folder, LibraryLayout.ThumbnailsFolderName);
        if (!Directory.Exists(thumbnails))
        {
            return;
        }

        try
        {
            foreach (var shard in Directory.EnumerateDirectories(thumbnails))
            {
                var target = Path.Combine(library.ThumbnailsDirectory, Path.GetFileName(shard));
                Directory.CreateDirectory(target);
                foreach (var file in Directory.EnumerateFiles(shard))
                {
                    var thumbnail = Path.Combine(target, Path.GetFileName(file));
                    if (!File.Exists(thumbnail))
                    {
                        File.Move(file, thumbnail);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogThumbnailsNotAdded(exception, library.RootDirectory);
        }
    }

    private async Task<KeptLibraryData> SwapAsync(LibraryLayout library, string source, RestoreInfo info)
    {
        // A name of its own, also for two swaps within a millisecond.
        var keptAt = timeProvider.GetUtcNow();
        var name = LibraryLayout.BeforeRestoreFolderName(keptAt);
        while (Directory.Exists(Path.Combine(library.BackupsDirectory, name)))
        {
            keptAt = keptAt.AddMilliseconds(1);
            name = LibraryLayout.BeforeRestoreFolderName(keptAt);
        }

        var folder = Path.Combine(library.BackupsDirectory, name);
        try
        {
            Directory.CreateDirectory(folder);
            info.Write(folder);
            await new LibraryReplacement(library, logger) { BeforeStep = BeforeStep }.SwapAsync(source, name, withPictures: true).ConfigureAwait(false);
        }
        catch
        {
            if (!LibraryReplacement.IsPending(library))
            {
                DeleteEmptied(library, name);
            }

            throw;
        }

        return new KeptLibraryData(name, Path.Combine(folder, LibraryLayout.DatabaseFileName), keptAt, info.RestoredBackupAt, SizeOf(folder));
    }

    // Deletes a kept-data folder whose data was moved out. Anything still in it stays.
    private void DeleteEmptied(LibraryLayout library, string name)
    {
        var folder = Path.Combine(library.BackupsDirectory, name);
        try
        {
            if (Directory.Exists(folder)
                && !Directory.EnumerateFileSystemEntries(folder).Any(entry => !Path.GetFileName(entry).Equals(RestoreFolders.InfoFileName, StringComparison.OrdinalIgnoreCase)))
            {
                File.Delete(Path.Combine(folder, RestoreFolders.InfoFileName));
                RestoreFolders.DeleteIfEmpty(folder);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotDeleted(exception, folder);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Replaced library {Directory} with the backup of {CreatedAt}; its data is kept in {Kept}")]
    private partial void LogReplaced(string directory, DateTimeOffset createdAt, string kept);

    [LoggerMessage(Level = LogLevel.Information, Message = "Library {Directory} is back to {Restored}; the data it replaced is kept in {Kept}")]
    private partial void LogUndone(string directory, string restored, string kept);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Put the data of library {Directory} back from {Kept}")]
    private partial void LogPutBack(string directory, string kept);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't add the backup's thumbnails to {Directory}; the app makes them again")]
    private partial void LogThumbnailsNotAdded(Exception exception, string directory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete {Path}; the next open tries again")]
    private partial void LogNotDeleted(Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Folder}, which an unfinished restore left")]
    private partial void LogUnfinishedDeleted(string folder);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted the replaced library data {Path}")]
    private partial void LogExpiredDeleted(string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The replaced database {Path} can't be checked and stays: {Problem}")]
    private partial void LogNotChecked(string path, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The replaced database {Path} is damaged and is kept as {Kept}")]
    private partial void LogDamagedKept(string path, string kept);

    private sealed record SourceFile(string Path, RestoreSource Source, bool IsArchive, string? PicturesFolder = null);
}

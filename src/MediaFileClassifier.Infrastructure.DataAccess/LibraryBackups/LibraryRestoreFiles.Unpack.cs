using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// Telling what a file is, and unpacking it.
/// </summary>
internal sealed partial class LibraryRestoreFiles
{
    private const int SqliteHeaderLength = 100;
    private const int ApplicationIdOffset = 68;
    private const int SqliteGenericError = 1;
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;

    // ERROR_CRC, ERROR_SECTOR_NOT_FOUND and ERROR_READ_FAULT: only reading gives these.
    private static readonly int[] ReadFaults = [unchecked((int)0x80070017), unchecked((int)0x8007001B), unchecked((int)0x8007001E)];

    /// <inheritdoc />
    public Task<string> CreateLibraryAsync(
        string path,
        string parentDirectory,
        string name,
        IReadOnlyList<string> leaveOutUnfinishedJobs,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(leaveOutUnfinishedJobs);
        var library = LibraryLayout.For(parentDirectory, name);

        return Task.Run(
            async () =>
            {
                var file = await IdentifyToRestoreAsync(path, cancellationToken).ConfigureAwait(false);
                var id = file.Source.LibraryId!.Value;
                var parent = Path.GetDirectoryName(library.RootDirectory)!;
                DeleteUnfinishedLibraries(parent, id);
                var folder = Path.Combine(parent, $"mfcrestore-{id.Value:N}-{Guid.NewGuid():N}.partial");
                try
                {
                    // Held while it's written, so another running copy of the app doesn't take it for a leftover.
                    Directory.CreateDirectory(folder);
                    using (LibraryLock.Acquire(LibraryLayout.FromDirectory(folder), timeProvider.GetUtcNow()))
                    {
                        await UnpackAsync(file, folder, library: null, leaveOutUnfinishedJobs, progress, cancellationToken).ConfigureAwait(false);
                        SetName(Path.Combine(folder, LibraryLayout.DatabaseFileName), name.Trim());
                        Directory.CreateDirectory(Path.Combine(folder, LibraryLayout.ThumbnailsFolderName));
                    }

                    File.Delete(Path.Combine(folder, LibraryLayout.LockFileName));
                    cancellationToken.ThrowIfCancellationRequested();
                    if (File.Exists(library.RootDirectory)
                        || (Directory.Exists(library.RootDirectory) && Directory.EnumerateFileSystemEntries(library.RootDirectory).Any()))
                    {
                        throw new LibraryRestoreException(LibraryRestoreProblem.AlreadyExists, $"{library.RootDirectory} already exists.");
                    }

                    RestoreFolders.DeleteIfEmpty(library.RootDirectory);
                    await LibraryReplacement.MoveAsync(folder, library.RootDirectory).ConfigureAwait(false);
                    return library.RootDirectory;
                }
                catch (Exception exception)
                {
                    RestoreFolders.TryDelete(folder, logger);
                    if (IsWriteFailure(exception))
                    {
                        throw WriteFailed(exception);
                    }

                    throw;
                }
            },
            cancellationToken);
    }

    private static RestoreSourceState ToSourceState(LibraryBackupState state) => state switch
    {
        LibraryBackupState.Ok => RestoreSourceState.Ok,
        LibraryBackupState.Damaged => RestoreSourceState.Damaged,
        LibraryBackupState.NewerVersion => RestoreSourceState.NewerVersion,
        _ => RestoreSourceState.NotABackup,
    };

    private static SqliteConnection Connect(string database, SqliteOpenMode mode) => new(new SqliteConnectionStringBuilder
    {
        // Read as an immutable file, no side files appear next to it, and a write-protected drive works.
        DataSource = mode == SqliteOpenMode.ReadOnly && !File.Exists(database + "-wal") ? LibraryStore.ImmutableUri(database) : database,
        Mode = mode,
        Pooling = false,
    }.ToString());

    private static bool IsWriteFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SqliteException or LibraryOpenException;

    private static void SetName(string database, string name)
    {
        using (var connection = Connect(database, SqliteOpenMode.ReadWrite))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """UPDATE "library" SET "name" = $name""";
            command.Parameters.AddWithValue("$name", name);
            command.ExecuteNonQuery();
        }

        RestoreFolders.FlushToDisk(database);
    }

    private static async Task<SourceFile> IdentifyDatabaseAsync(string path, CancellationToken cancellationToken)
    {
        var header = new byte[SqliteHeaderLength];
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false) < header.Length
                || !header.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8))
            {
                return new SourceFile(path, new RestoreSource(RestoreSourceState.NotABackup, Problem: "Neither a ZIP archive nor a database."), IsArchive: false);
            }
        }

        if (BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(ApplicationIdOffset)) == LibraryPackageFormat.ApplicationId)
        {
            return new SourceFile(path, new RestoreSource(RestoreSourceState.MetadataPackage), IsArchive: false);
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var isKept = LibraryLayout.TryParseBeforeRestoreFolderName(Path.GetFileName(folder), out var keptAt)
            && Path.GetFileName(path).Equals(LibraryLayout.DatabaseFileName, StringComparison.OrdinalIgnoreCase);
        if (!isKept && File.Exists(Path.Combine(folder, LibraryLayout.LockFileName)))
        {
            return new SourceFile(path, new RestoreSource(RestoreSourceState.NotABackup, Problem: "It's the database of a library, not a backup."), IsArchive: false);
        }

        return new SourceFile(
            path,
            await ReadDatabaseAsync(path, isKept ? keptAt : CreatedAt(path), cancellationToken).ConfigureAwait(false),
            IsArchive: false,
            isKept ? folder : null);
    }

    private static async Task<RestoreSource> ReadDatabaseAsync(string path, DateTimeOffset createdAt, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = Connect(path, SqliteOpenMode.ReadOnly);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();

            // All three are in every schema version.
            command.CommandText = $"""SELECT "id", "name", (SELECT count(*) FROM "{LibraryDbContext.SchemaVersionTable}") FROM "library" LIMIT 1""";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || !Guid.TryParse(reader.GetString(0), out var id))
            {
                return new RestoreSource(RestoreSourceState.NotABackup, Problem: "The database has no library.");
            }

            var version = reader.GetInt32(2);
            return new RestoreSource(
                version > Library.CurrentSchemaVersion ? RestoreSourceState.NewerVersion : RestoreSourceState.Ok,
                new Id<Library>(id),
                reader.GetString(1),
                createdAt,
                SchemaVersion: version);
        }
        catch (SqliteException exception)
        {
            return new RestoreSource(
                exception.SqliteErrorCode switch
                {
                    SqliteGenericError => RestoreSourceState.NotABackup,
                    SqliteCorrupt or SqliteNotADatabase => RestoreSourceState.Damaged,
                    _ => RestoreSourceState.NotReadable,
                },
                Problem: exception.Message);
        }
    }

    private static DateTimeOffset CreatedAt(string path) =>
        NameTime().Match(Path.GetFileName(path)) is { Success: true } match
        && DateTimeOffset.TryParseExact(
            match.Groups["time"].Value,
            "yyyyMMdd-HHmmss-fff",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var time)
            ? time
            : File.GetLastWriteTimeUtc(path);

    [GeneratedRegex(@"-(?<time>\d{8}-\d{6}-\d{3})\.db$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NameTime();

    private static void CopyDatabase(string from, string to, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);
        using var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0);
        var buffer = new byte[BufferSize];
        var percent = new PercentProgress(source.Length, progress is null ? null : progress.Report);
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            target.Write(buffer, 0, read);
            percent.Add(read);
        }
    }

    private static Func<string, bool>? SkipPresentThumbnails(LibraryLayout? library) => library is null
        ? null
        : entry => entry.StartsWith(LibraryLayout.ThumbnailsFolderName + "/", StringComparison.Ordinal) && File.Exists(Path.Combine(library.RootDirectory, entry));

    private async Task<SourceFile> ReadSourceAsync(string path, CancellationToken cancellationToken)
    {
        var reading = await backups.ReadInfoAsync(path, cancellationToken).ConfigureAwait(false);
        if (reading.State == LibraryBackupState.NotABackup)
        {
            return await IdentifyDatabaseAsync(path, cancellationToken).ConfigureAwait(false);
        }

        var info = reading.Info;
        return new SourceFile(
            path,
            new RestoreSource(
                ToSourceState(reading.State),
                info?.LibraryId,
                info?.LibraryName,
                info?.CreatedAt,
                info?.ItemCount,
                info?.SchemaVersion ?? 0,
                Problem: reading.Problem),
            IsArchive: true);
    }

    private async Task<SourceFile> IdentifyToRestoreAsync(string path, CancellationToken cancellationToken)
    {
        SourceFile file;
        try
        {
            file = await ReadSourceAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new LibraryRestoreException(
                exception is FileNotFoundException or DirectoryNotFoundException ? LibraryRestoreProblem.Missing : LibraryRestoreProblem.NotReadable,
                exception.Message,
                exception);
        }

        return file.Source.State == RestoreSourceState.Ok ? file : throw Refused(file.Source);
    }

    private static LibraryRestoreException Refused(RestoreSource source) => new(
        source.State switch
        {
            RestoreSourceState.Damaged => LibraryRestoreProblem.Damaged,
            RestoreSourceState.NewerVersion => LibraryRestoreProblem.NewerVersion,
            RestoreSourceState.MetadataPackage => LibraryRestoreProblem.MetadataPackage,
            RestoreSourceState.NotReadable => LibraryRestoreProblem.NotReadable,
            _ => LibraryRestoreProblem.NotABackup,
        },
        source.Problem ?? source.State.ToString());

    private LibraryRestoreException WriteFailed(Exception exception) => new(
        store.GetWriteProblem((exception as LibraryOpenException)?.InnerException ?? exception) switch
        {
            LibraryWriteProblem.NoSpace => LibraryRestoreProblem.NoSpace,
            LibraryWriteProblem.NotWritable => LibraryRestoreProblem.NotWritable,
            _ => LibraryRestoreProblem.Other,
        },
        exception.Message,
        exception);

    private async Task<long> MeasureAsync(SourceFile file, LibraryLayout? library, CancellationToken cancellationToken)
    {
        var database = 0L;
        long total;
        if (file.IsArchive)
        {
            total = await backups.MeasureAsync(file.Path, SkipPresentThumbnails(library), cancellationToken).ConfigureAwait(false);
            database = (await backups.ReadInfoAsync(file.Path, cancellationToken).ConfigureAwait(false)).Info?.DatabaseBytes ?? 0;
        }
        else
        {
            var wal = new FileInfo(file.Path + "-wal");
            database = new FileInfo(file.Path).Length + (wal.Exists ? wal.Length : 0);
            total = database + PictureFolders
                .Select(name => Path.Combine(file.PicturesFolder ?? library?.RootDirectory ?? string.Empty, name))
                .Where(folder => Path.IsPathFullyQualified(folder) && Directory.Exists(folder))
                .Sum(SizeOf);
        }

        // Updating an older one copies its database first.
        return file.Source.SchemaVersion < Library.CurrentSchemaVersion ? total + database : total;
    }

    private async Task UnpackAsync(
        SourceFile file,
        string folder,
        LibraryLayout? library,
        IReadOnlyList<string> leaveOutUnfinishedJobs,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            var required = await MeasureAsync(file, library, cancellationToken).ConfigureAwait(false);
            if (FreeSpace(folder) is { } free && free < required)
            {
                throw new LibraryRestoreException(LibraryRestoreProblem.NoSpace, $"{required} bytes are needed, {free} are free.") { MissingBytes = required - free };
            }

            var databaseBytes = file.IsArchive
                ? (await backups.ReadInfoAsync(file.Path, cancellationToken).ConfigureAwait(false)).Info?.DatabaseBytes ?? 0
                : new FileInfo(file.Path).Length;
            if (databaseBytes > MaxFat32FileBytes && FileSystem(folder) is "FAT32" or "FAT")
            {
                throw new LibraryRestoreException(LibraryRestoreProblem.FileTooLarge, $"The database has {databaseBytes} bytes.");
            }

            Directory.CreateDirectory(folder);
            var database = Path.Combine(folder, LibraryLayout.DatabaseFileName);
            if (file.IsArchive)
            {
                var reading = await backups.ExtractAsync(file.Path, folder, progress, SkipPresentThumbnails(library), cancellationToken).ConfigureAwait(false);
                if (reading.State != LibraryBackupState.Ok)
                {
                    throw Refused(new RestoreSource(ToSourceState(reading.State), Problem: reading.Problem));
                }
            }
            else
            {
                CopyDatabase(file.Path, database, progress, cancellationToken);
                if (File.Exists(file.Path + "-wal"))
                {
                    CopyDatabase(file.Path + "-wal", database + "-wal", progress: null, cancellationToken);
                }

                if (file.PicturesFolder is { } pictures)
                {
                    CopyPictures(pictures, folder, cancellationToken);
                }

                if (await store.CheckBackupAsync(database, cancellationToken).ConfigureAwait(false) is { IsOk: false } check)
                {
                    throw new LibraryRestoreException(
                        check.CouldNotRun ? LibraryRestoreProblem.NotReadable : LibraryRestoreProblem.Damaged,
                        string.Join(" | ", check.Problems.Take(5)));
                }

                await RemoveUnfinishedJobsAsync(database, leaveOutUnfinishedJobs, cancellationToken).ConfigureAwait(false);
            }

            // What the info part says is only trusted as far as the database agrees.
            var restored = await ReadDatabaseAsync(database, file.Source.CreatedAt ?? timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            if (restored.State is RestoreSourceState.NewerVersion or RestoreSourceState.NotReadable)
            {
                throw Refused(restored);
            }

            if (restored.State != RestoreSourceState.Ok || restored.LibraryId != file.Source.LibraryId)
            {
                throw new LibraryRestoreException(LibraryRestoreProblem.Damaged, restored.Problem ?? "The database isn't the library the backup names.");
            }

            RestoreFolders.FlushToDisk(database);
        }
        catch (Exception exception) when (IsWriteFailure(exception))
        {
            var failed = WriteFailed(exception);
            throw failed.Problem != LibraryRestoreProblem.NoSpace && (ReadFaults.Contains(exception.HResult) || !CanRead(file.Path))
                ? new LibraryRestoreException(LibraryRestoreProblem.NotReadable, exception.Message, exception)
                : failed;
        }
    }

    private async Task RemoveUnfinishedJobsAsync(string database, IReadOnlyList<string> jobTypes, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var type in jobTypes)
            {
                await store.RemoveUnfinishedJobsAsync(database, type, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == SqliteGenericError)
        {
            // An old schema without jobs.
        }
    }

    // Left by a restore the app didn't survive; one that is locked is being written.
    private void DeleteUnfinishedLibraries(string parent, Id<Library> id)
    {
        try
        {
            if (!Directory.Exists(parent))
            {
                return;
            }

            foreach (var folder in Directory.GetDirectories(parent, $"mfcrestore-{id.Value:N}-*.partial").Where(folder => UnfinishedLibrary().IsMatch(Path.GetFileName(folder))))
            {
                try
                {
                    LibraryLock.Acquire(LibraryLayout.FromDirectory(folder), timeProvider.GetUtcNow()).Dispose();
                }
                catch (LibraryOpenException)
                {
                    continue;
                }

                RestoreFolders.TryDelete(folder, logger);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotDeleted(exception, parent);
        }
    }

    [GeneratedRegex(@"^mfcrestore-[0-9a-f]{32}-[0-9a-f]{32}\.partial$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UnfinishedLibrary();
}

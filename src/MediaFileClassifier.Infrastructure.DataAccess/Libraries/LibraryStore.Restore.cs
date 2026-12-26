using System.Globalization;
using System.Text.RegularExpressions;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.Libraries;

/// <summary>
/// Replacing the database with one of the app's own copies, after a failed integrity check (E02-S06-T03) or to undo a
/// metadata import (D931). Restoring a library backup, with its covers, is <see cref="LibraryBackups.LibraryRestoreFiles"/>'s.
/// </summary>
internal sealed partial class LibraryStore
{
    private const int SqliteCorrupt = 11;
    private const string BackupTimeFormat = "yyyyMMdd-HHmmss-fff";

    /// <inheritdoc />
    public IReadOnlyList<LibraryBackup> GetBackups(string libraryDirectory)
    {
        var layout = LibraryLayout.FromDirectory(libraryDirectory);
        if (!Directory.Exists(layout.BackupsDirectory))
        {
            return [];
        }

        var backups = new List<LibraryBackup>();
        foreach (var path in Directory.EnumerateFiles(layout.BackupsDirectory, "library-v*.db"))
        {
            var match = MigrationBackupName().Match(Path.GetFileName(path));
            if (match.Success
                && int.TryParse(match.Groups["version"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
                && DateTimeOffset.TryParseExact(
                    match.Groups["time"].Value,
                    BackupTimeFormat,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var createdAt))
            {
                backups.Add(new LibraryBackup(path, createdAt, version));
            }
        }

        return [.. backups.OrderByDescending(backup => backup.CreatedAt)];
    }

    /// <inheritdoc />
    public Task RemoveUnfinishedJobsAsync(string databasePath, string jobType, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobType);

        return Task.Run(
            async () =>
            {
                // Unpooled, so no handle stays on the file; the foreign keys take the jobs' work items with them.
                var connectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Mode = SqliteOpenMode.ReadWrite,
                    ForeignKeys = true,
                    Pooling = false,
                }.ToString();
                await using var connection = new SqliteConnection(connectionString);
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var command = connection.CreateCommand();
                command.CommandText = """DELETE FROM "processing_job" WHERE "type" = $type AND "state" NOT IN ($completed, $failed, $cancelled)""";
                command.Parameters.AddWithValue("$type", jobType);
                command.Parameters.AddWithValue("$completed", (int)ProcessingJobState.Completed);
                command.Parameters.AddWithValue("$failed", (int)ProcessingJobState.Failed);
                command.Parameters.AddWithValue("$cancelled", (int)ProcessingJobState.Cancelled);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public LibraryBackup CreateBackupPath(string libraryDirectory, int schemaVersion)
    {
        var layout = LibraryLayout.FromDirectory(libraryDirectory);
        Directory.CreateDirectory(layout.BackupsDirectory);
        var now = timeProvider.GetUtcNow();
        var path = Path.Combine(
            layout.BackupsDirectory,
            string.Create(CultureInfo.InvariantCulture, $"library-v{schemaVersion}-{now.ToString(BackupTimeFormat, CultureInfo.InvariantCulture)}.db"));
        if (File.Exists(path))
        {
            throw new IOException($"The backup {path} already exists.");
        }

        return new LibraryBackup(path, now, schemaVersion);
    }

    /// <inheritdoc />
    public Task<IntegrityCheckResult> CheckBackupAsync(string backupPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);

        return Task.Run(
            async () =>
            {
                if (!File.Exists(backupPath))
                {
                    return new IntegrityCheckResult([$"The backup {backupPath} doesn't exist."]) { CouldNotRun = true };
                }

                // Read-only and unpooled: the check never changes the backup and leaves no handle on it. As an immutable
                // file, SQLite makes no WAL files next to it either, and a write-protected drive works.
                var connectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = File.Exists(backupPath + "-wal") ? backupPath : ImmutableUri(backupPath),
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString();
                try
                {
                    await using var connection = new SqliteConnection(connectionString);
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                    return new IntegrityCheckResult(await SqliteBackup.CheckIntegrityAsync(connection, cancellationToken).ConfigureAwait(false));
                }
                catch (SqliteException exception)
                {
                    return new IntegrityCheckResult([exception.Message])
                    {
                        CouldNotRun = exception.SqliteErrorCode is not (SqliteCorrupt or SqliteNotADatabase),
                    };
                }
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<string> ReplaceDatabaseAsync(string libraryDirectory, string backupPath, bool isDamaged, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);

        return Task.Run(() => ReplaceDatabaseCoreAsync(LibraryLayout.FromDirectory(libraryDirectory), Path.GetFullPath(backupPath), isDamaged), cancellationToken);
    }

    /// <inheritdoc />
    public Task PutBackDatabaseAsync(string libraryDirectory, string keptPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keptPath);

        return Task.Run(
            async () =>
            {
                var layout = LibraryLayout.FromDirectory(libraryDirectory);
                using var heldLock = LibraryLock.Acquire(layout, timeProvider.GetUtcNow());
                var restored = NewRestoringFolder();
                await new LibraryReplacement(layout, logger)
                    .SwapAsync(Path.GetFileName(keptPath), restored, withPictures: false, finishAfterCrash: true)
                    .ConfigureAwait(false);
                RestoreFolders.TryDelete(Path.Combine(layout.BackupsDirectory, restored), logger);
                LogPutBack(layout.RootDirectory, keptPath);
            },
            cancellationToken);
    }

    /// <summary>
    /// Makes the name of a folder to unpack or copy a backup into.
    /// </summary>
    /// <returns>The name, in the backups folder.</returns>
    internal static string NewRestoringFolder() => $"restoring-{Guid.NewGuid():N}";

    private async Task<string> ReplaceDatabaseCoreAsync(LibraryLayout layout, string backupPath, bool isDamaged)
    {
        using var heldLock = LibraryLock.Acquire(layout, timeProvider.GetUtcNow());
        if (!File.Exists(backupPath))
        {
            throw new FileNotFoundException("The backup is gone.", backupPath);
        }

        var now = timeProvider.GetUtcNow();
        var kept = isDamaged ? DamagedDatabaseName(now) : LibraryLayout.ReplacedDatabaseName(now);
        var restoring = NewRestoringFolder();
        var folder = Path.Combine(layout.BackupsDirectory, restoring);
        try
        {
            // The copy comes first, so a full disk fails before anything is moved.
            Directory.CreateDirectory(folder);
            var copy = Path.Combine(folder, LibraryLayout.DatabaseFileName);
            File.Copy(backupPath, copy);
            File.SetAttributes(copy, FileAttributes.Normal);
            RestoreFolders.FlushToDisk(copy);
            await new LibraryReplacement(layout, logger).SwapAsync(restoring, kept, withPictures: false).ConfigureAwait(false);
        }
        finally
        {
            if (!LibraryReplacement.IsPending(layout))
            {
                RestoreFolders.TryDelete(folder, logger);
            }
        }

        var keptPath = Path.Combine(layout.BackupsDirectory, kept);
        LogReplaced(layout.RootDirectory, backupPath, keptPath);
        return keptPath;
    }

    /// <summary>
    /// Makes the name a damaged database is kept under (D449).
    /// </summary>
    /// <param name="keptAt">When it was put aside.</param>
    /// <returns>The file name, in the backups folder.</returns>
    internal static string DamagedDatabaseName(DateTimeOffset keptAt) =>
        string.Create(CultureInfo.InvariantCulture, $"library-damaged-{keptAt.ToUniversalTime().ToString(BackupTimeFormat, CultureInfo.InvariantCulture)}.db");

    [GeneratedRegex(@"^library-v(?<version>\d{1,9})-(?<time>\d{8}-\d{6}-\d{3})\.db$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MigrationBackupName();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Restored library {Directory} from {BackupPath}; the replaced database is kept as {DamagedPath}")]
    private partial void LogReplaced(string directory, string backupPath, string damagedPath);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Put the kept database {DamagedPath} back into library {Directory}")]
    private partial void LogPutBack(string directory, string damagedPath);
}

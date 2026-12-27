using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.DataAccess.Libraries;

/// <summary>
/// Online backup with <c>VACUUM INTO</c> (D073). It reads one consistent snapshot, so writes on other connections can
/// continue meanwhile; the copy is compacted, in rollback-journal mode, and needs no -wal file.
/// </summary>
internal static class SqliteBackup
{
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;

    /// <summary>
    /// Tells whether SQLite failed because the database file is damaged (<c>SQLITE_CORRUPT</c> or <c>SQLITE_NOTADB</c>).
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <returns><c>true</c> when the file is damaged.</returns>
    public static bool IsDamaged(SqliteException exception) =>
        exception.SqliteErrorCode is SqliteCorrupt or SqliteNotADatabase;

    /// <summary>
    /// Copies the database of a connection to a new file.
    /// </summary>
    /// <param name="connection">An open connection to the database.</param>
    /// <param name="destinationPath">Path of the copy, which must not exist yet. Its folder is created.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="progress">Receives the part done, 0 to 1, estimated from the size of the copy; or <c>null</c>.</param>
    /// <returns>A task that completes when the copy is written. An unfinished copy is deleted.</returns>
    /// <exception cref="IOException">The destination exists.</exception>
    public static async Task VacuumIntoAsync(
        SqliteConnection connection,
        string destinationPath,
        CancellationToken cancellationToken,
        IProgress<double>? progress = null)
    {
        var fullPath = Path.GetFullPath(destinationPath);
        if (File.Exists(fullPath))
        {
            throw new IOException($"The backup file {fullPath} already exists.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var expectedBytes = progress is null ? 0 : await ReadUsedBytesAsync(connection, cancellationToken).ConfigureAwait(false);
        var reported = 0;
        await using var command = connection.CreateCommand();
        command.CommandText = "VACUUM INTO $destination";
        command.Parameters.AddWithValue("$destination", fullPath);
        try
        {
            await StoppableSqlite.RunAsync(
                connection,
                async () => await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false),
                ReportProgress,
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            DeleteUnfinished(fullPath);
            throw;
        }

        progress?.Report(1);

        void ReportProgress()
        {
            // The copy can end up a little larger than the estimate, so the last percent waits for the end.
            if (progress is not null && expectedBytes > 0
                && Math.Min(99, (int)(FileLength(fullPath) * 100 / expectedBytes)) is var percent && percent > reported)
            {
                reported = percent;
                progress.Report(percent / 100.0);
            }
        }
    }

    /// <summary>
    /// Runs <c>PRAGMA integrity_check</c> on the database of a connection.
    /// </summary>
    /// <param name="connection">An open connection to the database.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The problems found; empty if the database is intact.</returns>
    public static async Task<IReadOnlyList<string>> CheckIntegrityAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        var messages = new List<string>();
        await StoppableSqlite.RunAsync(
            connection,
            async () =>
            {
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    messages.Add(reader.GetString(0));
                }
            },
            onStep: null,
            cancellationToken).ConfigureAwait(false);
        return messages is ["ok"] ? [] : messages;
    }

    private static async Task<long> ReadUsedBytesAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT (page_count - freelist_count) * page_size FROM pragma_page_count, pragma_page_size, pragma_freelist_count";
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    // The copy before an update is written under its final name, where half a copy would be listed as a backup.
    private static void DeleteUnfinished(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The failure of the copy is what the caller has to know.
        }
    }

    private static long FileLength(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? file.Length : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Only the progress needs it; SQLite reports a real problem with the drive itself.
            return 0;
        }
    }
}

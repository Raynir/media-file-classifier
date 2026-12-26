using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.DataAccess.Libraries;

/// <summary>
/// Reads which library a folder holds (E02-S08-T02).
/// </summary>
internal sealed partial class LibraryStore
{
    /// <inheritdoc />
    public Task<LibraryIdentity> ReadIdentityAsync(string libraryDirectory, CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadIdentityCoreAsync(libraryDirectory, cancellationToken), cancellationToken).WaitAsync(cancellationToken);

    private static async Task<LibraryIdentity> ReadIdentityCoreAsync(string libraryDirectory, CancellationToken cancellationToken)
    {
        var layout = LibraryLayout.FromDirectory(libraryDirectory);
        var database = LibraryReplacement.FindDatabase(layout);
        if (!File.Exists(database))
        {
            throw new LibraryOpenException(LibraryOpenError.NotFound, layout.RootDirectory);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = File.Exists(database + "-wal") ? database : ImmutableUri(database),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        try
        {
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();

            // Both columns are in every schema version.
            command.CommandText = """SELECT "id", "name" FROM "library" LIMIT 1""";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && Guid.TryParse(reader.GetString(0), out var id))
            {
                return new LibraryIdentity(new Id<Library>(id), reader.GetString(1));
            }
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is SqliteNotADatabase or SqliteGenericError)
        {
            // Not a database, or one without the library table.
            throw new LibraryOpenException(LibraryOpenError.NotALibrary, layout.RootDirectory, exception);
        }
        catch (SqliteException exception)
        {
            throw new IOException($"Couldn't read {database}: {exception.Message}", exception);
        }

        throw new LibraryOpenException(LibraryOpenError.NotALibrary, layout.RootDirectory);
    }

    // A closed library has no WAL file. Read as an immutable file, SQLite makes no WAL files next to it, which a plain
    // read-only connection would leave behind, and a write-protected drive works too.
    internal static string ImmutableUri(string path)
    {
        var escaped = path.Replace('\\', '/').Replace("%", "%25", StringComparison.Ordinal).Replace("?", "%3f", StringComparison.Ordinal).Replace("#", "%23", StringComparison.Ordinal);

        // An empty host, also for a network path, which starts with two slashes of its own.
        return "file://" + (escaped.StartsWith('/') ? string.Empty : "/") + escaped + "?immutable=1";
    }
}

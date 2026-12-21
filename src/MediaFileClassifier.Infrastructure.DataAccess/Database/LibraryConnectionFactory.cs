using MediaFileClassifier.Domain.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database;

/// <summary>
/// Opens connections to one library database with the pragmas every connection needs (E01-S03-T03):
/// <list type="bullet">
/// <item><c>journal_mode=WAL</c>: readers never wait for the writer, and the writer never waits for readers.</item>
/// <item><c>synchronous=NORMAL</c>: safe with WAL; a power cut can lose the last commits but never corrupts.</item>
/// <item><c>foreign_keys=ON</c>: SQLite leaves foreign keys off by default.</item>
/// <item><c>busy_timeout</c>: a backstop; the app's own writes never collide, because they run one at a time (D072).</item>
/// </list>
/// FTS5 is compiled into the bundled SQLite (<c>SQLitePCLRaw.bundle_e_sqlite3</c>); no extension is loaded (D067).
/// </summary>
/// <param name="databasePath">Full path of the database file.</param>
internal sealed class LibraryConnectionFactory(string databasePath)
{
    /// <summary>
    /// How long a connection waits for a lock before failing with <c>SQLITE_BUSY</c>.
    /// </summary>
    public const int BusyTimeoutMilliseconds = 5000;

    /// <summary>
    /// The name of the SQL function every connection has that upper-cases text in every alphabet
    /// (<see cref="string.ToUpperInvariant"/>), e.g. to compare paths ignoring case.
    /// </summary>
    public const string FoldCase = "fold_case";

    /// <summary>
    /// The name of the SQL function every connection has that makes the natural name sort key of a path
    /// (<see cref="Search.NaturalSortKey"/>). The <c>search_sort</c> triggers call it, so a connection without it
    /// can't add items or change their paths.
    /// </summary>
    public const string NaturalKey = "natural_key";

    /// <summary>
    /// The SQL function that stems the Russian words of a text for the keyword index (D349): <c>ru_stem(text)</c>.
    /// </summary>
    public const string RussianStem = "ru_stem";

    /// <summary>
    /// The SQL function that finds a tag's other-language form in the tag dictionary (D348): <c>tag_other_form(tag)</c>.
    /// </summary>
    public const string TagOtherForm = "tag_other_form";

    private const string Pragmas =
        "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";

    private volatile bool closed;

    /// <summary>
    /// Gets the connection string.
    /// </summary>
    public string ConnectionString { get; } = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = true,
        ForeignKeys = true,
    }.ToString();

    /// <summary>
    /// Opens a connection and applies the pragmas.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The open connection. The caller disposes it.</returns>
    /// <exception cref="ObjectDisposedException">The library is closed.</exception>
    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        var connection = new SqliteConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = Pragmas;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            // SQLite's upper() and LIKE ignore case for ASCII only; paths compare ignoring case in every alphabet with this.
            connection.CreateFunction(FoldCase, (string? text) => text?.ToUpperInvariant(), isDeterministic: true);
            connection.CreateFunction(NaturalKey, (string? path) => Search.NaturalSortKey.Create(path), isDeterministic: true);
            connection.CreateFunction(RussianStem, (string? text) => Search.RussianStems.Of(text), isDeterministic: true);
            connection.CreateFunction(TagOtherForm, (string? tag) => TagDictionary.Default.Translate(tag), isDeterministic: true);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the library was closed.
    /// </summary>
    public bool IsClosed => closed;

    /// <summary>
    /// Stops opening connections, once the library is closed, and closes the idle pooled ones. A read after this fails
    /// instead of holding the database file open after the lock is released.
    /// </summary>
    public void Close()
    {
        closed = true;
        using var connection = new SqliteConnection(ConnectionString);
        SqliteConnection.ClearPool(connection);
    }

    /// <summary>
    /// Opens a connection and creates a context on it, which closes the connection when it's disposed.
    /// </summary>
    /// <param name="tracking">Whether the context tracks loaded entities. Reads don't.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The context. The caller disposes it.</returns>
    public async Task<LibraryDbContext> CreateContextAsync(bool tracking = false, CancellationToken cancellationToken = default)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        return CreateContext(connection, ownsConnection: true, tracking);
    }

    /// <summary>
    /// Runs a read on its own no-tracking context, on a thread-pool thread. Microsoft.Data.Sqlite runs its async
    /// methods synchronously, so without the hop a read called from the UI thread would block it.
    /// </summary>
    /// <typeparam name="T">What the read returns.</typeparam>
    /// <param name="read">The read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What the read returned.</returns>
    public Task<T> ReadAsync<T>(Func<LibraryDbContext, CancellationToken, Task<T>> read, CancellationToken cancellationToken) =>
        Task.Run(
            async () =>
            {
                try
                {
                    await using var db = await CreateContextAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                    return await read(db, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    // A read still running when the library closed returns its connection to the pool afterwards.
                    if (closed)
                    {
                        Close();
                    }
                }
            },
            cancellationToken);

    /// <summary>
    /// Creates a context on an open connection.
    /// </summary>
    /// <param name="connection">The connection, from <see cref="OpenAsync"/>.</param>
    /// <param name="ownsConnection">Whether disposing the context closes the connection.</param>
    /// <param name="tracking">Whether the context tracks loaded entities.</param>
    /// <returns>The context. The caller disposes it.</returns>
    public static LibraryDbContext CreateContext(SqliteConnection connection, bool ownsConnection, bool tracking)
    {
        var options = new DbContextOptionsBuilder<LibraryDbContext>()
            .UseSqlite(connection, ownsConnection, sqlite => sqlite.MigrationsHistoryTable(LibraryDbContext.SchemaVersionTable))
            .UseQueryTrackingBehavior(tracking ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking)
            .Options;
        return new LibraryDbContext(options);
    }
}

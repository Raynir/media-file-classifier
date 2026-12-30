using System.Globalization;
using System.Threading.Channels;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database;

/// <summary>
/// Copies the WAL into the database file in the background, on its own connection, so no write waits for it (MFC-982).
/// SQLite's automatic checkpoint runs inside the commit that fills the WAL past 1000 pages, and on a slow disk it held
/// that commit, and every write queued behind it, for up to 2 seconds. The writer turns it off and asks for a checkpoint
/// after each write instead. A passive checkpoint never blocks readers or the writer.
/// A passive checkpoint alone never makes the WAL smaller: SQLite starts the file over only when a write begins while
/// everything in it is copied and no reader uses it, and under steady writes there is always a new commit that isn't
/// copied yet. So once the WAL is over its limit, the checkpointer queues a short write of its own that copies the little
/// that is left and empties the file, while no other write runs (MFC-1236).
/// </summary>
internal sealed class WalCheckpointer : IAsyncDisposable
{
    /// <summary>
    /// The size of the WAL past which it's emptied. A single large transaction can still take it further; it's emptied
    /// after that commit.
    /// </summary>
    public const long LogSizeLimit = 128L * 1024 * 1024;

    /// <summary>
    /// How long emptying the WAL waits for the reads that still use it. Writes wait meanwhile, so it gives up soon and
    /// tries again later.
    /// </summary>
    public const int ReaderWaitMilliseconds = 50;

    /// <summary>
    /// The shortest time between two checkpoints. Requests in between are merged into one checkpoint, so the WAL holds
    /// at most about this much of the writes.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The longest pause between two tries to empty a WAL that a long read holds.
    /// </summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(8);

    private readonly SqliteConnection connection;
    private readonly TimeProvider pacing;
    private readonly long logSizeLimit;
    private readonly FileInfo log;
    private readonly Channel<bool> requests = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private readonly CancellationTokenSource stopping = new();
    private Task loop = Task.CompletedTask;

    private WalCheckpointer(SqliteConnection connection, TimeProvider pacing, long logSizeLimit)
    {
        this.connection = connection;
        this.pacing = pacing;
        this.logSizeLimit = logSizeLimit;
        log = new FileInfo(connection.DataSource + "-wal");
    }

    /// <summary>
    /// Opens the checkpoint connection. <see cref="Start"/> starts the checkpointer.
    /// </summary>
    /// <param name="connections">Connection factory of the library.</param>
    /// <param name="pacing">Times the <see cref="Interval"/> between checkpoints.</param>
    /// <param name="logSizeLimit">The size in bytes past which the WAL is emptied: <see cref="LogSizeLimit"/> in the app.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The checkpointer. The caller disposes it.</returns>
    public static async Task<WalCheckpointer> OpenAsync(
        LibraryConnectionFactory connections,
        TimeProvider pacing,
        long logSizeLimit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pacing);
        var connection = await connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        return new WalCheckpointer(connection, pacing, logSizeLimit);
    }

    /// <summary>
    /// Starts the checkpointer.
    /// </summary>
    /// <param name="runBetweenWrites">Runs work on the write connection while no write runs, outside a transaction.</param>
    public void Start(Func<Func<SqliteConnection, CancellationToken, Task>, CancellationToken, Task> runBetweenWrites) =>
        loop = Task.Run(() => RunAsync(runBetweenWrites));

    /// <summary>
    /// Asks for a checkpoint. It runs at once, or once the interval since the last one has passed.
    /// </summary>
    public void Request() => requests.Writer.TryWrite(true);

    /// <summary>
    /// Stops the checkpointer and closes its connection. Closing the library's last connection checkpoints the rest.
    /// </summary>
    /// <returns>A task that completes when the checkpointer has stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        requests.Writer.TryComplete();
        await stopping.CancelAsync().ConfigureAwait(false);
        await loop.ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
        stopping.Dispose();
    }

    /// <summary>
    /// Copies what is left in the WAL and empties the file, unless a read holds it for longer than
    /// <see cref="ReaderWaitMilliseconds"/>.
    /// </summary>
    /// <param name="connection">The write connection, with no write running.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether the file was emptied.</returns>
    private static async Task<bool> EmptyLogAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await SetBusyTimeoutAsync(connection, ReaderWaitMilliseconds).ConfigureAwait(false);
        try
        {
            return await LibraryMaintenance.TruncateWalAsync(connection, 1, (_, _) => Task.CompletedTask, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await SetBusyTimeoutAsync(connection, LibraryConnectionFactory.BusyTimeoutMilliseconds).ConfigureAwait(false);
        }
    }

    private static async Task SetBusyTimeoutAsync(SqliteConnection connection, int milliseconds)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Only a number the code writes itself goes into the text; a pragma takes no parameters.
        command.CommandText = string.Create(CultureInfo.InvariantCulture, $"PRAGMA busy_timeout = {milliseconds};");
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task RunAsync(Func<Func<SqliteConnection, CancellationToken, Task>, CancellationToken, Task> runBetweenWrites)
    {
        var retryDelay = Interval;
        var lastFailure = 0L;
        var failed = false;
        try
        {
            await foreach (var request in requests.Reader.ReadAllAsync(stopping.Token).ConfigureAwait(false))
            {
                try
                {
                    await CopyAsync().ConfigureAwait(false);
                    if (IsOverLimit())
                    {
                        if (!failed || pacing.GetElapsedTime(lastFailure) >= retryDelay)
                        {
                            // Once more, so almost nothing is left to copy while the writes wait.
                            await CopyAsync().ConfigureAwait(false);
                            var emptied = false;
                            await runBetweenWrites(
                                async (writeConnection, token) => emptied = await EmptyLogAsync(writeConnection, token).ConfigureAwait(false),
                                stopping.Token).ConfigureAwait(false);
                            retryDelay = !emptied && failed ? TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, MaxRetryDelay.Ticks)) : Interval;
                            failed = !emptied;
                            lastFailure = pacing.GetTimestamp();
                        }

                        if (failed)
                        {
                            // Also when no write follows: the read that holds the WAL ends some time.
                            Request();
                        }
                    }
                }
                catch (Exception exception) when (exception is SqliteException or ObjectDisposedException)
                {
                    // The next request tries again; the WAL keeps every commit until then. The writer takes no more
                    // work when the library closes, which copies the rest anyway.
                }

                await Task.Delay(Interval, pacing, stopping.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    private async Task CopyAsync()
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
        await command.ExecuteNonQueryAsync(stopping.Token).ConfigureAwait(false);
    }

    private bool IsOverLimit()
    {
        log.Refresh();
        return log.Exists && log.Length > logSizeLimit;
    }
}

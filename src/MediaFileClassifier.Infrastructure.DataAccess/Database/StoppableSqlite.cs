using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database;

/// <summary>
/// Runs long statements that a cancellation stops in the middle. Microsoft.Data.Sqlite looks at the token only before a
/// statement starts; SQLite's progress handler looks while it runs.
/// </summary>
internal static class StoppableSqlite
{
    // How often a running statement looks at the cancellation token, in virtual machine steps: every few milliseconds.
    private const int StepsPerCheck = 20_000;

    /// <summary>
    /// Runs statements on a connection.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="run">Runs the statements.</param>
    /// <param name="onStep">Called now and then while they run, or <see langword="null"/>. An exception stops them.</param>
    /// <param name="cancellationToken">Stops them.</param>
    /// <returns>A task that completes when they're done.</returns>
    public static async Task RunAsync(SqliteConnection connection, Func<Task> run, Action? onStep, CancellationToken cancellationToken)
    {
        var handle = connection.Handle!;
        Exception? stepFailure = null;
        raw.sqlite3_progress_handler(handle, StepsPerCheck, OnStep, null);
        try
        {
            await run().ConfigureAwait(false);
        }
        catch (SqliteException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (SqliteException) when (stepFailure is not null)
        {
            ExceptionDispatchInfo.Throw(stepFailure);
        }
        finally
        {
            // The connection goes back to the pool.
            raw.sqlite3_progress_handler(handle, 0, null, null);
        }

        int OnStep(object state)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return 1;
            }

            try
            {
                onStep?.Invoke();
                return 0;
            }
#pragma warning disable CA1031 // An exception can't cross SQLite's native frames; it's thrown again above.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                stepFailure = exception;
                return 1;
            }
        }
    }
}

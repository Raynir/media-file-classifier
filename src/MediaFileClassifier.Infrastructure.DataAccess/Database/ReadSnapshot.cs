using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database;

/// <summary>
/// Read transactions, for reads whose queries must see the same state of the library.
/// </summary>
internal static class ReadSnapshot
{
    /// <summary>
    /// Begins a deferred transaction, which takes its snapshot at the first read. EF's own <c>BeginTransactionAsync</c>
    /// would take the write lock, so the read would wait for a running write such as a package merge, and fail when that
    /// takes too long.
    /// </summary>
    /// <param name="db">A context that only reads.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The transaction; dispose it when the reads are done.</returns>
    public static async Task<SqliteTransaction> BeginSnapshotAsync(this LibraryDbContext db, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
        await db.Database.UseTransactionAsync(snapshot, cancellationToken).ConfigureAwait(false);
        return snapshot;
    }
}

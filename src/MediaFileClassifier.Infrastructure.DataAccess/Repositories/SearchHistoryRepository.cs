using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Stores the recent searches of a library (E09-S08). Recording replaces the same search and trims the list in one writer
/// transaction, so the list never holds a search twice or more than the entries kept.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
/// <param name="writer">Writer of the library.</param>
/// <param name="logger">Logs listeners of <see cref="Changed"/> that fail.</param>
internal sealed partial class SearchHistoryRepository(
    LibraryConnectionFactory connections,
    LibraryWriter writer,
    ILogger<SearchHistoryRepository> logger) : ISearchHistoryRepository
{
    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public async Task RecordAsync(SearchHistoryEntry entry, int keep = SearchHistoryEntry.MaxEntries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(keep);

        await writer.ExecuteAsync(
            async (db, token) =>
            {
                await db.SearchHistory.Where(old => old.MatchKey == entry.MatchKey || old.Id == entry.Id).ExecuteDeleteAsync(token).ConfigureAwait(false);
                db.SearchHistory.Add(entry);
                await db.SaveChangesAsync(token).ConfigureAwait(false);

                // The oldest beyond the kept number fall away; equal times keep the newer ID (IDs are version 7 GUIDs).
                var kept = db.SearchHistory.OrderByDescending(old => old.ExecutedAt).ThenByDescending(old => old.Id).Take(keep).Select(old => old.Id);
                await db.SearchHistory.Where(old => !kept.Contains(old.Id)).ExecuteDeleteAsync(token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged();
    }

    /// <inheritdoc />
    public Task<SearchHistoryEntry?> FindAsync(string matchKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(matchKey);
        return connections.ReadAsync(
            (db, token) => db.SearchHistory.AsNoTracking().SingleOrDefaultAsync(entry => entry.MatchKey == matchKey, token),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SearchHistoryEntry>> GetRecentAsync(int limit = SearchHistoryEntry.MaxEntries, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        return connections.ReadAsync<IReadOnlyList<SearchHistoryEntry>>(
            async (db, token) => await db.SearchHistory.AsNoTracking()
                .OrderByDescending(entry => entry.ExecutedAt)
                .ThenByDescending(entry => entry.Id)
                .Take(limit)
                .ToListAsync(token)
                .ConfigureAwait(false),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> RemoveAsync(Id<SearchHistoryEntry> id, CancellationToken cancellationToken = default)
    {
        var removed = await writer.ExecuteAsync(
            (db, token) => db.SearchHistory.Where(entry => entry.Id == id).ExecuteDeleteAsync(token),
            cancellationToken).ConfigureAwait(false);
        if (removed > 0)
        {
            RaiseChanged();
        }

        return removed > 0;
    }

    /// <inheritdoc />
    public async Task<int> ClearAsync(CancellationToken cancellationToken = default)
    {
        var removed = await writer.ExecuteAsync((db, token) => db.SearchHistory.ExecuteDeleteAsync(token), cancellationToken).ConfigureAwait(false);
        if (removed > 0)
        {
            RaiseChanged();
        }

        return removed;
    }

    /// <inheritdoc />
    public Task<IReadOnlySet<string>> GetImageFilesAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlySet<string>>(
            async (db, token) => (await db.SearchHistory.AsNoTracking()
                .Where(entry => entry.ImageFile != null)
                .Select(entry => entry.ImageFile!)
                .ToListAsync(token)
                .ConfigureAwait(false)).ToHashSet(StringComparer.OrdinalIgnoreCase),
            cancellationToken);

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not OperationCanceledException)
        {
            LogListenerFailed(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A listener of the search history failed")]
    private partial void LogListenerFailed(Exception exception);
}

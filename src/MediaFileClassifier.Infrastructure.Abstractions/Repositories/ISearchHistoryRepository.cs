using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// The recent searches of a library (E09-S08, D777): newest first, at most <see cref="SearchHistoryEntry.MaxEntries"/>.
/// </summary>
public interface ISearchHistoryRepository
{
    /// <summary>
    /// Raised after an entry was recorded or removed, or the history cleared. Listeners may run on any thread.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Records a search: an entry with the same <see cref="SearchHistoryEntry.MatchKey"/> is replaced, so the search moves
    /// to the top, and the oldest entries beyond <paramref name="keep"/> are deleted, all in one write.
    /// </summary>
    /// <param name="entry">The search.</param>
    /// <param name="keep">How many entries to keep.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the entry is stored.</returns>
    Task RecordAsync(SearchHistoryEntry entry, int keep = SearchHistoryEntry.MaxEntries, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the entry of a search.
    /// </summary>
    /// <param name="matchKey">The search's <see cref="SearchHistoryEntry.MatchKey"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entry, or <see langword="null"/> when the search isn't in the history.</returns>
    Task<SearchHistoryEntry?> FindAsync(string matchKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the newest entries.
    /// </summary>
    /// <param name="limit">The most entries to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries, newest first.</returns>
    Task<IReadOnlyList<SearchHistoryEntry>> GetRecentAsync(int limit = SearchHistoryEntry.MaxEntries, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes one entry.
    /// </summary>
    /// <param name="id">The entry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> if it was there.</returns>
    Task<bool> RemoveAsync(Id<SearchHistoryEntry> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes every entry.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of entries removed.</returns>
    Task<int> ClearAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the stored pictures the entries still use, so the others can be deleted.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The file names, case ignored.</returns>
    Task<IReadOnlySet<string>> GetImageFilesAsync(CancellationToken cancellationToken = default);
}

using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Ui.Tests.Search.History;

/// <summary>
/// A search history of a fake library that only raises <see cref="Changed"/>: the section reads and writes through
/// use cases, which the tests answer with a fake sender.
/// </summary>
internal sealed class FakeSearchHistoryEvents : ISearchHistoryRepository
{
    public event EventHandler? Changed;

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public Task RecordAsync(SearchHistoryEntry entry, int keep = SearchHistoryEntry.MaxEntries, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<SearchHistoryEntry?> FindAsync(string matchKey, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<SearchHistoryEntry>> GetRecentAsync(int limit = SearchHistoryEntry.MaxEntries, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<bool> RemoveAsync(Id<SearchHistoryEntry> id, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<int> ClearAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlySet<string>> GetImageFilesAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

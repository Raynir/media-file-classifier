using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Stores saved searches (E09-S09-T01). The name check runs inside the writer transaction. Saved searches are few, so
/// names are compared here rather than in SQL, whose <c>lower()</c> only knows ASCII.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
/// <param name="writer">Writer of the library.</param>
/// <param name="logger">Logs listeners of <see cref="Changed"/> that fail.</param>
internal sealed partial class SavedSearchRepository(
    LibraryConnectionFactory connections,
    LibraryWriter writer,
    ILogger<SavedSearchRepository> logger) : ISavedSearchRepository
{
    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public Task<IReadOnlyList<SavedSearch>> GetAllAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<SavedSearch>>(
            async (db, token) => await db.SavedSearches.AsNoTracking().ToListAsync(token).ConfigureAwait(false),
            cancellationToken);

    // Compared in the query, so the list doesn't load the pictures: an empty blob is no picture (MFC-1148).
    private static readonly byte[] EmptyBlob = [];

    /// <inheritdoc />
    public Task<IReadOnlyList<SavedSearchListing>> GetListingsAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<SavedSearchListing>>(
            async (db, token) => await db.SavedSearches.AsNoTracking()
                .Select(search => new SavedSearchListing(
                    search.Id,
                    search.Name,
                    EF.Property<SavedSearchKind>(search, "Kind"),
                    EF.Property<IReadOnlyList<Id<MediaItem>>>(search, "SimilarItemIds"),
                    EF.Property<string?>(search, "SimilarName"),
                    EF.Property<string?>(search, "ImageName"),
                    EF.Property<byte[]?>(search, "ImageCopy") != null
                        && EF.Property<byte[]?>(search, "ImageCopy") != EmptyBlob
                        && EF.Property<float[]?>(search, "ImageEmbedding") != null
                        && EF.Property<Id<ModelRegistration>?>(search, "ImageModelId") != null))
                .ToListAsync(token).ConfigureAwait(false),
            cancellationToken);

    /// <inheritdoc />
    public Task<SavedSearch?> GetAsync(Id<SavedSearch> id, CancellationToken cancellationToken = default) =>
        connections.ReadAsync(
            (db, token) => db.SavedSearches.AsNoTracking().SingleOrDefaultAsync(search => search.Id == id, token),
            cancellationToken);

    /// <inheritdoc />
    public async Task<bool> AddAsync(SavedSearch search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);

        var added = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await IsNameTakenAsync(db, search.Name, search.Id, token).ConfigureAwait(false))
                {
                    return false;
                }

                db.SavedSearches.Add(search);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (added)
        {
            RaiseChanged();
        }

        return added;
    }

    /// <inheritdoc />
    public async Task<SavedSearchWriteOutcome> RenameAsync(Id<SavedSearch> id, string name, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var outcome = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.SavedSearches.SingleOrDefaultAsync(search => search.Id == id, token).ConfigureAwait(false) is not { } search)
                {
                    return SavedSearchWriteOutcome.NotFound;
                }

                if (await IsNameTakenAsync(db, name, id, token).ConfigureAwait(false))
                {
                    return SavedSearchWriteOutcome.NameTaken;
                }

                search.Rename(name, now);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return SavedSearchWriteOutcome.Done;
            },
            cancellationToken).ConfigureAwait(false);
        if (outcome == SavedSearchWriteOutcome.Done)
        {
            RaiseChanged();
        }

        return outcome;
    }

    /// <inheritdoc />
    public async Task<bool> UpdateAsync(Id<SavedSearch> id, SavedSearchQuery query, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var updated = await writer.ExecuteAsync(
            async (db, token) =>
            {
                if (await db.SavedSearches.SingleOrDefaultAsync(search => search.Id == id, token).ConfigureAwait(false) is not { } search)
                {
                    return false;
                }

                search.Update(query, now);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (updated)
        {
            RaiseChanged();
        }

        return updated;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Id<SavedSearch> id, CancellationToken cancellationToken = default)
    {
        var deleted = await writer.ExecuteAsync(
            async (db, token) => await db.SavedSearches.Where(search => search.Id == id).ExecuteDeleteAsync(token).ConfigureAwait(false) > 0,
            cancellationToken).ConfigureAwait(false);
        if (deleted)
        {
            RaiseChanged();
        }

        return deleted;
    }

    private static async Task<bool> IsNameTakenAsync(LibraryDbContext db, string name, Id<SavedSearch> self, CancellationToken cancellationToken)
    {
        var names = await db.SavedSearches
            .Where(search => search.Id != self)
            .Select(search => search.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return names.Any(other => SavedSearch.IsSameName(other, name));
    }

    /// <summary>
    /// Raises <see cref="Changed"/>, also after a library package merge, which writes the table itself.
    /// </summary>
    internal void RaiseChanged()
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

    [LoggerMessage(Level = LogLevel.Error, Message = "A listener of the saved searches failed")]
    private partial void LogListenerFailed(Exception exception);
}

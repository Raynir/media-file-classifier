using System.Runtime.CompilerServices;
using System.Text.Json;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Stores embeddings (D067) and tells the in-memory vector index about every commit through <see cref="Changed"/>.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
/// <param name="writer">Writer of the library.</param>
internal sealed class EmbeddingRepository(LibraryConnectionFactory connections, LibraryWriter writer) : IEmbeddingRepository
{
    /// <inheritdoc />
    public event EventHandler<EmbeddingsChangedEventArgs>? Changed;

    /// <inheritdoc />
    public Task ReplaceAsync(
        Id<MediaItem> itemId,
        Id<ModelRegistration> modelId,
        IReadOnlyList<Embedding> embeddings,
        CancellationToken cancellationToken = default) =>
        ReplaceAsync(itemId, modelId, embeddings, removeOtherModels: false, cancellationToken);

    /// <inheritdoc />
    public async Task ReplaceAsync(
        Id<MediaItem> itemId,
        Id<ModelRegistration> modelId,
        IReadOnlyList<Embedding> embeddings,
        bool removeOtherModels,
        CancellationToken cancellationToken = default)
    {
        var change = new ItemEmbeddings(itemId, modelId, embeddings);
        Validate(change);
        var committed = await writer.ExecuteAsync((db, token) => WriteAsync(db, [change], removeOtherModels, token), RaiseChanged, cancellationToken).ConfigureAwait(false);
        if (committed.Count == 0)
        {
            throw new KeyNotFoundException($"Media item {itemId} doesn't exist.");
        }
    }

    /// <inheritdoc />
    public async Task ReplaceRangeAsync(IReadOnlyList<ItemEmbeddings> changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        foreach (var change in changes)
        {
            Validate(change);
        }

        // The last change of an item and model wins, as if they were written one after another.
        var latest = changes
            .Select((change, order) => (change, order))
            .GroupBy(entry => (entry.change.ItemId, entry.change.ModelId))
            .Select(group => group.MaxBy(entry => entry.order))
            .OrderBy(entry => entry.order)
            .Select(entry => entry.change)
            .ToList();
        foreach (var batch in latest.Chunk(MediaItemRepository.BatchSize))
        {
            await writer.ExecuteAsync((db, token) => WriteAsync(db, batch, false, token), RaiseChanged, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<ModelRegistration>>> GetModelsInUseAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<Id<ModelRegistration>>>(
            async (db, token) => await db.Embeddings.AsNoTracking().Select(embedding => embedding.ModelId).Distinct().ToListAsync(token).ConfigureAwait(false),
            cancellationToken);

    /// <inheritdoc />
    public Task<EmbeddingMigrationProgress> GetMigrationProgressAsync(
        Id<ModelRegistration> oldModelId,
        IReadOnlyCollection<Id<ModelRegistration>> newModelIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(newModelIds);
        var newModels = newModelIds.ToList();
        return connections.ReadAsync(
            async (db, token) =>
            {
                var withOld = db.Embeddings.AsNoTracking()
                    .Where(embedding => embedding.ModelId == oldModelId)
                    .Select(embedding => embedding.ItemId)
                    .Distinct()
                    .Where(itemId => db.MediaItems.Any(item => item.Id == itemId && item.Status != MediaItemStatus.Missing))
                    .Where(itemId => !db.ItemPairs.Any(pair => pair.ItemId == itemId)); // Hidden items aren't analyzed again.
                var old = await withOld.CountAsync(token).ConfigureAwait(false);
                var both = newModels.Count == 0
                    ? 0
                    : await withOld.Where(itemId => db.Embeddings.Any(embedding => embedding.ItemId == itemId && newModels.Contains(embedding.ModelId)))
                        .CountAsync(token).ConfigureAwait(false);
                return new EmbeddingMigrationProgress(old, both);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<EmbeddingModelRows>> GetModelRowCountsAsync(
        IReadOnlyCollection<Id<IndexedFolder>>? folderIds,
        IReadOnlyCollection<Id<MediaItem>>? itemIds,
        CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<EmbeddingModelRows>>(
            async (db, token) =>
            {
                var totals = new Dictionary<Id<ModelRegistration>, (int Rows, int Dimension)>();
                void Add(IEnumerable<(Id<ModelRegistration> ModelId, int Rows, int Dimension)> rows)
                {
                    foreach (var (modelId, count, dimension) in rows)
                    {
                        totals[modelId] = totals.TryGetValue(modelId, out var seen) ? (seen.Rows + count, Math.Max(seen.Dimension, dimension)) : (count, dimension);
                    }
                }

                // Chunked, so a big selection stays under SQLite's parameter limit.
                foreach (var chunk in itemIds is null ? [null] : itemIds.Chunk(500).Select(items => (IReadOnlyCollection<Id<MediaItem>>?)items))
                {
                    var rows = from embedding in db.Embeddings.AsNoTracking()
                               join item in db.MediaItems.AsNoTracking() on embedding.ItemId equals item.Id
                               where item.Status != MediaItemStatus.Excluded
                               select new { embedding, item };
                    if (folderIds is not null)
                    {
                        var folders = folderIds.ToList();
                        rows = rows.Where(row => folders.Contains(row.item.FolderId));
                    }

                    if (chunk is not null)
                    {
                        var items = chunk.ToList();
                        rows = rows.Where(row => items.Contains(row.item.Id));
                    }

                    var grouped = await rows.GroupBy(row => row.embedding.ModelId)
                        .Select(group => new { ModelId = group.Key, Rows = group.Count(), Dimension = group.Max(row => row.embedding.Dimension) })
                        .ToListAsync(token).ConfigureAwait(false);
                    Add(grouped.Select(group => (group.ModelId, group.Rows, group.Dimension)));
                }

                return [.. totals.Select(pair => new EmbeddingModelRows(pair.Key, pair.Value.Rows, pair.Value.Dimension))];
            },
            cancellationToken);

    /// <inheritdoc />
    public async Task<int> RemoveSupersededAsync(IReadOnlyCollection<Id<ModelRegistration>> keptModelIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keptModelIds);
        if (keptModelIds.Count == 0)
        {
            return 0;
        }

        var kept = keptModelIds.ToList();
        var removed = 0;
        while (true)
        {
            // Counted from the rows deleted, not the committed changes: an item without a search document has no change.
            var processed = new StrongBox<int>();
            await writer.ExecuteAsync((db, token) => RemoveBatchAsync(db, kept, processed, token), RaiseChanged, cancellationToken).ConfigureAwait(false);
            if (processed.Value == 0)
            {
                return removed;
            }

            removed += processed.Value;
        }
    }

    /// <inheritdoc />
    public async Task<int> RemoveForItemsAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        var removed = 0;
        foreach (var batch in itemIds.Distinct().Chunk(MediaItemRepository.BatchSize))
        {
            var processed = new StrongBox<int>();
            await writer.ExecuteAsync((db, token) => RemoveItemsBatchAsync(db, batch, processed, token), RaiseChanged, cancellationToken).ConfigureAwait(false);
            removed += processed.Value;
        }

        return removed;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Embedding>> GetAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<Embedding>>(
            async (db, token) => await db.Embeddings.Where(embedding => embedding.ItemId == itemId).ToListAsync(token).ConfigureAwait(false),
            cancellationToken);

    /// <inheritdoc />
    public Task ReadAllVectorsAsync(StoredVectorVisitor visitor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(visitor);

        return connections.ReadAsync(
            async (db, token) =>
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();

                // The (model_id, item_id) index gives the grouping; only each item's few vectors are sorted.
                command.CommandText = """
                    SELECT e."model_id", d."doc_id", e."item_id", e."dimension", e."vector", k."timestamp"
                    FROM "embedding" e
                    JOIN "search_document" d ON d."item_id" = e."item_id"
                    LEFT JOIN "keyframe" k ON k."id" = e."keyframe_id"
                    ORDER BY e."model_id", e."item_id", e."keyframe_id" IS NOT NULL, k."index"
                    """;
                await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
                var buffer = Array.Empty<byte>();
                string? modelText = null;
                var modelId = default(Id<ModelRegistration>);
                string? itemText = null;
                var itemId = default(Id<MediaItem>);
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    var currentModel = reader.GetString(0);
                    if (currentModel != modelText)
                    {
                        modelText = currentModel;
                        modelId = Id<ModelRegistration>.Parse(currentModel);
                    }

                    var currentItem = reader.GetString(2);
                    if (currentItem != itemText)
                    {
                        itemText = currentItem;
                        itemId = Id<MediaItem>.Parse(currentItem);
                    }

                    var length = (int)reader.GetBytes(4, 0, null, 0, 0);
                    if (buffer.Length < length)
                    {
                        buffer = new byte[length];
                    }

                    reader.GetBytes(4, 0, buffer, 0, length);
                    TimeSpan? keyframeTime = reader.IsDBNull(5) ? null : TimeSpan.FromMilliseconds(reader.GetInt64(5));
                    var vector = new StoredVector(modelId, checked((int)reader.GetInt64(1)), itemId, reader.GetInt32(3), keyframeTime);
                    visitor(in vector, buffer.AsSpan(0, length));
                }

                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// Raises <see cref="Changed"/> for embeddings that a library package merge wrote and committed. They're read back
    /// in batches on the writer, so a large merge doesn't keep every vector in memory, and a change made since then is
    /// announced as it is now, in order.
    /// </summary>
    /// <param name="written">The items and models written.</param>
    /// <returns>A task that completes when every batch was announced.</returns>
    internal async Task AnnounceAsync(IReadOnlyList<(Id<MediaItem> ItemId, Id<ModelRegistration> ModelId)> written)
    {
        foreach (var batch in written.Distinct().Chunk(MediaItemRepository.BatchSize))
        {
            await writer.ExecuteAsync((db, token) => ReadCommittedAsync(db, batch, token), RaiseChanged, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<IReadOnlyList<CommittedEmbeddings>> ReadCommittedAsync(
        LibraryDbContext db,
        (Id<MediaItem> ItemId, Id<ModelRegistration> ModelId)[] written,
        CancellationToken cancellationToken)
    {
        var itemIds = written.Select(pair => pair.ItemId).Distinct().ToList();
        var documents = await ReadDocumentIdsAsync(db, itemIds, cancellationToken).ConfigureAwait(false);
        var embeddings = (await db.Embeddings.AsNoTracking().Where(embedding => itemIds.Contains(embedding.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(embedding => (embedding.ItemId, embedding.ModelId));
        var keyframes = await db.Keyframes.AsNoTracking().Where(keyframe => itemIds.Contains(keyframe.ItemId))
            .ToDictionaryAsync(keyframe => keyframe.Id, cancellationToken).ConfigureAwait(false);
        return
        [
            .. written.Where(pair => documents.ContainsKey(pair.ItemId)).Select(pair =>
            {
                var ordered = embeddings[pair]
                    .OrderBy(embedding => embedding.KeyframeId is { } id && keyframes.TryGetValue(id, out var frame) ? frame.Index : -1)
                    .ToList();
                return new CommittedEmbeddings(documents[pair.ItemId], new ItemEmbeddings(pair.ItemId, pair.ModelId, ordered))
                {
                    KeyframeTimes = ordered.Select(embedding => embedding.KeyframeId).OfType<Id<Keyframe>>().Distinct()
                        .Where(keyframes.ContainsKey).ToDictionary(id => id, id => keyframes[id].Timestamp),
                };
            }),
        ];
    }

    private static void Validate(ItemEmbeddings change)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(change.Embeddings);
        foreach (var embedding in change.Embeddings)
        {
            if (embedding.ItemId != change.ItemId || embedding.ModelId != change.ModelId)
            {
                throw new ArgumentException($"Embedding {embedding.Id} doesn't belong to item {change.ItemId} and model {change.ModelId}.", nameof(change));
            }
        }
    }

    // One batch of RemoveSupersededAsync: up to a batch of items that have a kept model's vectors and others too.
    private static async Task<IReadOnlyList<CommittedEmbeddings>> RemoveBatchAsync(
        LibraryDbContext db,
        List<Id<ModelRegistration>> kept,
        StrongBox<int> processed,
        CancellationToken cancellationToken)
    {
        var superseded = db.Embeddings.AsNoTracking()
            .Where(embedding => !kept.Contains(embedding.ModelId))
            .Where(embedding => db.Embeddings.Any(other => other.ItemId == embedding.ItemId && kept.Contains(other.ModelId)));
        var itemIds = await superseded.Select(embedding => embedding.ItemId).Distinct().Take(MediaItemRepository.BatchSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        processed.Value = itemIds.Count;
        if (itemIds.Count == 0)
        {
            return [];
        }

        var pairs = await superseded.Where(embedding => itemIds.Contains(embedding.ItemId))
            .Select(embedding => new { embedding.ItemId, embedding.ModelId })
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        await db.Embeddings.Where(embedding => itemIds.Contains(embedding.ItemId) && !kept.Contains(embedding.ModelId))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var documents = await ReadDocumentIdsAsync(db, itemIds, cancellationToken).ConfigureAwait(false);
        return [.. pairs
            .Where(pair => documents.ContainsKey(pair.ItemId))
            .Select(pair => new CommittedEmbeddings(documents[pair.ItemId], new ItemEmbeddings(pair.ItemId, pair.ModelId, [])))];
    }

    // One batch of RemoveForItemsAsync: every vector of the batch's items.
    private static async Task<IReadOnlyList<CommittedEmbeddings>> RemoveItemsBatchAsync(
        LibraryDbContext db,
        Id<MediaItem>[] itemIds,
        StrongBox<int> processed,
        CancellationToken cancellationToken)
    {
        var pairs = await db.Embeddings.AsNoTracking()
            .Where(embedding => itemIds.Contains(embedding.ItemId))
            .Select(embedding => new { embedding.ItemId, embedding.ModelId })
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        processed.Value = pairs.Select(pair => pair.ItemId).Distinct().Count();
        if (pairs.Count == 0)
        {
            return [];
        }

        await db.Embeddings.Where(embedding => itemIds.Contains(embedding.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var documents = await ReadDocumentIdsAsync(db, pairs.Select(pair => pair.ItemId), cancellationToken).ConfigureAwait(false);
        return [.. pairs
            .Where(pair => documents.ContainsKey(pair.ItemId))
            .Select(pair => new CommittedEmbeddings(documents[pair.ItemId], new ItemEmbeddings(pair.ItemId, pair.ModelId, [])))];
    }

    internal static async Task<IReadOnlyList<CommittedEmbeddings>> WriteAsync(
        LibraryDbContext db,
        IReadOnlyList<ItemEmbeddings> changes,
        bool removeOtherModels,
        CancellationToken cancellationToken)
    {
        var documents = await ReadDocumentIdsAsync(db, changes.Select(change => change.ItemId), cancellationToken).ConfigureAwait(false);
        var keyframeIds = changes.SelectMany(change => change.Embeddings).Select(embedding => embedding.KeyframeId).OfType<Id<Keyframe>>().ToList();
        var keyframes = keyframeIds.Count == 0
            ? []
            : await db.Keyframes.AsNoTracking().Where(keyframe => keyframeIds.Contains(keyframe.Id))
                .ToDictionaryAsync(keyframe => keyframe.Id, cancellationToken).ConfigureAwait(false);

        var committed = new List<CommittedEmbeddings>();
        foreach (var change in changes)
        {
            if (!documents.TryGetValue(change.ItemId, out var document))
            {
                continue;
            }

            await db.Embeddings.Where(embedding => embedding.ItemId == change.ItemId && embedding.ModelId == change.ModelId)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            if (removeOtherModels)
            {
                var others = await db.Embeddings.AsNoTracking()
                    .Where(embedding => embedding.ItemId == change.ItemId && embedding.ModelId != change.ModelId)
                    .Select(embedding => embedding.ModelId)
                    .Distinct()
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                if (others.Count > 0)
                {
                    await db.Embeddings.Where(embedding => embedding.ItemId == change.ItemId && embedding.ModelId != change.ModelId)
                        .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                    committed.AddRange(others.Select(other => new CommittedEmbeddings(document, new ItemEmbeddings(change.ItemId, other, []))));
                }
            }

            // The order the index keeps and the load reads: whole item first, then keyframes in order.
            var ordered = change.Embeddings
                .OrderBy(embedding => embedding.KeyframeId is not null)
                .ThenBy(embedding => embedding.KeyframeId is { } keyframe ? keyframes.GetValueOrDefault(keyframe)?.Index ?? 0 : -1)
                .ToList();
            db.Embeddings.AddRange(ordered);
            var times = ordered
                .Select(embedding => embedding.KeyframeId is { } keyframe && keyframes.TryGetValue(keyframe, out var frame) ? frame : null)
                .OfType<Keyframe>()
                .ToDictionary(frame => frame.Id, frame => frame.Timestamp);
            committed.Add(new CommittedEmbeddings(document, change with { Embeddings = ordered }) { KeyframeTimes = times });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        db.ChangeTracker.Clear();
        return committed;
    }

    private static async Task<Dictionary<Id<MediaItem>, int>> ReadDocumentIdsAsync(
        LibraryDbContext db,
        IEnumerable<Id<MediaItem>> itemIds,
        CancellationToken cancellationToken)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            SELECT "doc_id", "item_id" FROM "search_document" WHERE "item_id" IN (SELECT "value" FROM json_each($items))
            """;
        command.Parameters.Add(new SqliteParameter("$items", JsonSerializer.Serialize(itemIds.Select(id => id.ToString()).Distinct())));
        var documents = new Dictionary<Id<MediaItem>, int>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            documents[Id<MediaItem>.Parse(reader.GetString(1))] = checked((int)reader.GetInt64(0));
        }

        return documents;
    }

    // Runs on the writer right after the commit, so listeners see the commits in order (D067).
    private void RaiseChanged(IReadOnlyList<CommittedEmbeddings> committed)
    {
        if (committed.Count > 0)
        {
            Changed?.Invoke(this, new EmbeddingsChangedEventArgs(committed));
        }
    }
}

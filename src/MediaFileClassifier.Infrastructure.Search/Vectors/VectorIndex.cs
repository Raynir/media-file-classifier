using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;

namespace MediaFileClassifier.Infrastructure.Search.Vectors;

/// <summary>
/// The in-memory vector index of a library (D067): one <see cref="ModelVectors"/> per embedding model. SQLite is the
/// source of truth and this is a cache: it's loaded from the database and then updated after each committed
/// embedding write. Searches run in parallel with each other; updates wait for running searches.
/// </summary>
internal sealed class VectorIndex : IDisposable
{
    private readonly ReaderWriterLockSlim gate = new();
    private readonly Dictionary<Id<ModelRegistration>, ModelVectors> models = [];

    /// <summary>
    /// Gets the number of items the load left out because their stored vectors don't fit their model.
    /// </summary>
    public int SkippedItems { get; private set; }

    /// <summary>
    /// Gets the number of vectors of every model.
    /// </summary>
    public int VectorCount
    {
        get
        {
            gate.EnterReadLock();
            try
            {
                return models.Values.Sum(model => model.VectorCount);
            }
            finally
            {
                gate.ExitReadLock();
            }
        }
    }

    /// <summary>
    /// Loads every stored vector.
    /// </summary>
    /// <param name="embeddings">The library's embeddings.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The index.</returns>
    public static async Task<VectorIndex> LoadAsync(IEmbeddingRepository embeddings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(embeddings);

        var index = new VectorIndex();
        var loader = new Loader(index);
        await embeddings.ReadAllVectorsAsync(loader.Visit, cancellationToken).ConfigureAwait(false);
        loader.Flush();
        return index;
    }

    /// <summary>
    /// Applies committed embedding writes.
    /// </summary>
    /// <param name="changes">The changes, in commit order.</param>
    public void Apply(IReadOnlyList<CommittedEmbeddings> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        gate.EnterWriteLock();
        try
        {
            foreach (var change in changes)
            {
                var (itemId, modelId, list) = change.Embeddings;
                if (list.Count == 0)
                {
                    if (models.TryGetValue(modelId, out var existing))
                    {
                        existing.Remove(change.DocumentId);
                    }

                    continue;
                }

                var dimension = list[0].Dimension;
                var model = GetOrAddModel(modelId, dimension);
                var values = new float[list.Count * dimension];
                var keyframeTimes = new int[list.Count];
                for (var i = 0; i < list.Count; i++)
                {
                    list[i].Vector.Span.CopyTo(values.AsSpan(i * dimension, dimension));
                    keyframeTimes[i] = list[i].KeyframeId is { } keyframe && change.KeyframeTimes.TryGetValue(keyframe, out var time) ? ToMilliseconds(time) : -1;
                }

                model.Upsert(change.DocumentId, itemId, values, keyframeTimes);
            }
        }
        finally
        {
            gate.ExitWriteLock();
        }
    }

    /// <summary>
    /// Finds the items most similar to a query vector, among its model's vectors only.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="k">Number of items to return.</param>
    /// <param name="mask">Which document IDs may be returned, indexed by document ID; <c>null</c> for all.</param>
    /// <returns>The items, most similar first. Empty if the model has no vectors, or if the item of a "find similar"
    /// query has none.</returns>
    /// <exception cref="ArgumentException">The query's dimension doesn't match the model's vectors.</exception>
    public IReadOnlyList<VectorHit> Search(SearchVector query, int k, bool[]? mask)
    {
        ArgumentNullException.ThrowIfNull(query);

        gate.EnterReadLock();
        try
        {
            if (!models.TryGetValue(query.ModelId, out var model))
            {
                return [];
            }

            if (!TryResolve(model, query, out var vector, out var exclude))
            {
                return [];
            }

            return model.Search(vector.Span, k, mask, exclude, Environment.ProcessorCount);
        }
        finally
        {
            gate.ExitReadLock();
        }
    }

    /// <summary>
    /// Counts the items a search of one model skips (D051): those the mask allows that have vectors of another model
    /// but none of this one, because they were analyzed with an older model (E06-S07-T05).
    /// </summary>
    /// <param name="modelId">The model searched.</param>
    /// <param name="mask">Which document IDs may be returned, indexed by document ID; <c>null</c> for all.</param>
    /// <returns>The number of items.</returns>
    public int CountWithoutModel(Id<ModelRegistration> modelId, bool[]? mask)
    {
        gate.EnterReadLock();
        try
        {
            models.TryGetValue(modelId, out var searched);
            if (models.Count == 0 || (models.Count == 1 && searched is not null))
            {
                return 0;
            }

            // Usually one other model: an item can't be counted twice, so no set is needed.
            var others = models.Where(pair => pair.Key != modelId).Select(pair => pair.Value).ToList();
            var count = 0;
            var skipped = others.Count > 1 ? new HashSet<int>() : null;
            foreach (var other in others)
            {
                foreach (var document in other.DocumentIds)
                {
                    if ((mask is null || (document < mask.Length && mask[document])) && searched?.Contains(document) != true
                        && (skipped is null || skipped.Add(document)))
                    {
                        count++;
                    }
                }
            }

            return count;
        }
        finally
        {
            gate.ExitReadLock();
        }
    }

    /// <summary>
    /// Gets the query's mean similarity over the items of its model (see <see cref="ModelVectors.MeanSimilarity"/>).
    /// </summary>
    /// <param name="query">The query.</param>
    /// <returns>The mean similarity, or 0 when the model or the "find similar" item has no vectors.</returns>
    public float MeanSimilarity(SearchVector query)
    {
        ArgumentNullException.ThrowIfNull(query);

        gate.EnterReadLock();
        try
        {
            if (!models.TryGetValue(query.ModelId, out var model))
            {
                return 0;
            }

            return TryResolve(model, query, out var vector, out _) ? model.MeanSimilarity(vector.Span) : 0;
        }
        finally
        {
            gate.ExitReadLock();
        }
    }

    /// <summary>
    /// Counts the items of a query from items that have vectors of its model.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <returns>The number of items; 0 for a query from a vector, or when the model has no vectors.</returns>
    public int CountQueryItems(SearchVector query)
    {
        ArgumentNullException.ThrowIfNull(query);

        gate.EnterReadLock();
        try
        {
            return models.TryGetValue(query.ModelId, out var model) ? query.ItemIds.Count(model.HasItem) : 0;
        }
        finally
        {
            gate.ExitReadLock();
        }
    }

    // The vector to score and the documents to leave out. A query from items is the normalised mean of their first
    // vectors of the model, so a single item scores exactly as itself; false when none of them has one.
    private static bool TryResolve(ModelVectors model, SearchVector query, out ReadOnlyMemory<float> vector, out IReadOnlySet<int>? exclude)
    {
        vector = query.Vector;
        exclude = null;
        if (query.ItemIds.Count == 0)
        {
            return true;
        }

        var documents = new HashSet<int>();
        float[]? sum = null;
        var count = 0;
        foreach (var itemId in query.ItemIds)
        {
            if (model.GetFirstVector(itemId, out var document) is not { } first)
            {
                continue;
            }

            documents.Add(document);
            count++;
            if (sum is null)
            {
                sum = first;
            }
            else
            {
                TensorPrimitives.Add(sum, first, sum);
            }
        }

        if (sum is null)
        {
            return false;
        }

        exclude = documents;
        if (count > 1)
        {
            var norm = TensorPrimitives.Norm(sum);
            if (norm == 0 || !float.IsFinite(norm))
            {
                return false;
            }

            TensorPrimitives.Divide(sum, norm, sum);
        }

        vector = sum;
        return true;
    }

    /// <summary>
    /// Finds the items whose best vector is most similar to an item's first vector (E12-S02).
    /// </summary>
    /// <param name="modelId">The model.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="count">Most items to return.</param>
    /// <param name="minSimilarity">Smallest similarity to return.</param>
    /// <returns>The items, most similar first; empty if the item has no vector of the model.</returns>
    public IReadOnlyList<ItemSimilarity> FindNearest(Id<ModelRegistration> modelId, Id<MediaItem> itemId, int count, float minSimilarity)
    {
        gate.EnterReadLock();
        try
        {
            if (!models.TryGetValue(modelId, out var model) || model.GetFirstVector(itemId, out var document) is not { } vector)
            {
                return [];
            }

            return [.. model.Search(vector, count, null, new HashSet<int> { document }, Environment.ProcessorCount)
                .Where(hit => hit.Similarity >= minSimilarity)
                .Select(hit => new ItemSimilarity(hit.ItemId, hit.Similarity))];
        }
        finally
        {
            gate.ExitReadLock();
        }
    }

    /// <summary>
    /// Gets the cosine similarity of two items' first vectors (E12-S02). The vectors are L2-normalised (D067).
    /// </summary>
    /// <param name="modelId">The model.</param>
    /// <param name="first">One item.</param>
    /// <param name="second">The other item.</param>
    /// <returns>The similarity, or <see cref="float.NaN"/> when either item has no vector of the model.</returns>
    public float GetSimilarity(Id<ModelRegistration> modelId, Id<MediaItem> first, Id<MediaItem> second)
    {
        gate.EnterReadLock();
        try
        {
            return models.TryGetValue(modelId, out var model)
                && model.GetFirstVector(first, out _) is { } a
                && model.GetFirstVector(second, out _) is { } b
                ? TensorPrimitives.Dot(a, b)
                : float.NaN;
        }
        finally
        {
            gate.ExitReadLock();
        }
    }

    /// <inheritdoc />
    public void Dispose() => gate.Dispose();

    private ModelVectors GetOrAddModel(Id<ModelRegistration> modelId, int dimension)
    {
        if (models.TryGetValue(modelId, out var model))
        {
            if (model.Dimension != dimension)
            {
                throw new InvalidOperationException($"Model {modelId} has {model.Dimension}-value vectors, not {dimension}.");
            }

            return model;
        }

        model = new ModelVectors(dimension);
        models.Add(modelId, model);
        return model;
    }

    // Keyframe times are kept as milliseconds, which reach 24 days; a longer time can't be a keyframe's.
    private static int ToMilliseconds(TimeSpan time) => (int)Math.Clamp((long)time.TotalMilliseconds, -1, int.MaxValue);

    /// <summary>
    /// Collects each item's adjacent vectors from the load, and adds them together.
    /// </summary>
    /// <param name="index">The index being loaded.</param>
    private sealed class Loader(VectorIndex index)
    {
        private readonly List<int> keyframeTimes = [];
        private byte[] buffer = new byte[4096];
        private int length;
        private StoredVector current;
        private bool hasCurrent;

        public void Visit(in StoredVector vector, ReadOnlySpan<byte> halfVector)
        {
            if (hasCurrent && (vector.ModelId != current.ModelId || vector.DocumentId != current.DocumentId))
            {
                Flush();
            }

            if (!hasCurrent)
            {
                current = vector;
                hasCurrent = true;
            }

            if (buffer.Length < length + halfVector.Length)
            {
                Array.Resize(ref buffer, Math.Max(buffer.Length * 2, length + halfVector.Length));
            }

            halfVector.CopyTo(buffer.AsSpan(length));
            length += halfVector.Length;
            keyframeTimes.Add(vector.KeyframeTime is { } time ? ToMilliseconds(time) : -1);
        }

        public void Flush()
        {
            if (!hasCurrent)
            {
                return;
            }

            // Loading happens before the index is shared, so it needs no lock. An item whose rows don't fit its model
            // (a wrong dimension, a truncated vector) is left out rather than failing the whole load.
            try
            {
                index.GetOrAddModel(current.ModelId, current.Dimension).Upsert(current.DocumentId, current.ItemId, buffer.AsSpan(0, length), CollectionsMarshal.AsSpan(keyframeTimes));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                index.SkippedItems++;
            }

            length = 0;
            keyframeTimes.Clear();
            hasCurrent = false;
        }
    }
}

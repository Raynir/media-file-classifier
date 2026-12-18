using System.Buffers.Binary;
using System.Numerics.Tensors;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Search.Vectors;

/// <summary>
/// Every vector of one model in one contiguous half-precision array (D067), scored brute force with
/// <see cref="TensorPrimitives.Dot(ReadOnlySpan{float}, ReadOnlySpan{float})"/> after widening to float32. An item's
/// vectors are adjacent, so per-item best-vector scoring is one pass. Replacing an item appends its new vectors and
/// leaves a tombstone, and the array is compacted once a quarter of it is dead. Not thread-safe; <see cref="VectorIndex"/>
/// guards it.
/// </summary>
/// <param name="dimension">Values per vector.</param>
internal sealed class ModelVectors(int dimension)
{
    /// <summary>
    /// Below this many vectors per part, splitting the scan costs more than it saves (MFC-17).
    /// </summary>
    public const int MinVectorsPerPart = 8192;

    private readonly Dictionary<int, int> ordinalsByDocument = [];
    private readonly Dictionary<Id<MediaItem>, int> ordinalsByItem = [];
    private Half[] halves = [];
    private int[] vectorOrdinals = [];
    private int[] keyframeMs = [];
    private int vectorCount;
    private int[] documentIds = [];
    private Id<MediaItem>[] itemIds = [];
    private int[] firstVectors = [];
    private int[] vectorCounts = [];
    private bool[] removed = [];
    private int itemCount;
    private int removedVectors;
    private double[] firstVectorSum = new double[dimension];

    public int Dimension { get; } = dimension;

    /// <summary>
    /// Gets the number of items with vectors.
    /// </summary>
    public int ItemCount => ordinalsByDocument.Count;

    /// <summary>
    /// Gets the document IDs of the items with vectors.
    /// </summary>
    public IEnumerable<int> DocumentIds => ordinalsByDocument.Keys;

    /// <summary>
    /// Gets the number of live vectors.
    /// </summary>
    public int VectorCount => vectorCount - removedVectors;

    /// <summary>
    /// Adds an item's vectors, or replaces all of them.
    /// </summary>
    /// <param name="documentId">The item's document ID.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="vectors">One or more vectors, back to back, as half-precision little-endian bytes.</param>
    /// <param name="keyframeTimes">Each vector's keyframe timestamp in milliseconds, or -1 for a vector that isn't a
    /// keyframe's, such as the whole-item vector; empty when none is a keyframe's.</param>
    public void Upsert(int documentId, Id<MediaItem> itemId, ReadOnlySpan<byte> vectors, ReadOnlySpan<int> keyframeTimes = default)
    {
        var values = vectors.Length / sizeof(short);
        var start = Append(documentId, itemId, values, keyframeTimes);
        var target = halves.AsSpan(start, values);
        for (var i = 0; i < values; i++)
        {
            target[i] = BinaryPrimitives.ReadHalfLittleEndian(vectors[(i * sizeof(short))..]);
        }

        AddFirstVector(itemCount - 1, 1);
        CompactIfSparse();
    }

    /// <summary>
    /// Adds an item's vectors, or replaces all of them.
    /// </summary>
    /// <param name="documentId">The item's document ID.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="vectors">One or more vectors, back to back.</param>
    /// <param name="keyframeTimes">Each vector's keyframe timestamp in milliseconds, or -1 for a vector that isn't a
    /// keyframe's; empty when none is a keyframe's.</param>
    public void Upsert(int documentId, Id<MediaItem> itemId, ReadOnlySpan<float> vectors, ReadOnlySpan<int> keyframeTimes = default)
    {
        var start = Append(documentId, itemId, vectors.Length, keyframeTimes);
        TensorPrimitives.ConvertToHalf(vectors, halves.AsSpan(start, vectors.Length));
        AddFirstVector(itemCount - 1, 1);
        CompactIfSparse();
    }

    /// <summary>
    /// Checks whether an item has vectors.
    /// </summary>
    /// <param name="documentId">The item's document ID.</param>
    /// <returns><c>true</c> if it has vectors.</returns>
    public bool Contains(int documentId) => ordinalsByDocument.ContainsKey(documentId);

    /// <summary>
    /// Removes an item's vectors.
    /// </summary>
    /// <param name="documentId">The item's document ID.</param>
    /// <returns><c>true</c> if it had vectors.</returns>
    public bool Remove(int documentId)
    {
        if (!ordinalsByDocument.Remove(documentId, out var ordinal))
        {
            return false;
        }

        ordinalsByItem.Remove(itemIds[ordinal]);
        removed[ordinal] = true;
        removedVectors += vectorCounts[ordinal];
        AddFirstVector(ordinal, -1);
        CompactIfSparse();
        return true;
    }

    /// <summary>
    /// Gets whether an item has vectors of this model.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns><c>true</c> if it has.</returns>
    public bool HasItem(Id<MediaItem> itemId) => ordinalsByItem.ContainsKey(itemId);

    /// <summary>
    /// Copies an item's first vector: its whole-item vector, or its first keyframe's.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="documentId">The item's document ID.</param>
    /// <returns>The vector, or <c>null</c> if the item has none.</returns>
    public float[]? GetFirstVector(Id<MediaItem> itemId, out int documentId)
    {
        documentId = 0;
        if (!ordinalsByItem.TryGetValue(itemId, out var ordinal))
        {
            return null;
        }

        documentId = documentIds[ordinal];
        var vector = new float[Dimension];
        TensorPrimitives.ConvertToSingle(halves.AsSpan(firstVectors[ordinal] * Dimension, Dimension), vector);
        return vector;
    }

    /// <summary>
    /// Gets the query's mean similarity over the items: the dot product with the mean of their first vectors (the
    /// whole-item vector, or the first keyframe's). It's the baseline that
    /// <see cref="Abstractions.Search.SemanticRelevanceCut"/> centres similarities on.
    /// </summary>
    /// <param name="query">The normalised query vector.</param>
    /// <returns>The mean similarity, or 0 without items.</returns>
    public float MeanSimilarity(ReadOnlySpan<float> query)
    {
        if (query.Length != Dimension)
        {
            throw new ArgumentException($"The query has {query.Length} values, but the model's vectors have {Dimension}.", nameof(query));
        }

        var items = ordinalsByDocument.Count;
        if (items == 0)
        {
            return 0;
        }

        var sum = 0.0;
        for (var i = 0; i < Dimension; i++)
        {
            sum += query[i] * firstVectorSum[i];
        }

        return (float)(sum / items);
    }

    /// <summary>
    /// Finds the items whose best vector is most similar to the query.
    /// </summary>
    /// <param name="query">The query, L2-normalised, with <see cref="Dimension"/> values.</param>
    /// <param name="k">Number of items to return.</param>
    /// <param name="mask">Which document IDs may be returned, indexed by document ID; <c>null</c> for all.</param>
    /// <param name="excludeDocumentIds">Documents to leave out, e.g. the items a similarity search starts from; <c>null</c> for none.</param>
    /// <param name="parallelism">Most threads to score on.</param>
    /// <returns>The items, most similar first; ties by document ID.</returns>
    public IReadOnlyList<VectorHit> Search(ReadOnlySpan<float> query, int k, bool[]? mask, IReadOnlySet<int>? excludeDocumentIds, int parallelism)
    {
        if (query.Length != Dimension)
        {
            throw new ArgumentException($"The query has {query.Length} values, but the model's vectors have {Dimension}.", nameof(query));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(k, 1);

        var queryArray = query.ToArray();
        var ranges = SplitByItem(Math.Max(1, parallelism));
        var parts = new TopK[ranges.Count];
        if (ranges.Count == 1)
        {
            parts[0] = ScoreRange(ranges[0].Start, ranges[0].End, queryArray, k, mask, excludeDocumentIds);
        }
        else
        {
            Parallel.For(0, ranges.Count, i => parts[i] = ScoreRange(ranges[i].Start, ranges[i].End, queryArray, k, mask, excludeDocumentIds));
        }

        var result = new TopK(k);
        foreach (var part in parts)
        {
            part.MergeInto(result);
        }

        return result.ToList(ordinal => (documentIds[ordinal], itemIds[ordinal]));
    }

    private int Append(int documentId, Id<MediaItem> itemId, int values, ReadOnlySpan<int> keyframeTimes)
    {
        if (values == 0 || values % Dimension != 0)
        {
            throw new ArgumentException($"Expected one or more {Dimension}-value vectors, got {values} values.", nameof(values));
        }

        if (!keyframeTimes.IsEmpty && keyframeTimes.Length != values / Dimension)
        {
            throw new ArgumentException($"Expected {values / Dimension} keyframe times, got {keyframeTimes.Length}.", nameof(keyframeTimes));
        }

        if (ordinalsByDocument.TryGetValue(documentId, out var old))
        {
            ordinalsByItem.Remove(itemIds[old]);
            ordinalsByDocument.Remove(documentId);
            removed[old] = true;
            removedVectors += vectorCounts[old];
            AddFirstVector(old, -1);
        }

        var count = values / Dimension;
        EnsureVectorCapacity(vectorCount + count);
        if (itemCount == itemIds.Length)
        {
            var capacity = Math.Max(1024, itemIds.Length * 2);
            Array.Resize(ref documentIds, capacity);
            Array.Resize(ref itemIds, capacity);
            Array.Resize(ref firstVectors, capacity);
            Array.Resize(ref vectorCounts, capacity);
            Array.Resize(ref removed, capacity);
        }

        var ordinal = itemCount++;
        documentIds[ordinal] = documentId;
        itemIds[ordinal] = itemId;
        firstVectors[ordinal] = vectorCount;
        vectorCounts[ordinal] = count;
        removed[ordinal] = false;
        ordinalsByDocument[documentId] = ordinal;
        ordinalsByItem[itemId] = ordinal;
        vectorOrdinals.AsSpan(vectorCount, count).Fill(ordinal);
        if (keyframeTimes.IsEmpty)
        {
            keyframeMs.AsSpan(vectorCount, count).Fill(-1);
        }
        else
        {
            keyframeTimes.CopyTo(keyframeMs.AsSpan(vectorCount, count));
        }

        var start = vectorCount * Dimension;
        vectorCount += count;
        return start;
    }

    private void EnsureVectorCapacity(int vectors)
    {
        if (vectors <= vectorOrdinals.Length)
        {
            return;
        }

        var capacity = Math.Max(vectors, Math.Max(1024, vectorOrdinals.Length * 2));
        Array.Resize(ref vectorOrdinals, capacity);
        Array.Resize(ref keyframeMs, capacity);
        Array.Resize(ref halves, capacity * Dimension);
    }

    // Rewrites the arrays without dead items once they're a quarter of the vectors, so replacements during analysis and
    // model migrations don't grow memory without bound.
    private void CompactIfSparse()
    {
        if (removedVectors < 1024 || removedVectors * 4 < vectorCount)
        {
            return;
        }

        var liveVectors = vectorCount - removedVectors;
        var newHalves = new Half[Math.Max(1024, liveVectors) * Dimension];
        var newVectorOrdinals = new int[Math.Max(1024, liveVectors)];
        var newKeyframeMs = new int[newVectorOrdinals.Length];
        var liveItems = ordinalsByDocument.Count;
        var newDocumentIds = new int[Math.Max(1024, liveItems)];
        var newItemIds = new Id<MediaItem>[newDocumentIds.Length];
        var newFirstVectors = new int[newDocumentIds.Length];
        var newVectorCounts = new int[newDocumentIds.Length];
        var nextVector = 0;
        var nextItem = 0;
        for (var ordinal = 0; ordinal < itemCount; ordinal++)
        {
            if (removed[ordinal])
            {
                continue;
            }

            var count = vectorCounts[ordinal];
            halves.AsSpan(firstVectors[ordinal] * Dimension, count * Dimension).CopyTo(newHalves.AsSpan(nextVector * Dimension));
            newVectorOrdinals.AsSpan(nextVector, count).Fill(nextItem);
            keyframeMs.AsSpan(firstVectors[ordinal], count).CopyTo(newKeyframeMs.AsSpan(nextVector));
            newDocumentIds[nextItem] = documentIds[ordinal];
            newItemIds[nextItem] = itemIds[ordinal];
            newFirstVectors[nextItem] = nextVector;
            newVectorCounts[nextItem] = count;
            ordinalsByDocument[documentIds[ordinal]] = nextItem;
            ordinalsByItem[itemIds[ordinal]] = nextItem;
            nextVector += count;
            nextItem++;
        }

        halves = newHalves;
        vectorOrdinals = newVectorOrdinals;
        keyframeMs = newKeyframeMs;
        documentIds = newDocumentIds;
        itemIds = newItemIds;
        firstVectors = newFirstVectors;
        vectorCounts = newVectorCounts;
        removed = new bool[newDocumentIds.Length];
        vectorCount = nextVector;
        itemCount = nextItem;
        removedVectors = 0;

        // Recomputed from the live items, so rounding from many replacements doesn't build up.
        firstVectorSum = new double[Dimension];
        for (var ordinal = 0; ordinal < itemCount; ordinal++)
        {
            AddFirstVector(ordinal, 1);
        }
    }

    // Adds (sign 1) or subtracts (sign -1) an item's first vector to the running sum behind MeanSimilarity.
    private void AddFirstVector(int ordinal, int sign)
    {
        var first = halves.AsSpan(firstVectors[ordinal] * Dimension, Dimension);
        for (var i = 0; i < Dimension; i++)
        {
            firstVectorSum[i] += sign * (double)first[i];
        }
    }

    // Splits the vectors into ranges for parallel scoring, moving each boundary forward so that no item's vectors
    // straddle two ranges.
    private List<(int Start, int End)> SplitByItem(int parallelism)
    {
        var parts = Math.Clamp((vectorCount + MinVectorsPerPart - 1) / MinVectorsPerPart, 1, parallelism);
        var ranges = new List<(int Start, int End)>(parts);
        var size = Math.Max(1, (vectorCount + parts - 1) / parts);
        var start = 0;
        while (start < vectorCount)
        {
            var end = Math.Min(vectorCount, start + size);
            while (end < vectorCount && vectorOrdinals[end] == vectorOrdinals[end - 1])
            {
                end++;
            }

            ranges.Add((start, end));
            start = end;
        }

        if (ranges.Count == 0)
        {
            ranges.Add((0, 0));
        }

        return ranges;
    }

    private TopK ScoreRange(int start, int end, float[] query, int k, bool[]? mask, IReadOnlySet<int>? excludeDocumentIds)
    {
        var topK = new TopK(k);
        var scratch = new float[Dimension];
        var v = start;
        while (v < end)
        {
            var ordinal = vectorOrdinals[v];
            var runEnd = v + vectorCounts[ordinal];
            var document = documentIds[ordinal];
            if (!removed[ordinal] && (excludeDocumentIds is null || !excludeDocumentIds.Contains(document)) && (mask is null || (document < mask.Length && mask[document])))
            {
                // The best keyframe is tracked apart from the best vector: the whole-item vector, a mean of the
                // keyframes, can score best but points to no moment (E09-S06-T03).
                var best = float.NegativeInfinity;
                var bestKeyframe = float.NegativeInfinity;
                var moment = -1;
                for (var i = v; i < runEnd; i++)
                {
                    TensorPrimitives.ConvertToSingle(halves.AsSpan(i * Dimension, Dimension), scratch);
                    var score = TensorPrimitives.Dot(scratch, query);
                    best = Math.Max(best, score);
                    if (keyframeMs[i] >= 0 && score > bestKeyframe)
                    {
                        bestKeyframe = score;
                        moment = keyframeMs[i];
                    }
                }

                topK.Offer(ordinal, document, best, moment);
            }

            v = runEnd;
        }

        return topK;
    }
}

/// <summary>
/// One vector search result.
/// </summary>
/// <param name="DocumentId">The item's document ID.</param>
/// <param name="ItemId">The item.</param>
/// <param name="Similarity">Cosine similarity of the item's best vector to the query.</param>
/// <param name="KeyframeTime">The timestamp of the item's keyframe most similar to the query, or <c>null</c> when the
/// item has no keyframe vectors.</param>
internal readonly record struct VectorHit(int DocumentId, Id<MediaItem> ItemId, float Similarity, TimeSpan? KeyframeTime = null);

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.Search.Ranking;
using MediaFileClassifier.Infrastructure.Search.Vectors;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Search;

/// <summary>
/// Searches the open library (E01-S04): keyword matches from the FTS5 index (<see cref="ISearchStore"/>), vector
/// matches from the in-memory index (D067), merged with Reciprocal Rank Fusion, and filtered by SQL in both paths.
/// It follows <see cref="ILibrarySession"/>: when a library opens it loads the vectors in the background, and rebuilds
/// the keyword index if the library asks for it, e.g. after the migration that added the index.
/// </summary>
public sealed class SearchIndex : ISearchIndex, IItemVectorSimilarity, IDisposable
{
    private readonly ILibrarySession session;
    private readonly ILogger<SearchIndex> logger;
    private readonly Lock sync = new();
    private LibrarySearch? current;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchIndex"/> class, and starts loading the open library's
    /// vectors if a library is open.
    /// </summary>
    /// <param name="session">The library session.</param>
    /// <param name="logger">Logger.</param>
    public SearchIndex(ILibrarySession session, ILogger<SearchIndex> logger)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(logger);

        this.session = session;
        this.logger = logger;
        session.CurrentChanged += OnCurrentChanged;
        Attach(session.Current);
    }

    /// <inheritdoc />
    public event EventHandler? VectorStateChanged;

    /// <inheritdoc />
    public VectorIndexState VectorState => current?.State ?? VectorIndexState.Unavailable;

    /// <summary>
    /// Gets a task that completes when the open library's background work at opening — the vector load and any
    /// keyword index rebuild it needed — is done. For tests and the benchmark.
    /// </summary>
    public Task Ready => current?.Started ?? Task.CompletedTask;

    /// <inheritdoc />
    public VectorIndexState GetState(IOpenLibrary library) =>
        current is { } search && ReferenceEquals(search.Library, library) ? search.State : VectorIndexState.Loading;

    /// <inheritdoc />
    public IReadOnlyList<ItemSimilarity>? FindNearest(IOpenLibrary library, Id<ModelRegistration> modelId, Id<MediaItem> itemId, int count, float minSimilarity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);

        return ReadyIndexOf(library)?.FindNearest(modelId, itemId, count, minSimilarity);
    }

    /// <inheritdoc />
    public float? GetSimilarity(IOpenLibrary library, Id<ModelRegistration> modelId, Id<MediaItem> first, Id<MediaItem> second) =>
        ReadyIndexOf(library)?.GetSimilarity(modelId, first, second);

    /// <inheritdoc />
    public async Task<SearchResults> SearchAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(query.Filter);
        ArgumentNullException.ThrowIfNull(query.Ranking);
        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, SearchQuery.MaxLimit);
        query.Ranking.Validate();
        query.RelevanceCut?.Validate();

        var library = current;
        if (library is null)
        {
            return SearchResults.Empty;
        }

        var store = library.Library.Search;
        var terms = QueryTerms.Parse(query.Text);
        var index = query.Vector is null ? null : library.ReadyIndex;
        var skipped = query.Vector is not null && index is null;

        List<Entry> page;
        int total;
        var lessRelevant = 0;
        var outdated = 0;
        var limitReached = false;
        if (query.Vector is null || index is null)
        {
            if (terms.Count == 0)
            {
                if (query.Vector is not null)
                {
                    return SearchResults.Empty with { VectorSearchSkipped = true };
                }

                var listed = await store.ListAsync(query.Filter, query.Sort, query.ReverseSort, query.Offset, query.Limit, null, query.SortFieldId, cancellationToken).ConfigureAwait(false);
                return new SearchResults(
                    [.. listed.Documents.Select(document => new SearchHit(document.ItemId, 0, null, null, SearchFields.None))],
                    listed.TotalCount,
                    [],
                    false);
            }

            (page, total) = await KeywordPageAsync(store, query, terms, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            (page, total, lessRelevant, outdated, limitReached) = await RankedPageAsync(store, index, query, query.Vector, terms, cancellationToken).ConfigureAwait(false);
        }

        var fields = terms.Count > 0 && query.IncludeMatchedFields && page.Count > 0
            ? await store.GetMatchedFieldsAsync([.. page.Select(entry => entry.DocumentId)], terms, cancellationToken).ConfigureAwait(false)
            : null;
        var hits = page
            .Select(entry => new SearchHit(entry.ItemId, entry.Score, entry.KeywordRank, entry.Similarity, fields?.GetValueOrDefault(entry.DocumentId) ?? SearchFields.None)
            {
                IsLessRelevant = entry.IsLessRelevant,
                KeyframeTime = entry.KeyframeTime,
            })
            .ToList();
        return new SearchResults(hits, total, terms, skipped)
        {
            LessRelevantCount = lessRelevant,
            SkippedCount = outdated,
            LimitReached = limitReached,
            QueryItemsUsed = query.Vector is { ItemIds.Count: > 0 } && index is not null ? index.CountQueryItems(query.Vector) : 0,
        };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<FacetCounts> CountFacetsAsync(
        SearchQuery query,
        IReadOnlyList<FacetRequest> facets,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(facets);
        if (facets.Count == 0 || current is not { } library)
        {
            yield break;
        }

        var store = library.Library.Search;
        if (await TryFindFacetScopeAsync(library, query, cancellationToken).ConfigureAwait(false) is not var (scope, limitReached))
        {
            yield break;
        }

        // The filters tested item by item share one pass; each of the others has a query of its own.
        var tested = facets.Where(facet => facet.Filter is not IItemsFacet).ToList();
        var batches = facets.Where(facet => facet.Filter is IItemsFacet).Select(facet => new List<FacetRequest> { facet }).ToList();
        if (tested.Count > 0)
        {
            batches.Insert(0, tested);
        }

        foreach (var batch in batches)
        {
            var counts = await TryCountAsync(store, scope, batch, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < batch.Count; i++)
            {
                // One filter's failure must not hide the numbers of the ones it shares a pass with.
                var own = counts?[i] ?? (batch.Count > 1 ? (await TryCountAsync(store, scope, [batch[i]], cancellationToken).ConfigureAwait(false))?[0] : null);
                if (own is not null)
                {
                    var values = batch[i].Values;
                    yield return new FacetCounts(
                        batch[i].Filter.Id,
                        Enumerable.Range(0, values.Count).ToDictionary(value => values[value], value => own[value], StringComparer.Ordinal),
                        limitReached);
                }
            }
        }
    }

    /// <inheritdoc />
    public async Task RebuildAsync(IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var library = current;
        if (library is null)
        {
            return;
        }

        await library.RebuildAsync(progress, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        LibrarySearch? old;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            old = current;
            current = null;
        }

        session.CurrentChanged -= OnCurrentChanged;
        old?.Dispose();
    }

    private static bool[] CreateMask(int[] documentIds)
    {
        var mask = new bool[documentIds.Length == 0 ? 0 : documentIds[^1] + 1];
        foreach (var document in documentIds)
        {
            mask[document] = true;
        }

        return mask;
    }

    // The items a search finds, for counting; null when it finds nothing because it can't run (yet).
    private static async Task<(FacetScope Scope, bool LimitReached)?> FindFacetScopeAsync(LibrarySearch library, SearchQuery query, CancellationToken cancellationToken)
    {
        var terms = QueryTerms.Parse(query.Text);
        if (query.Vector is { } vector && library.ReadyIndex is { } index)
        {
            if (vector.ItemIds is { Count: > 0 } && index.CountQueryItems(vector) == 0)
            {
                return null;
            }

            // The ranked results passed the filter already.
            var (ranked, _, _, limitReached) = await RankAsync(library.Library.Search, index, query, vector, terms, cancellationToken).ConfigureAwait(false);
            return (new FacetScope(SearchFilter.None, OnlyDocumentIds: [.. ranked.Select(entry => entry.DocumentId)]), limitReached);
        }

        if (terms.Count > 0)
        {
            return (new FacetScope(query.Filter, terms), false);
        }

        return query.Vector is null ? (new FacetScope(query.Filter), false) : null;
    }

    // A failure leaves out the filters of this search only, not the ones the caller counted before.
    private async Task<(FacetScope Scope, bool LimitReached)?> TryFindFacetScopeAsync(LibrarySearch library, SearchQuery query, CancellationToken cancellationToken)
    {
        try
        {
            return await FindFacetScopeAsync(library, query, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Counts are an extra: without them the panel shows no numbers.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "The search to count filter values in failed");
            return null;
        }
    }

    private async Task<IReadOnlyList<int[]>?> TryCountAsync(ISearchStore store, FacetScope scope, IReadOnlyList<FacetRequest> facets, CancellationToken cancellationToken)
    {
        try
        {
            return await store.CountFacetsAsync(scope, facets, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Counts are an extra: without them the panel shows no numbers.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Counting the values of the filters {Filters} failed", string.Join(", ", facets.Select(facet => facet.Filter.Id)));
            return null;
        }
    }

    private static async Task<(List<Entry> Page, int Total)> KeywordPageAsync(
        ISearchStore store,
        SearchQuery query,
        IReadOnlyList<string> terms,
        CancellationToken cancellationToken)
    {
        var matches = await store.FindKeywordMatchesAsync(
            new KeywordSearch(terms, query.Filter, query.Ranking.FieldWeights, query.Sort, query.ReverseSort, query.Offset, query.Limit) { SortFieldId = query.SortFieldId },
            cancellationToken).ConfigureAwait(false);
        var page = matches.Matches
            .Select((match, i) => new Entry(
                match.DocumentId,
                match.ItemId,
                double.IsNegativeInfinity(match.Score) ? 0 : match.Score,
                query.Sort != SortMode.Relevance ? null : query.ReverseSort ? matches.TotalCount - query.Offset - i : query.Offset + i + 1,
                null))
            .ToList();
        return (page, matches.TotalCount);
    }

    private static async Task<(List<Entry> Page, int Total, int LessRelevant, int Outdated, bool LimitReached)> RankedPageAsync(
        ISearchStore store,
        VectorIndex index,
        SearchQuery query,
        SearchVector vector,
        IReadOnlyList<string> terms,
        CancellationToken cancellationToken)
    {
        var (ranked, lessRelevant, outdated, limitReached) = await RankAsync(store, index, query, vector, terms, cancellationToken).ConfigureAwait(false);
        if (query.Sort == SortMode.Relevance)
        {
            if (query.ReverseSort)
            {
                ranked.Reverse();
            }

            return ([.. ranked.Skip(query.Offset).Take(query.Limit)], ranked.Count, lessRelevant, outdated, limitReached);
        }

        // Another order: the ranked results are the set, and SQL sorts them.
        var entries = ranked.ToDictionary(entry => entry.DocumentId);
        var sorted = await store.ListAsync(
            query.Filter,
            query.Sort,
            query.ReverseSort,
            query.Offset,
            query.Limit,
            entries.Keys,
            query.SortFieldId,
            cancellationToken).ConfigureAwait(false);
        return ([.. sorted.Documents.Select(document => entries[document.DocumentId])], ranked.Count, lessRelevant, outdated, limitReached);
    }

    // The results in order of relevance, without the ones below the relevance cut unless they're asked for.
    private static async Task<(List<Entry> Ranked, int LessRelevant, int Outdated, bool LimitReached)> RankAsync(
        ISearchStore store,
        VectorIndex index,
        SearchQuery query,
        SearchVector vector,
        IReadOnlyList<string> terms,
        CancellationToken cancellationToken)
    {
        var limit = query.Ranking.CandidateLimit;
        var keywordTask = terms.Count == 0
            ? Task.FromResult(new KeywordMatches([], 0))
            : store.FindKeywordMatchesAsync(
                new KeywordSearch(terms, query.Filter, query.Ranking.FieldWeights, SortMode.Relevance, false, 0, limit) { NeedsTotal = false },
                cancellationToken);

        // The filter runs as SQL; its documents become the mask the scorer checks (D067). Excluded items are never in it.
        var vectorTask = Task.Run(
            async () =>
            {
                var documentIds = await store.GetDocumentIdsAsync(query.Filter, cancellationToken).ConfigureAwait(false);
                var mask = CreateMask(documentIds);
                return (Hits: index.Search(vector, limit, mask), Outdated: index.CountWithoutModel(vector.ModelId, mask));
            },
            cancellationToken);

        // Both are awaited even when one fails, so neither exception goes unobserved.
        await Task.WhenAll(keywordTask, vectorTask).ConfigureAwait(false);
        var keyword = await keywordTask.ConfigureAwait(false);
        var (vectorHits, outdated) = await vectorTask.ConfigureAwait(false);

        var items = new Dictionary<int, Id<MediaItem>>();
        foreach (var match in keyword.Matches)
        {
            items[match.DocumentId] = match.ItemId;
        }

        var byDocument = new Dictionary<int, VectorHit>();
        foreach (var hit in vectorHits)
        {
            items[hit.DocumentId] = hit.ItemId;
            byDocument[hit.DocumentId] = hit;
        }

        List<Entry> ranked;
        if (terms.Count == 0)
        {
            ranked = [.. vectorHits.Select(hit => new Entry(hit.DocumentId, hit.ItemId, hit.Similarity, null, hit.Similarity, KeyframeTime: hit.KeyframeTime))];
        }
        else
        {
            var fused = ReciprocalRankFusion.Fuse(
                [.. keyword.Matches.Select(match => match.DocumentId)],
                [.. vectorHits.Select(hit => hit.DocumentId)],
                query.Ranking);
            ranked = [.. fused.Select(hit => new Entry(
                hit.DocumentId,
                items[hit.DocumentId],
                hit.Score,
                hit.KeywordRank,
                byDocument.TryGetValue(hit.DocumentId, out var vectorHit) ? vectorHit.Similarity : null,
                KeyframeTime: byDocument.TryGetValue(hit.DocumentId, out var timed) ? timed.KeyframeTime : null))];
        }

        // Dropping weak vector hits after fusion keeps the others' order: they're the bottom of the vector list, so no
        // stronger hit's vector rank changes.
        var lessRelevant = 0;
        var vectorsCut = vectorHits.Count >= limit;
        if (query.RelevanceCut is { } cut)
        {
            var baseline = index.MeanSimilarity(vector);

            // Hits after a last one that's below the cut are below it too, so they matter only when those are shown.
            vectorsCut = vectorsCut && (query.IncludeLessRelevant || cut.IsRelevant(vectorHits[^1].Similarity, baseline));
            ranked = [.. ranked.Select(entry => entry.KeywordRank is null && entry.Similarity is { } similarity && !cut.IsRelevant(similarity, baseline)
                ? entry with { IsLessRelevant = true }
                : entry)];
            lessRelevant = ranked.Count(entry => entry.IsLessRelevant);
            if (!query.IncludeLessRelevant)
            {
                ranked.RemoveAll(entry => entry.IsLessRelevant);
            }
        }

        return (ranked, lessRelevant, outdated, vectorsCut || keyword.Matches.Count >= limit);
    }

    private void OnCurrentChanged(object? sender, EventArgs e) => Attach(session.Current);

    private void Attach(IOpenLibrary? library)
    {
        LibrarySearch? old;
        LibrarySearch? created = null;
        lock (sync)
        {
            if (disposed || ReferenceEquals(current?.Library, library))
            {
                return;
            }

            old = current;
            current = library is null ? null : created = new LibrarySearch(library, logger, RaiseVectorStateChanged);
        }

        old?.Dispose();
        created?.Start();
        RaiseVectorStateChanged();
    }

    private void RaiseVectorStateChanged() => VectorStateChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// A result before it's paged and given its matched fields.
    /// </summary>
    private sealed record Entry(int DocumentId, Id<MediaItem> ItemId, double Score, int? KeywordRank, float? Similarity, bool IsLessRelevant = false, TimeSpan? KeyframeTime = null);

    private VectorIndex? ReadyIndexOf(IOpenLibrary library) =>
        current is { } search && ReferenceEquals(search.Library, library) ? search.ReadyIndex : null;

    /// <summary>
    /// Maps progress into a sub-range, synchronously.
    /// </summary>
    private sealed class ScaledProgress(IProgress<double> inner, double from, double to) : IProgress<double>
    {
        public void Report(double value) => inner.Report(from + ((to - from) * value));
    }

    /// <summary>
    /// The search state of one open library: its vector index, kept current from the embedding repository's commits.
    /// The vector load at opening and rebuilds run one at a time.
    /// </summary>
    [SuppressMessage(
        "Usage",
        "CA2213:Disposable fields should be disposed",
        Justification = "Background work may still wait on the semaphore or read the token after the library closed; neither holds a timer or handle that needs disposing.")]
    private sealed class LibrarySearch : IDisposable
    {
        private readonly ILogger logger;
        private readonly Action stateChanged;
        private readonly Lock gate = new();
        private readonly SemaphoreSlim maintenance = new(1, 1);

        private readonly CancellationTokenSource stopping = new();
        private List<IReadOnlyList<CommittedEmbeddings>>? pending;
        private volatile VectorIndex? index;
        private volatile int state = (int)VectorIndexState.Loading;

        public LibrarySearch(IOpenLibrary library, ILogger logger, Action stateChanged)
        {
            Library = library;
            this.logger = logger;
            this.stateChanged = stateChanged;
        }

        public IOpenLibrary Library { get; }

        public VectorIndexState State => (VectorIndexState)state;

        public VectorIndex? ReadyIndex => State == VectorIndexState.Ready ? index : null;

        public Task Started { get; private set; } = Task.CompletedTask;

        public void Start()
        {
            Library.Embeddings.Changed += OnEmbeddingsChanged;
            Started = Task.Run(StartAsync);
        }

        /// <summary>
        /// Rebuilds the keyword index and reloads the vectors. Vector search is off meanwhile: a rebuild may give the
        /// documents new IDs, which the old vector index doesn't know.
        /// </summary>
        /// <param name="progress">Receives the share done.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>A task that completes when both indexes are rebuilt.</returns>
        public async Task RebuildAsync(IProgress<double>? progress, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
            await maintenance.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                SetState(VectorIndexState.Loading);
                try
                {
                    await Library.Search.RebuildAsync(progress is null ? null : new ScaledProgress(progress, 0, 0.9), linked.Token).ConfigureAwait(false);
                    await ReloadVectorsAsync(linked.Token).ConfigureAwait(false);
                }
                catch
                {
                    // The old index still matches the documents unless they were renumbered, which only a damaged index
                    // does; its next rebuild or the next opening repairs that.
                    SetState(index is null ? VectorIndexState.Failed : VectorIndexState.Ready);
                    throw;
                }

                progress?.Report(1);
            }
            finally
            {
                maintenance.Release();
            }
        }

        public void Dispose()
        {
            Library.Embeddings.Changed -= OnEmbeddingsChanged;
            stopping.Cancel();
            SetState(VectorIndexState.Unavailable, raise: false);
        }

        // Loads every vector into a new index while the current one keeps answering, then swaps them. Commits that
        // arrive during the load are applied to both: replaying a commit the load already read is harmless, because
        // every change replaces all of an item's vectors. Callers hold the maintenance semaphore, so loads never overlap.
        private async Task ReloadVectorsAsync(CancellationToken cancellationToken)
        {
            lock (gate)
            {
                pending = [];
            }

            VectorIndex loaded;
            try
            {
                loaded = await VectorIndex.LoadAsync(Library.Embeddings, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                lock (gate)
                {
                    pending = null;
                }

                throw;
            }

            lock (gate)
            {
                foreach (var changes in pending ?? [])
                {
                    loaded.Apply(changes);
                }

                pending = null;

                // The old index isn't disposed: a search may still be reading it. It's garbage once that's done.
                index = loaded;
            }

            if (loaded.SkippedItems > 0)
            {
                logger.LogWarning("Left {SkippedItems} items out of vector search: their stored vectors don't fit their model", loaded.SkippedItems);
            }

            SetState(VectorIndexState.Ready);
        }

        private async Task StartAsync()
        {
            try
            {
                await maintenance.WaitAsync(stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await LoadAtOpeningAsync().ConfigureAwait(false);
            }
            finally
            {
                maintenance.Release();
            }
        }

        private async Task LoadAtOpeningAsync()
        {
            try
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                await ReloadVectorsAsync(stopping.Token).ConfigureAwait(false);
                logger.LogInformation(
                    "Loaded {VectorCount} vectors for search in {ElapsedMs} ms",
                    index?.VectorCount ?? 0,
                    (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            catch (Exception exception) when (stopping.IsCancellationRequested || exception is ObjectDisposedException)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Loading the vectors for search failed; keyword search still works");
                SetState(VectorIndexState.Failed);
            }

            try
            {
                if (await Library.Search.IsRebuildNeededAsync(stopping.Token).ConfigureAwait(false))
                {
                    logger.LogInformation("Rebuilding the keyword search index");
                    await Library.Search.RebuildAsync(null, stopping.Token).ConfigureAwait(false);
                    logger.LogInformation("Rebuilt the keyword search index");

                    // A damaged index can fail the vector load, which reads the documents; try again on the repaired one.
                    if (State == VectorIndexState.Failed)
                    {
                        await ReloadVectorsAsync(stopping.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception exception) when (stopping.IsCancellationRequested || exception is ObjectDisposedException)
            {
                // The library closed; the index stays marked and is rebuilt next time.
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Rebuilding the keyword search index failed");
            }
        }

        private void OnEmbeddingsChanged(object? sender, EmbeddingsChangedEventArgs e)
        {
            try
            {
                lock (gate)
                {
                    pending?.Add(e.Changes);
                    index?.Apply(e.Changes);
                }
            }
            catch (Exception exception)
            {
                // Raised on the writer after the commit; never let the index fail a write that already committed.
                logger.LogError(exception, "Updating the vector index failed; a rebuild repairs it");
            }
        }

        private void SetState(VectorIndexState value, bool raise = true)
        {
            if (Interlocked.Exchange(ref state, (int)value) != (int)value && raise)
            {
                stateChanged();
            }
        }
    }
}

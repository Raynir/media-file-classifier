using System.Collections.Concurrent;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Browsing.Selection;
using MediaFileClassifier.UseCases.Search.CountFacets;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.FindSimilar;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediaFileClassifier.UseCases.Transcripts.GetItemTranscript;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.SearchResults;

/// <summary>
/// What the search showed last, for the notice above the results (E09-S01-T05).
/// </summary>
/// <param name="Text">The search text, or an empty string for an image search.</param>
/// <param name="Mode">Which searches produced the results.</param>
/// <param name="Semantic">Whether the semantic search ran, and why not if it didn't.</param>
/// <param name="TotalCount">The number of results shown.</param>
/// <param name="LessRelevantCount">The N of "Show N less relevant results".</param>
/// <param name="ShowLessRelevant">Whether the less relevant results are included.</param>
/// <param name="SimilarTo">The item a "find similar" search started from, or <see langword="null"/>.</param>
/// <param name="SkippedCount">How many Outdated items the semantic search skipped (D051, E06-S07-T05).</param>
/// <param name="UsedItemCount">How many of the several items of a "find similar" search made up the query; 0 for one item or another search.</param>
public sealed record SearchSummary(
    string Text,
    SearchMode Mode,
    SemanticSearchStatus Semantic,
    int TotalCount,
    int LessRelevantCount,
    bool ShowLessRelevant,
    SimilarSource? SimilarTo = null,
    int SkippedCount = 0,
    int UsedItemCount = 0);

/// <summary>
/// The item, or the several items (E09-S11), a "find similar" search (E09-S03) started from.
/// </summary>
/// <param name="ItemId">The item, or the first of the items.</param>
/// <param name="Name">Its file name, for the chip ("Similar to: IMG_1234").</param>
/// <param name="FileModifiedAt">Its file modification time, to load the chip's thumbnail.</param>
public sealed record SimilarSource(Id<MediaItem> ItemId, string Name, DateTimeOffset FileModifiedAt = default)
{
    private readonly IReadOnlyList<Id<MediaItem>>? items;

    /// <summary>
    /// Gets all the items the search started from, <see cref="ItemId"/> first. The chip shows their number when
    /// there are several.
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> ItemIds
    {
        get => items ?? [ItemId];
        init => items = value;
    }

    /// <summary>
    /// Gets whether the search started from one item, which is shown first in the results; several aren't.
    /// </summary>
    public bool IsSingle => ItemIds.Count == 1;

    /// <inheritdoc />
    public bool Equals(SimilarSource? other) =>
        other is not null && ItemId == other.ItemId && Name == other.Name && FileModifiedAt == other.FileModifiedAt && ItemIds.SequenceEqual(other.ItemIds);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(ItemId, Name, FileModifiedAt, ItemIds.Count);
}

/// <summary>
/// The result source of the media browser from M2 (E09-S01-T05): the unified text search while the search text has
/// something to look for, the image-to-image search while a reference image is set (E09-S04), and the browse results
/// of <see cref="LibraryItemsSource"/> otherwise. Changing the text, the reference image, the less relevant option or
/// the browse scope starts a new search and cancels the one still running. A search covers the selected scope (folder,
/// subfolder, recently imported) and the active filters (E10-S01). With filters set and nothing to search for, or with
/// any browse order other than newest import first (D177), the browse results come from the search index too.
/// The order is remembered separately for searching and for browsing (E10-S04-T02): <see cref="SetSort"/> changes the one
/// in use, which depends on whether there's something to search for.
/// "Find similar" (E09-S03) is the third kind of search: <see cref="SetSimilarTo"/> lists the items like one item, with
/// that item first, marked Source; it doesn't count in the summary's total (D053). Text typed or a reference image
/// replaces it, and it replaces a reference image.
/// </summary>
public sealed class SearchResultSource : IMediaResultSource, IResultAnnotations, IExplainsEmptyResults
{
    private const int IdPageSize = SearchQuery.MaxLimit;

    private readonly LibraryItemsSource browse;
    private readonly ISender sender;
    private readonly FilterRegistry? filterRegistry;
    private readonly Lock syncRoot = new();
    private readonly SearchPageCache pages = new();
    private SortChoice searchSort = SortChoice.SearchDefault;
    private SortChoice browseSort = SortChoice.BrowseDefault;
    private SortChoice collectionSort = SortChoice.ManualOrder;
    private IReadOnlyList<SortField>? sortFields;
    private object? sortedCollection;
    private volatile ActiveSearch current;
    private volatile ResultTurn turn = new();
    private (BrowseScope Scope, object? Library) turnSubject;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchResultSource"/> class.
    /// </summary>
    /// <param name="browse">The results while there's no search text.</param>
    /// <param name="sender">Sends the queries.</param>
    /// <param name="filterRegistry">The registered filters, to tell which active filters apply; without it every
    /// active filter counts.</param>
    public SearchResultSource(LibraryItemsSource browse, ISender sender, FilterRegistry? filterRegistry = null)
    {
        this.browse = browse;
        this.sender = sender;
        this.filterRegistry = filterRegistry;

        // Each source has its own: browsing by date goes through the search, and replacing it cancels it.
        current = Create(string.Empty, showLessRelevant: false, SearchFilter.None);
        turnSubject = browse.Subject;
        foreach (var filter in filterRegistry?.All ?? [])
        {
            // A filter that comes or goes changes what an active filter state means: search again.
            filter.AvailabilityChanged += (_, _) =>
            {
                if (current.Filters.Get(filter.Id) is not null)
                {
                    Replace(old => Create(old.Text, old.ShowLessRelevant, ScopeFilter(), old.Image, old.Similar, old.Filters));
                }
            };
        }

        if (filterRegistry is not null)
        {
            // A filter of a field that was deleted or got another type goes; it doesn't come back with an undo.
            filterRegistry.CustomFieldsChanged += (_, _) => Replace(old => filterRegistry.Prune(old.Filters) is var kept && ReferenceEquals(kept, old.Filters)
                ? null
                : Create(old.Text, old.ShowLessRelevant, ScopeFilter(), old.Image, old.Similar, kept));
        }

        browse.Changed += (_, _) =>
        {
            // The scope or the items changed: a search starts over inside the new scope, on the current items.
            pages.Clear();
            Restart();
            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public object ResultsKey
    {
        get
        {
            // The turn is replaced exactly when the results are new ones, not when items change.
            lock (syncRoot)
            {
                return turn;
            }
        }
    }

    /// <summary>
    /// Raised, on any thread, when <see cref="Summary"/> changes.
    /// </summary>
    public event EventHandler? SummaryChanged;

    /// <summary>
    /// Raised after <see cref="SortFields"/> changed. The results may still be the same.
    /// </summary>
    public event EventHandler? SortFieldsChanged;

    /// <summary>
    /// Gets the search text as typed, or an empty string while browsing.
    /// </summary>
    public string Text => current.Text;

    /// <summary>
    /// Gets the picture being searched with, or <see langword="null"/> for a text search or while browsing.
    /// </summary>
    public ReferenceImage? ReferenceImage => current.Image;

    /// <summary>
    /// Gets a value indicating whether the less relevant semantic matches are included.
    /// </summary>
    public bool ShowLessRelevant => current.ShowLessRelevant;

    /// <summary>
    /// Gets the item the "find similar" search started from, or <see langword="null"/> when it isn't one.
    /// </summary>
    public SimilarSource? SimilarTo => current.Similar;

    /// <summary>
    /// Gets the active filters (E10-S01). They apply to every kind of search and to browsing.
    /// </summary>
    public FilterState Filters => current.Filters;

    /// <summary>
    /// Gets a value indicating whether there's something to search for (text, a reference image or a "find similar"
    /// item), so the results use <see cref="SearchSort"/> and can be sorted by relevance; otherwise they use
    /// <see cref="BrowseSort"/>.
    /// </summary>
    public bool IsSearchContext => current.IsSearchContext;

    /// <summary>
    /// Gets the custom fields the results can be sorted by, in the user's order (E07-S06).
    /// </summary>
    public IReadOnlyList<SortField> SortFields => sortFields ?? [];

    /// <summary>
    /// Gets the order of the results shown now: <see cref="SearchSort"/> or <see cref="BrowseSort"/>.
    /// </summary>
    public SortChoice Sort => current.Sort;

    /// <summary>
    /// Gets a value indicating whether the browse scope is a collection (E11-S03), which has the manual order and its own
    /// browse order. That one isn't remembered: a collection always opens in the manual order (D701).
    /// </summary>
    public bool IsCollectionOpen => CollectionId is not null;

    /// <summary>
    /// Gets the open collection, or <see langword="null"/> when the browse scope isn't a collection.
    /// </summary>
    public Id<Collection>? CollectionId => browse.CurrentFilter.CollectionId;

    /// <summary>
    /// Gets a value indicating whether the results are in the open collection's manual order, which a drag can change
    /// (D702). It isn't while something narrows them: a search, a filter, or sub-collections' items added to the list.
    /// </summary>
    public bool CanReorder => current.Sort.Mode == SortMode.Manual && !current.HasSummary && !current.Filter.IncludeSubCollections;

    /// <summary>
    /// Gets a value indicating whether the results are in the manual order but a filter or sub-collections' items keep them
    /// from being reordered (D702).
    /// </summary>
    public bool IsReorderBlocked => current.Sort.Mode == SortMode.Manual && !CanReorder;

    /// <summary>
    /// Gets a value indicating whether the manual order is chosen but paused, because there's text, a picture or an item
    /// to search with (D701).
    /// </summary>
    public bool IsManualPaused => IsCollectionOpen && Usable(collectionSort, SortChoice.ManualOrder).Mode == SortMode.Manual && IsSearchContext;

    /// <summary>
    /// Gets the order used while searching; relevance by default.
    /// </summary>
    public SortChoice SearchSort => searchSort;

    /// <summary>
    /// Gets the order used while browsing; date taken, newest first, by default.
    /// </summary>
    public SortChoice BrowseSort => browseSort;

    /// <summary>
    /// Gets what the search showed last, or <see langword="null"/> while browsing.
    /// </summary>
    public SearchSummary? Summary { get; private set; }

    /// <summary>
    /// Starts a search for the text, or goes back to browsing when it's blank. The text is searched as it is
    /// (<see cref="SearchText.Normalise"/> runs in the search); the less relevant option resets. Text replaces a
    /// reference image, but a blank text leaves the image search as it is.
    /// </summary>
    /// <param name="text">What the user typed.</param>
    public void SetText(string? text)
    {
        var value = string.IsNullOrWhiteSpace(text) ? string.Empty : text;

        // Blank text leaves an image-to-image or "find similar" search alone: only text to look for replaces them.
        Replace(old => old.Text == value || (value.Length == 0 && (old.Image is not null || old.Similar is not null))
            ? null
            : Create(value, showLessRelevant: false, ScopeFilter(), filters: old.Filters));
    }

    /// <summary>
    /// Starts an image-to-image search with the picture (E09-S04), replacing the text or a "find similar" search.
    /// <see langword="null"/> removes the picture and goes back to browsing; it does nothing to another search.
    /// </summary>
    /// <param name="image">The picture, from <see cref="LoadReferenceImageQuery"/>.</param>
    public void SetReferenceImage(ReferenceImage? image) =>
        Replace(old => ReferenceEquals(old.Image, image) || (image is null && old.Image is null)
            ? null
            : Create(string.Empty, showLessRelevant: false, ScopeFilter(), image, filters: old.Filters));

    /// <summary>
    /// Starts a "find similar" search for an item (E09-S03), replacing the text or image search.
    /// </summary>
    /// <param name="similarTo">The item to find similar items to.</param>
    public void SetSimilarTo(SimilarSource similarTo)
    {
        ArgumentNullException.ThrowIfNull(similarTo);
        Replace(old => old.Similar == similarTo ? null : Create(string.Empty, showLessRelevant: false, ScopeFilter(), similar: similarTo, filters: old.Filters));
    }

    /// <summary>
    /// Leaves the "find similar" search and goes back to browsing; does nothing when it isn't one.
    /// </summary>
    public void ClearSimilar() => Replace(old => old.Similar is null ? null : Create(string.Empty, showLessRelevant: false, ScopeFilter(), filters: old.Filters));

    /// <summary>
    /// Gets a value indicating whether the filters change because a library's stored ones come back, not because the user
    /// set them. Read it while <see cref="Changed"/> is raised.
    /// </summary>
    public bool IsRestoringFilters { get; private set; }

    /// <summary>
    /// Sets the filters stored with the library, as <see cref="SetFilters"/> does.
    /// </summary>
    /// <param name="filters">The filters.</param>
    public void RestoreFilters(FilterState filters)
    {
        IsRestoringFilters = true;
        try
        {
            SetFilters(filters);
        }
        finally
        {
            IsRestoringFilters = false;
        }
    }

    /// <summary>
    /// Sets the active filters (E10-S01-T03) and runs the current search, or browsing, again with them. The text,
    /// reference image or "find similar" item stays; the source of a "find similar" search is still pinned first.
    /// </summary>
    /// <param name="filters">The filters; <see cref="FilterState.Empty"/> clears them.</param>
    public void SetFilters(FilterState filters)
    {
        ArgumentNullException.ThrowIfNull(filters);

        // A list read earlier, such as the recent searches, may still filter by a field that is gone since.
        filters = filterRegistry?.Prune(filters) ?? filters;
        Replace(old => old.Filters.Equals(filters) ? null : Create(old.Text, old.ShowLessRelevant, ScopeFilter(), old.Image, old.Similar, filters));
    }

    /// <summary>
    /// Changes the order of the results shown now (E10-S04-T02): <see cref="SearchSort"/> while searching,
    /// <see cref="BrowseSort"/> while browsing, where relevance means nothing and is ignored.
    /// </summary>
    /// <param name="sort">The order.</param>
    public void SetSort(SortChoice sort)
    {
        ArgumentNullException.ThrowIfNull(sort);
        Replace(old =>
        {
            if (sort.Mode == SortMode.Manual)
            {
                sort = SortChoice.ManualOrder;
            }

            if (old.IsSearchContext)
            {
                if (searchSort == sort || sort.Mode == SortMode.Manual)
                {
                    return null;
                }

                searchSort = sort;
            }
            else if (IsCollectionOpen)
            {
                if (collectionSort == sort || sort.Mode == SortMode.Relevance)
                {
                    return null;
                }

                collectionSort = sort;
            }
            else
            {
                if (browseSort == sort || sort.Mode is SortMode.Relevance or SortMode.Manual)
                {
                    return null;
                }

                browseSort = sort;
            }

            return Create(old.Text, old.ShowLessRelevant, ScopeFilter(), old.Image, old.Similar, old.Filters);
        });
    }

    /// <summary>
    /// Sets both orders at once, e.g. the ones remembered from the last session, and shows the results again in the one
    /// that applies. A relevance order for browsing is ignored.
    /// </summary>
    /// <param name="search">The order while searching.</param>
    /// <param name="browse">The order while browsing.</param>
    public void SetSorts(SortChoice search, SortChoice browse)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(browse);
        Replace(old =>
        {
            var browseOrder = browse.Mode is SortMode.Relevance or SortMode.Manual ? browseSort : browse;
            if (searchSort == search && browseSort == browseOrder)
            {
                return null;
            }

            searchSort = search;
            browseSort = browseOrder;
            return Create(old.Text, old.ShowLessRelevant, ScopeFilter(), old.Image, old.Similar, old.Filters);
        });
    }

    /// <summary>
    /// Sets the custom fields the results can be sorted by. An order by a field that isn't among them, because it was
    /// deleted or became a Text field, gives way to the default one, but stays chosen, so it returns with the field. The
    /// results are listed again only if this changes their order.
    /// </summary>
    /// <param name="fields">The fields, or <see langword="null"/> while they aren't read yet: until then a remembered
    /// order is taken as it is, so the results of a library that opens aren't listed twice.</param>
    public void SetSortFields(IReadOnlyList<SortField>? fields)
    {
        Replace(old =>
        {
            // Also pages of searches that aren't shown now: they may be sorted by a field whose choices were reordered.
            pages.Clear();
            var before = old.Sort.FieldId is { } id ? sortFields?.FirstOrDefault(field => field.Id == id) : null;
            sortFields = fields;
            var sort = CurrentSort(old.IsSearchContext);
            var isSameOrder = sort == old.Sort
                && (before is null || fields?.FirstOrDefault(field => field.Id == before.Id) is not { } after || after.SortsLike(before));
            if (isSameOrder)
            {
                return null;
            }

            return Create(old.Text, old.ShowLessRelevant, ScopeFilter(), old.Image, old.Similar, old.Filters);
        });
        SortFieldsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Gets the whole search set up now (E09-S09-T01): text, picture or "find similar" items, filters and the order in use.
    /// </summary>
    /// <returns>The search.</returns>
    public SearchDefinition Capture()
    {
        var search = current;
        return new SearchDefinition(search.Text, search.Filters, search.ChosenSort, search.Image, search.Similar);
    }

    /// <summary>
    /// Puts a whole search back at once (E09-S09, opening a saved search): its text, picture or "find similar" items, its
    /// filters, and its order, which becomes the search order or, for filters alone, the browse order. It runs once,
    /// within the current browse scope. A manual order, or relevance while browsing, is ignored.
    /// </summary>
    /// <param name="search">The search.</param>
    public void Restore(SearchDefinition search)
    {
        ArgumentNullException.ThrowIfNull(search);
        var text = search.Image is null && search.Similar is null && !string.IsNullOrWhiteSpace(search.Text) ? search.Text : string.Empty;
        var image = search.Similar is null ? search.Image : null;
        Replace(old =>
        {
            if (search.IsSearchContext)
            {
                if (search.Sort.Mode != SortMode.Manual)
                {
                    searchSort = search.Sort;
                }
            }
            else if (!IsCollectionOpen && search.Sort.Mode is not (SortMode.Relevance or SortMode.Manual))
            {
                browseSort = search.Sort;
            }

            return Create(text, showLessRelevant: false, ScopeFilter(), image, search.Similar, search.Filters);
        });
    }

    /// <summary>
    /// Runs the current "find similar" search again, e.g. once its item has been analyzed (E09-S03-T03).
    /// </summary>
    public void RefreshSimilar() => Replace(old => old.Similar is { } similar ? Create(string.Empty, old.ShowLessRelevant, old.Filter, similar: similar, filters: old.Filters) : null);

    /// <summary>
    /// Runs the current search, or browsing, again with the same text, picture, "find similar" item, filters and
    /// order (E16-S02, F5), so the results show changes made since they were listed.
    /// </summary>
    public void Refresh()
    {
        pages.Clear();
        Replace(old => Create(old.Text, old.ShowLessRelevant, ScopeFilter(), old.Image, old.Similar, old.Filters));
    }

    /// <summary>
    /// Takes over new values of custom fields: answers kept from before are dropped, and results sorted by one of the
    /// fields are listed again, since the items may have moved (MFC-1228).
    /// </summary>
    /// <param name="fields">The fields whose values changed; empty when it can be any.</param>
    /// <returns>Whether the results are listed again.</returns>
    public bool OnCustomValuesChanged(IReadOnlySet<Id<CustomField>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (current.Sort.FieldId is { } sorted && (fields.Count == 0 || fields.Contains(sorted)))
        {
            Refresh();
            return true;
        }

        pages.Clear();
        return false;
    }

    /// <summary>
    /// Includes or leaves out the less relevant semantic matches of the current search.
    /// </summary>
    /// <param name="show">Whether to include them.</param>
    public void SetShowLessRelevant(bool show) =>
        Replace(old => old.IsSearch && old.ShowLessRelevant != show ? Create(old.Text, show, old.Filter, old.Image, filters: old.Filters) : null);

    /// <inheritdoc />
    public async Task<int> CountAsync(CancellationToken cancellationToken)
    {
        var results = turn;
        var count = await CountResultsAsync(cancellationToken).ConfigureAwait(false);
        if (count == 0)
        {
            // No page follows.
            results.Shown.TrySetResult();
        }

        return count;
    }

    private async Task<int> CountResultsAsync(CancellationToken cancellationToken)
    {
        var search = current;
        if (!search.IsSearch)
        {
            SetSummary(null);
            return await browse.CountAsync(cancellationToken).ConfigureAwait(false);
        }

        return await RunAsync(
            search,
            0,
            cancellationToken,
            async token =>
            {
                var results = await SendAsync(search.Query(0, 1, includeFields: false), token).ConfigureAwait(false);
                if (ReferenceEquals(current, search))
                {
                    // Plain browsing in another order is a search only underneath: it has no notice.
                    SetSummary(search.HasSummary
                        ? new SearchSummary(search.Text, results.Mode, results.Semantic, results.TotalCount, results.LessRelevantCount, search.ShowLessRelevant, search.Similar, results.SkippedCount, results.UsedItemCount)
                        : null);
                }

                return results.TotalCount + search.Pinned;
            }).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<EmptyResultsReason> GetEmptyReasonAsync(CancellationToken cancellationToken)
    {
        // The browse source counts the scope without the search and the filters.
        if (await browse.CountAsync(cancellationToken).ConfigureAwait(false) > 0)
        {
            return EmptyResultsReason.NoMatch;
        }

        if (await sender.Send(new CountLibraryItemsQuery(), cancellationToken).ConfigureAwait(false) == 0)
        {
            return EmptyResultsReason.EmptyLibrary;
        }

        return browse.Scope == BrowseScope.Favorites ? EmptyResultsReason.NoFavorites : EmptyResultsReason.EmptyScope;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MediaItemSummary>> GetPageAsync(int offset, int limit, CancellationToken cancellationToken)
    {
        var results = turn;
        var page = await GetResultPageAsync(offset, limit, cancellationToken).ConfigureAwait(false);
        results.Shown.TrySetResult();
        return page;
    }

    /// <summary>
    /// Gets a token that is replaced with each new set of results: new text, filters, order or scope, not changed items.
    /// </summary>
    public object ResultsVersion => turn;

    /// <summary>
    /// Counts the values of filters among the results (E10-S06). It starts once the first page of the results is there, so
    /// it never delays them, and new results (another search, filter or scope) cancel it.
    /// </summary>
    /// <param name="groups">The groups of filters to count.</param>
    /// <param name="values">The values to count of some filters, as in <see cref="CountFacetsQuery.Values"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The counts, or <see langword="null"/> if the results were replaced meanwhile.</returns>
    public async Task<FacetCountResults?> CountFacetsAsync(
        IReadOnlyCollection<FilterGroup> groups,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? values,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ResultTurn results;
        IRequest<MediaSearchResults> search;
        lock (syncRoot)
        {
            results = turn;

            // Plain browsing keeps one search for every scope, so the scope is read now.
            search = (current.IsSearch ? current : Create(string.Empty, showLessRelevant: false, ScopeFilter(), filters: current.Filters)).Query(0, 1, includeFields: false);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, results.Cancellation.Token);
        try
        {
            await results.Shown.Task.WaitAsync(linked.Token).ConfigureAwait(false);
            var counts = await sender.Send(new CountFacetsQuery(search, groups) { Values = values ?? new Dictionary<string, IReadOnlyList<string>>() }, linked.Token).ConfigureAwait(false);
            return results.Cancellation.IsCancellationRequested ? null : counts;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && results.Cancellation.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<MediaItemSummary>> GetResultPageAsync(int offset, int limit, CancellationToken cancellationToken)
    {
        var search = current;
        if (!search.IsSearch)
        {
            return await browse.GetPageAsync(offset, limit, cancellationToken).ConfigureAwait(false);
        }

        return await RunAsync<IReadOnlyList<MediaItemSummary>>(
            search,
            [],
            cancellationToken,
            async token =>
            {
                // The source of a "find similar" search is result 0, before the hits.
                var source = offset == 0 ? search.PinnedSource : null;
                var take = Math.Min(limit, SearchQuery.MaxLimit) - (source is null ? 0 : 1);
                var answer = take == 0
                    ? null
                    : await SendAsync(search.Query(Math.Max(0, offset - search.Pinned), take, includeFields: true), token).ConfigureAwait(false);
                var hits = answer?.Hits ?? [];
                var terms = answer?.Terms ?? [];
                var ids = hits.Select(hit => hit.ItemId).ToList();
                if (source is not null)
                {
                    ids.Insert(0, source.ItemId);
                }

                var summaries = (await sender.Send(new GetItemSummariesQuery(ids), token).ConfigureAwait(false))
                    .ToDictionary(summary => summary.Id);
                var page = new List<MediaItemSummary>(ids.Count);
                if (source is not null && summaries.TryGetValue(source.ItemId, out var pinned))
                {
                    page.Add(pinned);
                    search.Matches[pinned.Id] = new ResultMatch(SearchFields.None, IsSemantic: false, IsLessRelevant: false, IsSource: true);
                }

                // Where in each video the words were said, for the hits that matched a transcript (E09-S06-T04, D886).
                var spoken = await FindSpokenMomentsAsync(hits, terms, token).ConfigureAwait(false);
                foreach (var hit in hits)
                {
                    if (summaries.TryGetValue(hit.ItemId, out var summary))
                    {
                        page.Add(summary);
                        search.Matches[hit.ItemId] = new ResultMatch(hit.MatchedFields, hit.Similarity is not null, hit.IsLessRelevant)
                        {
                            // Only a semantic hit has a keyframe moment (D886).
                            KeyframeMoment = hit.Similarity is not null && hit.KeyframeTime is { } time ? new MatchMoment(time, MomentKind.Keyframe) : null,

                            TranscriptMoment = spoken.TryGetValue(hit.ItemId, out var segment)
                                ? new MatchMoment(segment.Start, MomentKind.Transcript, segment.SegmentIndex)
                                : null,

                            // The words the keyword search matched, for the highlights (D885).
                            MatchedTerms = hit.MatchedFields != SearchFields.None ? terms : [],
                        };
                    }
                }

                return page;
            }).ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<Id<MediaItem>, TranscriptSegmentMatch>> FindSpokenMomentsAsync(
        IReadOnlyList<SearchHit> hits,
        IReadOnlyList<string> terms,
        CancellationToken cancellationToken)
    {
        var ids = hits.Where(hit => hit.MatchedFields.HasFlag(SearchFields.Transcript)).Select(hit => hit.ItemId).ToList();
        if (ids.Count == 0 || terms.Count == 0)
        {
            return new Dictionary<Id<MediaItem>, TranscriptSegmentMatch>();
        }

        try
        {
            return await sender.Send(new FindTranscriptMomentsQuery(ids, terms), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The moment only adds a seek: the page shows without it rather than failing.
            return new Dictionary<Id<MediaItem>, TranscriptSegmentMatch>();
        }
    }

    /// <inheritdoc />
    public async Task<int> PositionOfAsync(Id<MediaItem> itemId, CancellationToken cancellationToken)
    {
        var search = current;
        if (!search.IsSearch)
        {
            return await browse.PositionOfAsync(itemId, cancellationToken).ConfigureAwait(false);
        }

        var ids = await AllIdsAsync(search, cancellationToken).ConfigureAwait(false);
        return Math.Max(0, ids.IndexOf(itemId));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Id<MediaItem>>> GetIdsAsync(int offset, int limit, Id<MediaItem>? newest, CancellationToken cancellationToken)
    {
        var search = current;
        if (!search.IsSearch)
        {
            return await browse.GetIdsAsync(offset, limit, newest, cancellationToken).ConfigureAwait(false);
        }

        // The results added up to the boundary are the ones whose UUIDv7 isn't newer, in any order (E10-S04-T02).
        var ids = await AllIdsAsync(search, cancellationToken).ConfigureAwait(false);
        return [.. (newest is { } boundary ? ids.Where(id => ItemSelection.IsUpTo(id, boundary)) : ids).Skip(offset).Take(limit)];
    }

    /// <inheritdoc />
    public async Task<Id<MediaItem>?> GetNewestIdAsync(CancellationToken cancellationToken)
    {
        var search = current;
        var ids = await browse.GetIdsAsync(0, 1, null, cancellationToken).ConfigureAwait(false);
        Id<MediaItem>? newest = ids.Count == 0 ? null : ids[0];
        if (!search.IsSearch)
        {
            return newest;
        }

        // The scope is read as of now, so Recently imported can be empty while an earlier search still shows its hits.
        if (newest is null)
        {
            foreach (var id in await AllIdsAsync(search, cancellationToken).ConfigureAwait(false))
            {
                if (newest is not { } latest || !ItemSelection.IsUpTo(id, latest))
                {
                    newest = id;
                }
            }
        }

        // Every result is in the browse scope, whose newest item is first in the item list; the pinned source of a
        // "find similar" search may come from outside it.
        if (search.PinnedSource is { } similar && (newest is not { } scopeNewest || !ItemSelection.IsUpTo(similar.ItemId, scopeNewest)))
        {
            newest = similar.ItemId;
        }

        return newest;
    }

    /// <inheritdoc />
    public async Task<int> CountNewerAsync(Id<MediaItem> newest, CancellationToken cancellationToken)
    {
        var search = current;
        if (!search.IsSearch)
        {
            return await browse.PositionOfAsync(newest, cancellationToken).ConfigureAwait(false);
        }

        var ids = await AllIdsAsync(search, cancellationToken).ConfigureAwait(false);
        return ids.Count(id => !ItemSelection.IsUpTo(id, newest));
    }

    /// <inheritdoc />
    public async Task<IReadOnlySet<Id<MediaItem>>> GetExistingIdsAsync(IReadOnlyCollection<Id<MediaItem>> ids, CancellationToken cancellationToken)
    {
        var search = current;
        if (!search.IsSearch)
        {
            return await browse.GetExistingIdsAsync(ids, cancellationToken).ConfigureAwait(false);
        }

        var all = (await AllIdsAsync(search, cancellationToken).ConfigureAwait(false)).ToHashSet();
        return ids.Where(all.Contains).ToHashSet();
    }

    /// <inheritdoc />
    public ResultMatch? GetMatch(Id<MediaItem> itemId) => current.Matches.GetValueOrDefault(itemId);

    // Every hit's ID in result order: the grid asks for them to select ranges and everything, and to find an item.
    // The list is read once per search and shared; it is cancelled only when the search is replaced.
    private async Task<List<Id<MediaItem>>> AllIdsAsync(ActiveSearch search, CancellationToken cancellationToken)
    {
        Task<List<Id<MediaItem>>> task;
        lock (search)
        {
            if (search.AllIds is { IsFaulted: true } or { IsCanceled: true })
            {
                search.AllIds = null;
            }

            task = search.AllIds ??= RunAsync(
                search,
                [],
                CancellationToken.None,
                async token =>
                {
                    var ids = new List<Id<MediaItem>>();
                    if (search.PinnedSource is { } similar)
                    {
                        ids.Add(similar.ItemId);
                    }

                    while (true)
                    {
                        var page = await SendAsync(search.Query(ids.Count - search.Pinned, IdPageSize, includeFields: false), token).ConfigureAwait(false);
                        ids.AddRange(page.Hits.Select(hit => hit.ItemId));
                        if (page.Hits.Count < IdPageSize || ids.Count - search.Pinned >= page.TotalCount)
                        {
                            return ids;
                        }
                    }
                });
        }

        return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    // The first page of a text search comes from the cache when the same search ran lately (E09-S02-T02); the other
    // searches always run.
    private async Task<MediaSearchResults> SendAsync(IRequest<MediaSearchResults> request, CancellationToken cancellationToken)
    {
        if (request is not SearchMediaQuery query || !SearchPageCache.CanCache(query))
        {
            return await sender.Send(request, cancellationToken).ConfigureAwait(false);
        }

        if (pages.TryGet(query, out var cached))
        {
            return cached;
        }

        var readAt = pages.Version;
        var results = await sender.Send(query, cancellationToken).ConfigureAwait(false);
        if (SearchPageCache.CanCache(results))
        {
            pages.Set(query, results, readAt);
        }

        return results;
    }

    // A superseded search ends quietly with the fallback, even when its answer was already complete: its caller is about
    // to refresh for the new one.
    private static async Task<T> RunAsync<T>(ActiveSearch search, T fallback, CancellationToken cancellationToken, Func<CancellationToken, Task<T>> run)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, search.Cancellation.Token);
        try
        {
            var result = await run(linked.Token).ConfigureAwait(false);

            // A search replaced while its answer was on the way must not show it: results never arrive out of order.
            return !cancellationToken.IsCancellationRequested && search.Cancellation.IsCancellationRequested ? fallback : result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && search.Cancellation.IsCancellationRequested)
        {
            return fallback;
        }
    }

    // Search covers the items of the selected browse scope; Excluded items never pass the search filter (D048).
    private SearchFilter ScopeFilter()
    {
        var filter = browse.CurrentFilter;
        return new SearchFilter { FolderId = filter.FolderId, Subfolder = filter.Subfolder, ImportedSince = filter.ImportedSince, IsFavorite = filter.IsFavorite, CollectionId = filter.CollectionId, IncludeSubCollections = filter.IncludeSubCollections };
    }

    private SortChoice ChosenSort(bool isSearchContext) => isSearchContext ? searchSort : IsCollectionOpen ? collectionSort : browseSort;

    private SortChoice CurrentSort(bool isSearchContext) =>
        Usable(ChosenSort(isSearchContext), isSearchContext ? SortChoice.SearchDefault : IsCollectionOpen ? SortChoice.ManualOrder : SortChoice.BrowseDefault);

    // The chosen order, or the default one if it sorts by a field that can't be sorted by now.
    private SortChoice Usable(SortChoice chosen, SortChoice fallback) =>
        chosen.Mode == SortMode.CustomField && sortFields is { } known && !known.Any(field => field.Id == chosen.FieldId) ? fallback : chosen;

    private ActiveSearch Create(
        string text,
        bool showLessRelevant,
        SearchFilter filter,
        ReferenceImage? image = null,
        SimilarSource? similar = null,
        FilterState? filters = null)
    {
        var state = filters ?? FilterState.Empty;
        var hasConditions = filterRegistry is null ? !state.IsEmpty : state.ToConditions(filterRegistry).Count > 0;
        var isSearchContext = text.Length > 0 || image is not null || similar is not null;
        return new ActiveSearch(text, showLessRelevant, filter, image, similar, state, hasConditions, CurrentSort(isSearchContext), ChosenSort(isSearchContext));
    }

    private void Restart()
    {
        ActiveSearch old;
        ResultTurn? oldTurn;
        bool isReplaced;
        lock (syncRoot)
        {
            old = current;

            // A collection always opens in manual order (D701): the sort picked in one lasts only while it stays open.
            var opened = (object?)CollectionId;
            if (!Equals(opened, sortedCollection))
            {
                sortedCollection = opened;
                collectionSort = SortChoice.ManualOrder;
            }

            var next = Create(old.Text, old.ShowLessRelevant, ScopeFilter(), old.Image, old.Similar, old.Filters);

            // Plain browsing in the item list's order needs no search; a new scope can bring another order (a collection's).
            isReplaced = old.IsSearch || next.IsSearch;
            if (isReplaced)
            {
                current = next;
            }

            // After the search: who reads the new turn must get the new search, or its answer would count as shown.
            // Changed items alone are no new results: during an import they'd cancel every count.
            var subject = browse.Subject;
            oldTurn = subject == turnSubject ? null : turn;
            if (oldTurn is not null)
            {
                turn = new ResultTurn();
                turnSubject = subject;
            }
        }

        oldTurn?.Cancellation.Cancel();
        if (isReplaced)
        {
            old.Cancellation.Cancel();
        }
    }

    private void Replace(Func<ActiveSearch, ActiveSearch?> change)
    {
        ActiveSearch old;
        ResultTurn oldTurn;
        lock (syncRoot)
        {
            old = current;
            if (change(old) is not { } next)
            {
                return;
            }

            current = next;
            oldTurn = turn;
            turn = new ResultTurn();
        }

        oldTurn.Cancellation.Cancel();
        old.Cancellation.Cancel();
        if (!current.IsSearch)
        {
            SetSummary(null);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SetSummary(SearchSummary? summary)
    {
        if (Equals(Summary, summary))
        {
            return;
        }

        Summary = summary;
        SummaryChanged?.Invoke(this, EventArgs.Empty);
    }

    // One set of results on show, also when plain browsing goes to another scope.
    private sealed class ResultTurn
    {
        public CancellationTokenSource Cancellation { get; } = new();

        // Done when the first page was read, or there's none.
        public TaskCompletionSource Shown { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ActiveSearch(
        string text,
        bool showLessRelevant,
        SearchFilter filter,
        ReferenceImage? image = null,
        SimilarSource? similar = null,
        FilterState? filters = null,
        bool hasConditions = false,
        SortChoice? sort = null,
        SortChoice? chosenSort = null)
    {
        // The order of the M1 browse results (D177), which the library's item list gives without the search index.
        private static readonly SortChoice RepositoryOrder = new(SortMode.ImportDate, Descending: true);

        public string Text { get; } = text;

        public SearchFilter Filter { get; } = filter;

        public bool ShowLessRelevant { get; } = showLessRelevant;

        public ReferenceImage? Image { get; } = image;

        public SimilarSource? Similar { get; } = similar;

        public FilterState Filters { get; } = filters ?? FilterState.Empty;

        public SortChoice Sort { get; } = sort ?? SortChoice.BrowseDefault;

        // What the user chose: another order than Sort only while its custom field can't be sorted by.
        public SortChoice ChosenSort { get; } = chosenSort ?? sort ?? SortChoice.BrowseDefault;

        public bool IsSearchContext => Text.Length > 0 || Image is not null || Similar is not null;

        // Filters alone make a search too: browsing through the search index, which applies them. A state whose filters
        // are all unregistered or unavailable filters nothing, so it browses plainly.
        public bool HasSummary => IsSearchContext || hasConditions;

        // Browsing in any order but the item list's goes through the search index, which has the sort keys (E10-S04).
        public bool IsSearch => HasSummary || Sort != RepositoryOrder;

        // How many results come before the hits: the source of a "find similar" search.
        public int Pinned => PinnedSource is null ? 0 : 1;

        // The source is shown first only when it is one item; several are left out of the results (E09-S11).
        public SimilarSource? PinnedSource => Similar is { IsSingle: true } ? Similar : null;

        public CancellationTokenSource Cancellation { get; } = new();

        public Task<List<Id<MediaItem>>>? AllIds { get; set; }

        public ConcurrentDictionary<Id<MediaItem>, ResultMatch> Matches { get; } = new();

        public IRequest<MediaSearchResults> Query(int offset, int limit, bool includeFields) => Similar is { } similar
            ? new FindSimilarQuery(similar.ItemIds) { Filter = Filter, Filters = Filters, Sort = Sort.Mode, ReverseSort = Sort.ReverseSort, SortFieldId = Sort.FieldId, Offset = offset, Limit = limit }
            : new SearchMediaQuery
            {
                Text = Text,
                ReferenceImage = Image,
                Filter = Filter,
                Filters = Filters,

                Sort = Sort.Mode,
                ReverseSort = Sort.ReverseSort,
                SortFieldId = Sort.FieldId,
                Offset = offset,
                Limit = limit,
                IncludeMatchedFields = includeFields,
                ShowLessRelevant = ShowLessRelevant,
            };
    }
}

using System.Collections.Concurrent;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.FindSimilar;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Search.CountFacets;

/// <summary>
/// Handles <see cref="CountFacetsQuery"/>. The filters that aren't set are counted together among the results; each set
/// filter needs the results without it (D1197), so it's counted in a search of its own, one after another.
/// </summary>
/// <param name="index">The search index.</param>
/// <param name="session">The open library.</param>
/// <param name="encoder">The query encoder.</param>
/// <param name="filters">The registered filters.</param>
/// <param name="operators">Maps the operators in the text.</param>
/// <param name="time">The clock of the time limit.</param>
/// <param name="logger">Logger.</param>
public sealed class CountFacetsQueryHandler(
    ISearchIndex index,
    ILibrarySession session,
    SemanticQueryEncoder encoder,
    FilterRegistry filters,
    QueryMapper operators,
    TimeProvider time,
    ILogger<CountFacetsQueryHandler> logger) : IRequestHandler<CountFacetsQuery, FacetCountResults>
{
    private readonly MediaSearchPlanner planner = new(encoder, filters, operators, logger);

    /// <inheritdoc />
    public async Task<FacetCountResults> Handle(CountFacetsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Search is not (SearchMediaQuery or FindSimilarQuery))
        {
            throw new ArgumentException($"Facets of a {request.Search?.GetType().Name ?? "null"} can't be counted.", nameof(request));
        }

        var counted = new ConcurrentDictionary<string, FacetCounts>(StringComparer.Ordinal);
        using var limit = new CancellationTokenSource(CountFacetsQuery.TimeLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        var token = linked.Token;
        var counting = Task.Run(() => CountAsync(request, counted, token), CancellationToken.None);

        // Nobody waits for a count left running, so its failure is looked at here.
        _ = counting.ContinueWith(static left => left.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        try
        {
            // Not every step stops at once when it's cancelled, but the limit holds: the running step ends on its own, and
            // its result isn't used. This waits on the count's own token: waiting on the limit's would end first, and
            // disposing the linked source would then leave the count running to its end.
            await counting.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && limit.IsCancellationRequested)
        {
            logger.LogWarning("Counting filter values took over {Limit}; {Count} filters were counted", CountFacetsQuery.TimeLimit, counted.Count);
        }
#pragma warning disable CA1031 // Counts are an extra: without them the panel shows no numbers (D1200).
        catch (Exception exception) when (exception is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Counting filter values failed; {Count} filters were counted", counted.Count);
        }

        return new FacetCountResults(new Dictionary<string, FacetCounts>(counted, StringComparer.Ordinal));
    }

    private async Task CountAsync(CountFacetsQuery request, ConcurrentDictionary<string, FacetCounts> counted, CancellationToken cancellationToken)
    {
        var (query, state, baseFilter) = await PlanAsync(request.Search, cancellationToken).ConfigureAwait(false);
        if (query is null)
        {
            return;
        }

        var unset = new List<FacetRequest>();
        var set = new List<FacetRequest>();
        foreach (var filter in filters.Available.OfType<IFacetFilter>().Where(filter => request.Groups.Contains(filter.Group) || request.Values.ContainsKey(filter.Id)))
        {
            if (await FindValuesAsync(request, filter, cancellationToken).ConfigureAwait(false) is { Count: > 0 } values)
            {
                var current = state.Get(filter.Id);
                (current is null ? unset : set).Add(new FacetRequest(filter, values, current));
            }
        }

        await CountAsync(query, unset, counted, cancellationToken).ConfigureAwait(false);
        foreach (var facet in set)
        {
            // The filter is off, but for the part that always applies, such as excluded tags.
            var others = state.Set(facet.Filter.Id, facet.Filter.GetFixedPart(facet.Current!));
            await CountAsync(query with { Filter = others.ApplyTo(baseFilter, filters) }, [facet], counted, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task CountAsync(SearchQuery query, List<FacetRequest> facets, ConcurrentDictionary<string, FacetCounts> counted, CancellationToken cancellationToken)
    {
        await foreach (var counts in index.CountFacetsAsync(query, facets, cancellationToken).ConfigureAwait(false))
        {
            // A cut search may have left out the items of a value it didn't find, so 0 would be wrong (D1200).
            counted[counts.FilterId] = counts.LimitReached
                ? counts with { Counts = counts.Counts.Where(pair => pair.Value > 0).ToDictionary(StringComparer.Ordinal) }
                : counts;
        }
    }

    private async Task<IReadOnlyList<string>> FindValuesAsync(CountFacetsQuery request, IFacetFilter filter, CancellationToken cancellationToken)
    {
        if (request.Values.TryGetValue(filter.Id, out var asked))
        {
            return [.. asked.Distinct(StringComparer.Ordinal)];
        }

        try
        {
            return await filter.GetFacetValuesAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // One filter without values must not hide the numbers of the others.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Reading the values of the filter {Filter} failed", filter.Id);
            return [];
        }
    }

    private async Task<(SearchQuery? Query, FilterState State, SearchFilter BaseFilter)> PlanAsync(IRequest<MediaSearchResults> search, CancellationToken cancellationToken)
    {
        switch (search)
        {
            case SearchMediaQuery media:
                var plan = await planner.PlanAsync(media, cancellationToken).ConfigureAwait(false);
                return (plan.Query, plan.Filters, plan.BaseFilter);
            case FindSimilarQuery similar:
                var query = session.Current is { } library ? await FindSimilarQueryHandler.PlanAsync(library, similar, filters, cancellationToken).ConfigureAwait(false) : null;
                return (query, similar.Filters, similar.Filter);
            default:
                throw new NotSupportedException();
        }
    }
}

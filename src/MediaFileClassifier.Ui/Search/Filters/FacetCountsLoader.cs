using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// Fetches the counts of the Filters flyout (E10-S06, D1229): one open group at a time, only while the flyout is open,
/// and again when the results, the library's items or the values on screen change. Lives on the UI thread.
/// </summary>
public sealed class FacetCountsLoader
{
    /// <summary>
    /// How often changed items alone, as during an import, refresh the counts.
    /// </summary>
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a first count runs before the rows say it's loading.
    /// </summary>
    internal static readonly TimeSpan LoadingDelay = TimeSpan.FromMilliseconds(300);

    private readonly SearchResultSource source;
    private readonly IReadOnlyList<FilterGroupViewModel> groups;
    private readonly TimeProvider clock;
    private readonly ILogger? logger;

    // What each group's numbers were counted for.
    private readonly Dictionary<FilterGroup, Key> counted = [];

    private object version;
    private int itemsRevision;
    private DateTimeOffset lastRefresh = DateTimeOffset.MinValue;
    private bool refreshPending;
    private bool isOpen;
    private bool running;
    private (FilterGroupViewModel Group, Key Key, CancellationTokenSource Cancellation)? current;

    internal FacetCountsLoader(SearchResultSource source, IReadOnlyList<FilterGroupViewModel> groups, TimeProvider clock, ILogger? logger)
    {
        this.source = source;
        this.groups = groups;
        this.clock = clock;
        this.logger = logger;
        version = source.ResultsVersion;
    }

    /// <summary>
    /// Gets a value indicating whether there are counts still to fetch.
    /// </summary>
    internal bool IsCounting => running;

    /// <summary>
    /// Says whether the flyout is open. Closing it stops the count.
    /// </summary>
    /// <param name="open">Whether it's open.</param>
    public void SetOpen(bool open)
    {
        if (isOpen == open)
        {
            return;
        }

        isOpen = open;
        if (open)
        {
            Update();
        }
        else
        {
            current?.Cancellation.Cancel();
        }
    }

    /// <summary>
    /// The results or the library's items changed. New results grey the numbers and are counted at once; changed items
    /// alone are counted at most every <see cref="RefreshInterval"/>, without stopping the running count.
    /// </summary>
    internal void OnSourceChanged()
    {
        var latest = source.ResultsVersion;
        if (!ReferenceEquals(latest, version))
        {
            version = latest;
            foreach (var target in groups.SelectMany(Targets))
            {
                target.MarkCountsStale();
            }

            Update();
        }
        else if (!refreshPending)
        {
            refreshPending = true;
            _ = RefreshLaterAsync();
        }
    }

    /// <summary>
    /// The controls were built again: nothing shown has numbers now.
    /// </summary>
    internal void Reset()
    {
        counted.Clear();
        current?.Cancellation.Cancel();
        Update();
    }

    /// <summary>
    /// Counts whatever open group has numbers that no longer fit, such as after a group opens or the values on screen
    /// change.
    /// </summary>
    internal void Update()
    {
        // Changed items alone don't stop it: during an import no count would ever finish.
        if (current is { } counting && counting.Key.Values != KeyFor(counting.Group).Values && ReferenceEquals(counting.Key.Version, version))
        {
            // Other values are on screen now: count those instead.
            counting.Cancellation.Cancel();
        }

        if (!running)
        {
            _ = RunAsync();
        }
    }

    private static IEnumerable<IFacetCountTarget> Targets(FilterGroupViewModel group) => group.Editors.OfType<IFacetCountTarget>().Where(target => target.HasCounts);

    private static Dictionary<string, IReadOnlyList<string>> NamedValues(FilterGroupViewModel group) =>
        group.Editors
            .Where(editor => editor is IFacetCountTarget { NamedValues.Count: > 0 })
            .ToDictionary(editor => editor.Id, editor => ((IFacetCountTarget)editor).NamedValues!);

    private async Task RefreshLaterAsync()
    {
        var wait = lastRefresh + RefreshInterval - clock.GetUtcNow();
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, clock).ConfigureAwait(true);
        }

        refreshPending = false;
        lastRefresh = clock.GetUtcNow();
        itemsRevision++;
        Update();
    }

    private Key KeyFor(FilterGroupViewModel group) =>
        new(version, itemsRevision, string.Join('\n', NamedValues(group).Select(named => named.Key + "=" + string.Join('\t', named.Value))));

    // The group counted longest ago goes first, so a slow one can't keep the others from their turn during an import.
    private FilterGroupViewModel? NextGroup() =>
        groups
            .Where(group => group.IsExpanded && Targets(group).Any() && (!counted.TryGetValue(group.Group, out var key) || key != KeyFor(group)))
            .OrderBy(group => counted.TryGetValue(group.Group, out var key) ? key.ItemsRevision : -1)
            .FirstOrDefault();

    private async Task RunAsync()
    {
        running = true;
        try
        {
            while (isOpen && NextGroup() is { } group)
            {
                await CountAsync(group).ConfigureAwait(true);
            }
        }
        finally
        {
            running = false;
        }
    }

    private async Task CountAsync(FilterGroupViewModel group)
    {
        using var cancellation = new CancellationTokenSource();
        var key = KeyFor(group);
        var values = NamedValues(group);
        current = (group, key, cancellation);
        _ = MarkLoadingLaterAsync(group, cancellation.Token);
        try
        {
            // Off the UI thread: SQLite's calls aren't really asynchronous.
            var results = await Task.Run(() => source.CountFacetsAsync([group.Group], values, cancellation.Token), cancellation.Token).ConfigureAwait(true);

            // New results replaced these: the loop counts them next.
            if (results is null || cancellation.IsCancellationRequested || !ReferenceEquals(key.Version, source.ResultsVersion))
            {
                Follow();
                return;
            }

            counted[group.Group] = key;
            Show(group, id => results.Filters.GetValueOrDefault(id));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            // No numbers and no message (D1200); the same values aren't tried again.
            logger?.LogWarning(exception, "The counts of the {Group} filters failed", group.Group);
            counted[group.Group] = key;
            Show(group, _ => null);
        }
        finally
        {
            current = null;
            await cancellation.CancelAsync().ConfigureAwait(true);
        }
    }

    // The results can be replaced before the change arrives here.
    private void Follow()
    {
        if (!ReferenceEquals(version, source.ResultsVersion))
        {
            OnSourceChanged();
        }
    }

    private static void Show(FilterGroupViewModel group, Func<string, Infrastructure.Abstractions.Search.FacetCounts?> counts)
    {
        foreach (var editor in group.Editors)
        {
            (editor as IFacetCountTarget)?.ShowCounts(counts(editor.Id));
        }
    }

    private async Task MarkLoadingLaterAsync(FilterGroupViewModel group, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(LoadingDelay, clock, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // The numbers can have arrived while this waited for its turn on the UI thread.
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        foreach (var target in Targets(group))
        {
            target.MarkCountsLoading();
        }
    }

    private readonly record struct Key(object Version, int ItemsRevision, string Values);
}

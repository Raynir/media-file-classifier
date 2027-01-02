using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Search;

/// <summary>
/// The first part of the search text that is searched as plain text, and why (E09-S10-T03), for the hint in the notice bar.
/// </summary>
/// <param name="Kind">Why.</param>
/// <param name="Token">The part of the text, as typed.</param>
/// <param name="Field">The operator's name as typed, without the colon and the minus, or <see langword="null"/> for a part with no colon.</param>
/// <param name="Value">The value after the colon, without quotes.</param>
public sealed record SearchQueryHint(QueryHintKind Kind, string Token, string? Field, string Value);

/// <summary>
/// Keeps the search text and the filters in step, both ways (E09-S10-T03, D786, D787). The operators in the text are
/// applied as filters at once, so the filter panel, the chips and the quick chips show them; a filter changed in the
/// panel or by a chip rewrites its operator in the text. The sync never loops: text to filters remembers the filters it
/// wrote, so only another change of the filters is written back to the text, and that rewrite then maps to the same
/// filters.
/// </summary>
/// <remarks>
/// It lives on the UI thread. The search itself still reads the operators from the text (E09-S10-T02), so the results
/// don't depend on this sync; it makes the filter UI agree with them.
/// </remarks>
public sealed partial class SearchQuerySync : IDisposable
{
    /// <summary>
    /// Whether filters set in the panel are also written to the search text as operators (D788). Off by default: the text
    /// stays as typed, and only an operator that is already in the text is kept in step.
    /// </summary>
    public static readonly BooleanSetting ShowFiltersAsOperators = new(
        "search.showFiltersAsOperators", SettingScope.App, SettingCategories.Search, "Setting_ShowFiltersAsOperators", defaultValue: false)
    {
        Order = 110,
        HelpKey = "Setting_ShowFiltersAsOperators_Help",
    };

    // The operators each filter is written with. A filter that isn't here has no operator and is never written to the text.
    private static readonly Dictionary<string, QueryField[]> OperatorsOf = new(StringComparer.Ordinal)
    {
        [QueryFilterIds.MediaType] = [QueryField.Type],
        [QueryFilterIds.FileFormat] = [QueryField.Format],
        [QueryFilterIds.Favorite] = [QueryField.Favorite],
        [QueryFilterIds.Date] = [QueryField.After, QueryField.Before],
        [QueryFilterIds.Tags] = [QueryField.Tag],
        [QueryFilterIds.Folder] = [QueryField.Folder],
        [QueryFilterIds.Collection] = [QueryField.Collection],
    };

    private readonly SearchResultSource source;
    private readonly QueryMapper mapper;
    private readonly ISettingsStore? settings;
    private readonly ILogger logger;
    private HashSet<string> owned = [];
    private FilterState lastSeen;
    private string text = string.Empty;
    private Task tail = Task.CompletedTask;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchQuerySync"/> class.
    /// </summary>
    /// <param name="source">The search, whose filters and text are kept in step.</param>
    /// <param name="mapper">Reads and writes the operators.</param>
    /// <param name="settings">Holds <see cref="ShowFiltersAsOperators"/>, or <see langword="null"/> for the default (off).</param>
    /// <param name="logger">Logger.</param>
    public SearchQuerySync(SearchResultSource source, QueryMapper mapper, ISettingsStore? settings = null, ILogger<SearchQuerySync>? logger = null)
    {
        this.source = source;
        this.mapper = mapper;
        this.settings = settings;
        this.logger = logger ?? NullLogger<SearchQuerySync>.Instance;
        lastSeen = source.Filters;
        source.Changed += OnSourceChanged;
    }

    /// <summary>
    /// Raised when the filters need a different search text: the operators were rewritten, added or removed. The search
    /// bar puts the text in the box and searches at once.
    /// </summary>
    public event Action<string>? TextRewritten;

    /// <summary>
    /// Raised when the set of filters the text sets, or the hint, changed.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised when something asks for the syntax help (the hint's link in the notice bar).
    /// </summary>
    public event EventHandler? HelpRequested;

    /// <summary>
    /// Gets the IDs of the filters the search text sets now; the chips mark them as from the search bar.
    /// </summary>
    public IReadOnlySet<string> OwnedFilters => owned;

    /// <summary>
    /// Gets the first part of the text that is searched as plain text, or <see langword="null"/>.
    /// </summary>
    public SearchQueryHint? Hint { get; private set; }

    /// <summary>
    /// Gets a task that completes once the work asked for so far is done; for tests, which wait on it instead of a delay.
    /// </summary>
    public Task Settled => tail;

    /// <summary>
    /// Tells the sync the search box's text changed, as typed or set.
    /// </summary>
    /// <param name="value">The text.</param>
    public void OnTextChanged(string value)
    {
        text = value;
        Enqueue(() => ApplyTextAsync(value));
    }

    /// <summary>
    /// Asks for the syntax help to open.
    /// </summary>
    public void RequestHelp() => HelpRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Gets the operators of a filter as they are in the text, e.g. <c>type:video</c>, for a chip's tooltip.
    /// </summary>
    /// <param name="filterId">The filter's ID.</param>
    /// <returns>The operators, or <see langword="null"/> if the text has none for it.</returns>
    public string? DescribeOperators(string filterId)
    {
        if (!OperatorsOf.TryGetValue(filterId, out var fields))
        {
            return null;
        }

        var nodes = QueryParser.Parse(SearchText.Normalise(text)).Nodes.OfType<FieldNode>().Where(node => fields.Contains(node.Field)).ToList();
        return nodes.Count == 0 ? null : QueryFormatter.Format(nodes);
    }

    /// <inheritdoc />
    public void Dispose() => source.Changed -= OnSourceChanged;

    private static SearchQueryHint? ToHint(ParsedQuery query, IReadOnlyList<QueryHint> hints)
    {
        if (hints.Count == 0)
        {
            return null;
        }

        var hint = hints.OrderBy(item => item.Span.Start).First();
        var start = Math.Clamp(hint.Span.Start, 0, query.Text.Length);
        var token = query.Text.Substring(start, Math.Clamp(hint.Span.Length, 0, query.Text.Length - start));
        var colon = token.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return new SearchQueryHint(hint.Kind, token, null, string.Empty);
        }

        return new SearchQueryHint(hint.Kind, token, token[..colon].TrimStart('-'), token[(colon + 1)..].Trim('"'));
    }

    // Takes out the text of a span with one space next to it, so no double spaces are left.
    private static string Remove(string value, QuerySpan span)
    {
        var start = span.Start;
        var end = span.End;
        if (end < value.Length && value[end] == ' ')
        {
            end++;
        }
        else if (start > 0 && value[start - 1] == ' ')
        {
            start--;
        }

        return value.Remove(start, end - start);
    }

    private void Enqueue(Func<Task> work)
    {
        var previous = tail;
        tail = Run();

        async Task Run()
        {
            try
            {
                await previous.ConfigureAwait(true);
                await work().ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Keeping the search text and the filters in step failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    private async Task ApplyTextAsync(string value)
    {
        // A newer text is queued behind this one; its result is the one that counts.
        if (value != text)
        {
            return;
        }

        var query = QueryParser.Parse(SearchText.Normalise(value));
        var mapping = await mapper.MapAsync(query).ConfigureAwait(true);
        if (value != text)
        {
            return;
        }

        var now = mapping.Filters.Values.Keys.ToHashSet(StringComparer.Ordinal);
        var filters = owned.Where(id => !now.Contains(id)).Aggregate(source.Filters, (state, id) => state.Remove(id));
        filters = mapping.ApplyTo(filters);
        var hint = ToHint(query, mapping.Hints);
        var changed = !now.SetEquals(owned) || hint != Hint;
        owned = now;
        Hint = hint;
        if (!filters.Equals(source.Filters))
        {
            // Before the change is announced, so it isn't taken for one made in the panel.
            lastSeen = filters;
            source.SetFilters(filters);
        }

        lastSeen = source.Filters;
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            OnFiltersChanged();
        }
        else
        {
            Dispatcher.UIThread.Post(OnFiltersChanged);
        }
    }

    // A change of the filters that this sync didn't make: the panel or a chip changed them.
    private void OnFiltersChanged()
    {
        var current = source.Filters;
        var previous = lastSeen;
        if (current.Equals(previous))
        {
            return;
        }

        lastSeen = current;
        var changed = OperatorsOf.Keys.Where(id => !Equals(previous.Get(id), current.Get(id))).ToList();
        if (changed.Count > 0)
        {
            Enqueue(() => WriteToTextAsync(changed));
        }
    }

    private async Task WriteToTextAsync(IReadOnlyList<string> changed)
    {
        var start = text;
        var rewritten = start;
        var panelOnly = new List<string>();
        foreach (var id in changed)
        {
            rewritten = await RewriteAsync(rewritten, id, panelOnly).ConfigureAwait(true);
        }

        // Text typed while this was worked out wins.
        if (rewritten != start && start == text)
        {
            // The panel's filters that have no operator are no longer set by the text, so the rewritten text must not
            // remove them (MFC-1143).
            var released = panelOnly.Count(id => owned.Remove(id));
            text = rewritten;
            if (released > 0)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }

            TextRewritten?.Invoke(rewritten);
        }
    }

    private async Task<string> RewriteAsync(string value, string id, List<string> panelOnly)
    {
        var query = QueryParser.Parse(SearchText.Normalise(value));
        var fields = OperatorsOf[id];
        var existing = query.Nodes.OfType<FieldNode>().Where(node => fields.Contains(node.Field)).OrderBy(node => node.Span.Start).ToList();
        var filter = source.Filters.Get(id);
        var show = settings?.Get(ShowFiltersAsOperators) ?? false;
        if (existing.Count == 0 && (filter is null || !show))
        {
            return value;
        }

        var written = new List<FieldNode>();
        if (filter is not null)
        {
            var operators = await mapper.ToOperatorsAsync(FilterState.Empty.Set(id, filter)).ConfigureAwait(true);

            // A filter the syntax can't say exactly (a date preset, "any of" tags) stays a panel filter; a stale
            // operator for it would override it in the search, so it goes.
            if (operators.Unexpressed.Count == 0)
            {
                written.AddRange(operators.Nodes);
            }
            else
            {
                panelOnly.Add(id);
            }
        }

        if (existing.Count == 0)
        {
            var added = QueryFormatter.Format(written);
            return added.Length == 0 ? value : query.Text.Length == 0 ? added : query.Text + " " + added;
        }

        // The operators go where the first one was; the others go.
        var result = query.Text;
        foreach (var node in existing.OrderByDescending(node => node.Span.Start))
        {
            result = Remove(result, node.Span);
        }

        if (written.Count == 0)
        {
            return result;
        }

        var at = Math.Min(existing[0].Span.Start, result.Length);
        var insert = QueryFormatter.Format(written);
        var before = at > 0 && result[at - 1] != ' ' ? " " : string.Empty;
        var after = at < result.Length && result[at] != ' ' ? " " : string.Empty;
        return result.Insert(at, before + insert + after);
    }
}

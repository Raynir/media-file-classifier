using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.UseCases.Search.Filters;

/// <summary>
/// Every registered filter (E10-S01): the singleton <see cref="IFilterDefinition"/> services, in panel order. Adding a
/// filter is registering a definition (spec 1.11). After them come the filters of the open library's custom fields
/// (E07-S06), which <see cref="CustomFieldFilters"/> keeps up to date.
/// </summary>
public sealed class FilterRegistry
{
    private readonly Dictionary<string, IFilterDefinition> byId;
    private readonly IReadOnlyList<IFilterDefinition> builtIn;

    // Replaced as a whole, so a search that runs meanwhile sees the old filters or the new ones.
    private volatile Filters current;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterRegistry"/> class.
    /// </summary>
    /// <param name="filters">The registered filters.</param>
    /// <exception cref="InvalidOperationException">Two filters have the same ID, or a filter's value type isn't a
    /// <see cref="FilterValue"/>.</exception>
    public FilterRegistry(IEnumerable<IFilterDefinition> filters)
    {
        ArgumentNullException.ThrowIfNull(filters);

        byId = new Dictionary<string, IFilterDefinition>(StringComparer.Ordinal);
        foreach (var filter in filters.Distinct())
        {
            if (!typeof(FilterValue).IsAssignableFrom(filter.ValueType) || filter.ValueType.IsAbstract)
            {
                throw new InvalidOperationException($"Filter {filter.Id} has the value type {filter.ValueType.Name}, which isn't a FilterValue.");
            }

            if (!byId.TryAdd(filter.Id, filter))
            {
                throw new InvalidOperationException($"Two filters have the ID {filter.Id}.");
            }
        }

        builtIn = [.. byId.Values.OrderBy(filter => filter.Order).ThenBy(filter => filter.Id, StringComparer.Ordinal)];
        current = new Filters([], builtIn);
    }

    /// <summary>
    /// Raised, on any thread, when <see cref="CustomFields"/> changes.
    /// </summary>
    public event EventHandler? CustomFieldsChanged;

    /// <summary>
    /// Gets every filter, in panel order, available or not.
    /// </summary>
    public IReadOnlyList<IFilterDefinition> All => current.All;

    /// <summary>
    /// Gets the filters of the open library's custom fields, in the order of the fields.
    /// </summary>
    public IReadOnlyList<ICustomFieldFilter> CustomFields => current.CustomFields;

    /// <summary>
    /// Gets the filters available now, in panel order: the ones the filter panel shows.
    /// </summary>
    public IReadOnlyList<IFilterDefinition> Available => [.. All.Where(filter => filter.IsAvailable)];

    /// <summary>
    /// Finds a filter.
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <returns>The filter, or <see langword="null"/> if none has that ID.</returns>
    public IFilterDefinition? Find(string id) =>
        byId.GetValueOrDefault(id) ?? current.CustomFields.FirstOrDefault(filter => string.Equals(filter.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Takes the filters of custom fields that no longer exist out of a state, and deleted choices out of the others.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <returns>What is left, the same state when nothing is gone.</returns>
    public FilterState Prune(FilterState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var result = state;
        foreach (var (id, value) in state.Values)
        {
            if (CustomFieldFilterId.IsCustomField(id))
            {
                result = result.Set(id, (Find(id) as ICustomFieldFilter)?.Prune(value));
            }
        }

        return result.Equals(state) ? state : result;
    }

    /// <summary>
    /// Replaces the filters of custom fields. The caller raises <see cref="CustomFieldsChanged"/> after it, outside its lock.
    /// </summary>
    /// <param name="filters">The filters, in the order of the fields.</param>
    /// <returns>Whether there were or are any.</returns>
    internal bool ReplaceCustomFields(IReadOnlyList<ICustomFieldFilter> filters)
    {
        if (filters.Count == 0 && current.CustomFields.Count == 0)
        {
            return false;
        }

        current = new Filters(filters, [.. builtIn, .. filters]);
        return true;
    }

    /// <summary>
    /// Raises <see cref="CustomFieldsChanged"/>.
    /// </summary>
    internal void RaiseCustomFieldsChanged() => CustomFieldsChanged?.Invoke(this, EventArgs.Empty);

    private sealed record Filters(IReadOnlyList<ICustomFieldFilter> CustomFields, IReadOnlyList<IFilterDefinition> All);
}

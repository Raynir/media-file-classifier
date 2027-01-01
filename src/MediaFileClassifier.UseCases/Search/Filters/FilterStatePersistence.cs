using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Search.Filters;

/// <summary>
/// Keeps the filters in force across restarts (E10-S02-T03): writes them to the open library's settings whenever they
/// change, and puts them back when a library opens if <see cref="FilterSettings.RestoreOnStart"/> is on.
/// </summary>
public sealed class FilterStatePersistence
{
    private readonly SearchResultSource source;
    private readonly ISettingsStore store;
    private readonly FilterStateSerializer serializer;
    private readonly ILogger<FilterStatePersistence> logger;
    private readonly CustomFieldFilters? customFields;
    private object? library;
    private int restores;
    private bool hadFilters;
    private volatile bool isCleared;
    private volatile bool isReady;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterStatePersistence"/> class.
    /// </summary>
    /// <param name="source">The search results the filters apply to.</param>
    /// <param name="store">The settings.</param>
    /// <param name="serializer">Turns the filters to and from JSON.</param>
    /// <param name="logger">Logs filters that couldn't be saved.</param>
    /// <param name="customFields">The filters of custom fields, which it loads when a library opens, or
    /// <see langword="null"/> for none.</param>
    public FilterStatePersistence(
        SearchResultSource source,
        ISettingsStore store,
        FilterStateSerializer serializer,
        ILogger<FilterStatePersistence> logger,
        CustomFieldFilters? customFields = null)
    {
        this.customFields = customFields;
        this.source = source;
        this.store = store;
        this.serializer = serializer;
        this.logger = logger;
        store.AvailabilityChanged += (_, _) => Restore();
        source.Changed += (_, _) => OnChanged();
        Restore();
    }

    /// <summary>
    /// Gets a task that completes when the filters of custom fields are back too, which takes reading the fields.
    /// </summary>
    internal Task Restored { get; private set; } = Task.CompletedTask;

    private void Restore()
    {
        // Nothing is saved until the library that is open has had its turn: until then the filters still belong to the
        // previous library, and writing them would put them in this one.
        isReady = false;
        var restore = Interlocked.Increment(ref restores);
        var loading = customFields?.EnsureLoadedAsync() ?? Task.CompletedTask;
        library = customFields?.Library;
        if (!store.IsAvailable(SettingScope.Library))
        {
            return;
        }

        // A library that opens gets its own filters, or none: the previous library's don't mean anything in it.
        var stored = store.Get(FilterSettings.RestoreOnStart) ? store.Get(FilterSettings.LastFilters) : null;
        var isLoaded = loading.IsCompleted && customFields?.IsLoaded != false;
        source.RestoreFilters(serializer.Deserialize(stored, out var isFieldGone));
        hadFilters = !source.Filters.IsEmpty;
        isCleared = false;
        if (!isFieldGone || isLoaded)
        {
            isReady = true;
            return;
        }

        // The stored filters stay until the fields are read, or a change meanwhile would drop those of custom fields.
        Restored = RestoreCustomFieldsAsync(stored, loading, restore);
    }

    private async Task RestoreCustomFieldsAsync(string? stored, Task loading, int restore)
    {
        await loading.ConfigureAwait(false);
        if (restore != Volatile.Read(ref restores))
        {
            return;
        }

        if (customFields?.IsLoaded == false)
        {
            // The fields couldn't be read. Nothing is saved from now on, so the stored filters are there the next time.
            return;
        }

        // On top of what the user set in between, unless they cleared the filters.
        var filters = source.Filters;
        foreach (var (id, value) in (isCleared ? FilterState.Empty : serializer.Deserialize(stored)).Values.Where(filter => CustomFieldFilterId.IsCustomField(filter.Key)))
        {
            filters = filters.Get(id) is null ? filters.Set(id, value) : filters;
        }

        isReady = true;
        source.RestoreFilters(filters);
        Save();
    }

    private void OnChanged()
    {
        if (!isReady)
        {
            var hasFilters = !source.Filters.IsEmpty;
            isCleared |= hadFilters && !hasFilters;
            hadFilters = hasFilters;
        }

        Save();
    }

    private void Save()
    {
        if (!isReady || !store.IsAvailable(SettingScope.Library))
        {
            return;
        }

        // Another library is open already and its fields replaced these: that isn't a change to keep.
        if (customFields is not null && !ReferenceEquals(customFields.Library, library))
        {
            return;
        }

        try
        {
            // No filters are stored as the default, so a library without any isn't written to.
            var filters = source.Filters;
            store.SetValue(FilterSettings.LastFilters, filters.IsEmpty ? string.Empty : FilterStateSerializer.Serialize(filters));
        }
        catch (InvalidOperationException) when (!store.IsAvailable(SettingScope.Library))
        {
            // The library closed meanwhile; there is nothing to save to.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // The save runs inside whatever changed the results, such as an import adding items: losing the last
            // filters mustn't fail that too.
            logger.LogError(ex, "Couldn't save the filters");
        }
    }
}

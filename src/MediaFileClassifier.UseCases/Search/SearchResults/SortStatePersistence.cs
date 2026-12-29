using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Search.SearchResults;

/// <summary>
/// Keeps the search and browse orders across restarts (E10-S04-T02): puts them back when it is created and when a library
/// opens, and writes them whenever the user changes one. An order by a custom field is kept in its library, any other one
/// for every library (E07-S06). A stored value that can't be read gives the default. It also tells the results which
/// custom fields the open library can be sorted by.
/// </summary>
public sealed partial class SortStatePersistence
{
    private readonly SearchResultSource source;
    private readonly ISettingsStore store;
    private readonly ILibrarySession? session;
    private readonly ILogger<SortStatePersistence>? logger;
    private int reads;
    private bool isReady;
    private IOpenLibrary? restoredFor;

    /// <summary>
    /// Initializes a new instance of the <see cref="SortStatePersistence"/> class.
    /// </summary>
    /// <param name="source">The results the orders apply to.</param>
    /// <param name="store">The settings.</param>
    /// <param name="session">The open library, whose custom fields can be sorted by.</param>
    /// <param name="logger">Logger.</param>
    public SortStatePersistence(SearchResultSource source, ISettingsStore store, ILibrarySession? session = null, ILogger<SortStatePersistence>? logger = null)
    {
        this.source = source;
        this.store = store;
        this.session = session;
        this.logger = logger;
        store.AvailabilityChanged += (_, _) => Restore();
        source.Changed += (_, _) => Save();
        Restore();
    }

    /// <summary>
    /// Reads the custom fields of the open library that can be sorted by. A failure is logged and leaves the fields as
    /// they are.
    /// </summary>
    /// <returns>A task that completes when the results know them.</returns>
    public async Task LoadFieldsAsync()
    {
        var read = Interlocked.Increment(ref reads);
        try
        {
            IReadOnlyList<SortField> fields = [];
            if (session?.Current is { } library)
            {
                fields =
                [
                    .. (await library.CustomFields.GetAllAsync().ConfigureAwait(false))
                        .Where(definition => definition.Field.Type != CustomFieldType.Text)
                        .Select(definition => new SortField(definition.Field.Id, definition.Field.Name, definition.Field.Type, [.. definition.Choices.Select(choice => choice.Id)])),
                ];
            }

            // A later read, e.g. of the library opened since, has the last word.
            if (read == Volatile.Read(ref reads))
            {
                source.SetSortFields(fields);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (logger is not null)
            {
                LogFieldsUnread(logger, exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't read the custom fields to sort by")]
    private static partial void LogFieldsUnread(ILogger logger, Exception exception);

    private void Restore()
    {
        // Until the library that is open has had its turn, the orders still belong to the previous one: nothing is saved.
        isReady = false;
        restoredFor = session?.Current;
        Interlocked.Increment(ref reads);
        source.SetSortFields(null);
        var hasLibrary = store.IsAvailable(SettingScope.Library);
        source.SetSorts(
            Read(SortSettings.SearchSort, SortSettings.SearchFieldSort, hasLibrary) ?? SortChoice.SearchDefault,
            Read(SortSettings.BrowseSort, SortSettings.BrowseFieldSort, hasLibrary) is { Mode: not (SortMode.Relevance or SortMode.Manual) } browse ? browse : SortChoice.BrowseDefault);
        isReady = true;
        _ = LoadFieldsAsync();
    }

    private SortChoice? Read(TextSetting setting, TextSetting fieldSetting, bool hasLibrary)
    {
        if (hasLibrary && SortChoice.TryParse(store.Get(fieldSetting), out var byField) && byField.Mode == SortMode.CustomField)
        {
            return byField;
        }

        return SortChoice.TryParse(store.Get(setting), out var choice) && choice.Mode != SortMode.CustomField ? choice : null;
    }

    private void Save()
    {
        // Another handler of the same event, e.g. the one that restores the filters, can change the results before Restore
        // ran for a library that just opened. Saving then would write the previous library's orders into it.
        if (!isReady || !ReferenceEquals(restoredFor, session?.Current))
        {
            return;
        }

        try
        {
            // The store ignores a value that didn't change, so the many other changes of the source write nothing.
            Save(source.SearchSort, SortSettings.SearchSort, SortSettings.SearchFieldSort);
            Save(source.BrowseSort, SortSettings.BrowseSort, SortSettings.BrowseFieldSort);
        }
        catch (InvalidOperationException) when (!store.IsAvailable(SettingScope.Library))
        {
            // The library closed meanwhile; there is nothing to save to.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The store logged it; the order still applies until the app closes.
        }
    }

    private void Save(SortChoice sort, TextSetting setting, TextSetting fieldSetting)
    {
        var isByField = sort.Mode == SortMode.CustomField;
        if (!isByField)
        {
            store.SetValue(setting, sort.ToString());
        }

        if (store.IsAvailable(SettingScope.Library))
        {
            store.SetValue(fieldSetting, isByField ? sort.ToString() : string.Empty);
        }
    }
}

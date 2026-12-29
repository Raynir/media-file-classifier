using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.CustomFields;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Search.Filters;

/// <summary>
/// Keeps the <see cref="FilterRegistry"/> filled with a filter for each custom field of the open library (E07-S06).
/// Whoever reads stored filters waits for <see cref="EnsureLoadedAsync"/> first, since a filter that isn't registered
/// can't be read.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="registry">The registered filters.</param>
/// <param name="factory">Makes a field's filter.</param>
/// <param name="logger">Logs fields that couldn't be read.</param>
public sealed partial class CustomFieldFilters(ILibrarySession session, FilterRegistry registry, ICustomFieldFilterFactory factory, ILogger<CustomFieldFilters> logger)
{
    private readonly Lock syncRoot = new();
    private IOpenLibrary? library;
    private Task? load;
    private int reads;

    /// <summary>
    /// Gets the library the filters belong to.
    /// </summary>
    internal IOpenLibrary? Library
    {
        get
        {
            lock (syncRoot)
            {
                return library;
            }
        }
    }

    /// <summary>
    /// Waits until the filters are those of the open library, and reads its fields if nobody has yet. A failure is logged
    /// and leaves the library without these filters.
    /// </summary>
    /// <returns>A task that completes when they're registered.</returns>
    public Task EnsureLoadedAsync() => LoadAsync(again: false);

    /// <summary>
    /// Reads the fields of the open library again. The filters stay as they are until then.
    /// </summary>
    /// <returns>A task that completes when they're registered.</returns>
    public Task ReloadAsync() => LoadAsync(again: true);

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't read the custom fields to filter by")]
    private partial void LogUnread(Exception exception);

    private Task LoadAsync(bool again)
    {
        Task result;
        bool isCleared;
        lock (syncRoot)
        {
            var current = session.Current;
            var isOther = !ReferenceEquals(current, library);
            if (!again && !isOther && load is not null)
            {
                return load;
            }

            library = current;
            isCleared = isOther && registry.ReplaceCustomFields([]);
            var read = ++reads;

            // On another thread: SQLite blocks, and the caller may be the UI.
            result = load = current is null ? Task.CompletedTask : Task.Run(() => ReadAsync(current, read));
        }

        if (isCleared)
        {
            registry.RaiseCustomFieldsChanged();
        }

        return result;
    }

    private async Task ReadAsync(IOpenLibrary from, int read)
    {
        try
        {
            var fields = await from.CustomFields.GetAllAsync().ConfigureAwait(false);
            var filters = fields.Select(factory.Create).ToList();
            bool isChanged;
            lock (syncRoot)
            {
                // A later read, e.g. of the library opened since, has the last word.
                isChanged = read == reads && registry.ReplaceCustomFields(filters);
            }

            if (isChanged)
            {
                registry.RaiseCustomFieldsChanged();
            }
        }
#pragma warning disable CA1031 // The other filters and the search must still work.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            // The library may have closed meanwhile, which is no error.
            if (ReferenceEquals(session.Current, from))
            {
                LogUnread(exception);
            }

            lock (syncRoot)
            {
                // The next one who needs them tries again.
                if (read == reads)
                {
                    load = null;
                }
            }
        }
    }
}

/// <summary>
/// Reads the filters of custom fields again when the fields change.
/// </summary>
/// <param name="filters">The filters.</param>
public sealed class CustomFieldFiltersHandler(CustomFieldFilters filters) : INotificationHandler<CustomFieldsChanged>
{
    /// <inheritdoc />
    public Task Handle(CustomFieldsChanged notification, CancellationToken cancellationToken) => filters.ReloadAsync();
}

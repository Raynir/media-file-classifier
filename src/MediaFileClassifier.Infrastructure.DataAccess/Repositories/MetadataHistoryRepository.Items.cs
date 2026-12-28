using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// The history of one item (MFC-530).
/// </summary>
internal sealed partial class MetadataHistoryRepository
{
    /// <inheritdoc />
    public Task<ItemHistoryPage> GetItemHistoryAsync(Id<MediaItem> itemId, long? before, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        return connections.ReadAsync(
            async (db, token) =>
            {
                await using var snapshot = await db.BeginSnapshotAsync(token).ConfigureAwait(false);
                var end = before ?? long.MaxValue;
                var page = await db.MetadataLogChanges.Where(change => change.ItemId == itemId)
                    .Join(db.MetadataLogOperations, change => change.OperationRowId, operation => operation.Id, (change, _) => change)
                    .GroupBy(change => change.OperationRowId)
                    .Select(group => new { Row = group.Key, First = group.Min(change => change.Id), Last = group.Max(change => change.Id) })
                    .Where(group => group.Last < end)
                    .OrderByDescending(group => group.Last)
                    .Take(limit + 1)
                    .ToListAsync(token).ConfigureAwait(false);
                var next = page.Count > limit ? page[limit - 1].Last : (long?)null;
                page = [.. page.Take(limit)];
                if (page.Count == 0)
                {
                    return new ItemHistoryPage([], null);
                }

                // Later changes tell what an earlier one left, so all since the oldest one of the page are needed.
                var first = page.Min(entry => entry.First);
                var changes = await db.MetadataLogChanges.AsNoTracking().Where(change => change.ItemId == itemId && change.Id >= first)
                    .OrderBy(change => change.Id).ToListAsync(token).ConfigureAwait(false);
                var byOperation = changes.ToLookup(change => change.OperationRowId);
                var byKey = changes.ToLookup(change => change.Key);
                var rows = page.ConvertAll(entry => entry.Row);
                var operations = await db.MetadataLogOperations.AsNoTracking().Where(operation => rows.Contains(operation.Id))
                    .ToDictionaryAsync(operation => operation.Id, token).ConfigureAwait(false);
                var models = await ReadModelNamesAsync(db, operations.Values, token).ConfigureAwait(false);
                var current = MetadataSnapshot.Of((await ItemMetadataRepository.LoadManyAsync(db, [itemId], token).ConfigureAwait(false))[itemId]);
                var custom = await CustomNames.LoadAsync(db, changes.Select(change => change.Key), token).ConfigureAwait(false);

                return new ItemHistoryPage([.. page.Select(entry => Describe(operations[entry.Row], [.. byOperation[entry.Row]]))], next);

                ItemHistoryEntry Describe(MetadataLogOperation operation, IReadOnlyList<MetadataLogChange> own) => new(
                    operation,
                    own[^1].ChangedAt,
                    operation.Detail?.ModelId is { } model ? models.GetValueOrDefault(model) : null,
                    own.Any(change => change.Key == MetadataKey.FirstValues),
                    [.. own.Where(change => change.Key != MetadataKey.FirstValues).GroupBy(change => change.Key).Select(DescribeValue).OrderBy(Rank)]);

                ItemHistoryValue DescribeValue(IGrouping<MetadataKey, MetadataLogChange> group)
                {
                    var (old, last) = (group.First().Before, group.Last());

                    // A gap in the history, which a wrong clock can leave, shows in the fingerprint.
                    var after = byKey[group.Key].FirstOrDefault(change => change.Id > last.Id)?.Before ?? current[group.Key];
                    var known = after.Fingerprint == last.NewFingerprint ? after : null;
                    return new ItemHistoryValue(
                        group.Key, old, known, FindRestoreState(group.Key, old, current[group.Key], custom), custom.Describe(group.Key, old, known));
                }
            },
            cancellationToken);
    }

    private static int Rank(ItemHistoryValue value) => value.Key switch
    {
        { Field: { } field } => (int)field,
        { Tag: not null } => 1000,
        _ => 1001,
    };

    private static HistoryRestoreState FindRestoreState(MetadataKey key, MetadataState old, MetadataState current, CustomNames custom)
    {
        if (key.Field is null && key.Tag is null && key.CustomField is null)
        {
            return HistoryRestoreState.Unknown;
        }

        return IsSameValue(old, current) ? HistoryRestoreState.Current
            : key.CustomField is { } field ? custom.Check(new Id<CustomField>(field), old)
            : HistoryRestoreState.Available;
    }

    // Whether the user sees the same; the source may differ. A rejected tag isn't a tag the item has.
    private static bool IsSameValue(MetadataState first, MetadataState second) =>
        first.Value == second.Value && (first.Source == MetadataChangeSource.Rejected) == (second.Source == MetadataChangeSource.Rejected);

    private static async Task<Dictionary<string, string>> ReadModelNamesAsync(
        LibraryDbContext db,
        IEnumerable<MetadataLogOperation> operations,
        CancellationToken cancellationToken)
    {
        var ids = operations.Select(operation => operation.Detail?.ModelId).OfType<string>().Distinct()
            .Where(id => Guid.TryParse(id, out _)).Select(Id<ModelRegistration>.Parse).ToList();
        return ids.Count == 0
            ? []
            : (await db.Models.AsNoTracking().Where(model => ids.Contains(model.Id)).Select(model => new { model.Id, model.ModelName })
                .ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(model => model.Id.ToString(), model => model.ModelName);
    }

    /// <summary>
    /// The definitions of custom fields the history names, also deleted ones.
    /// </summary>
    private sealed class CustomNames
    {
        private readonly Dictionary<Id<CustomField>, CustomField> fields;
        private readonly Dictionary<Id<CustomFieldChoice>, CustomFieldChoice> choices;

        private CustomNames(Dictionary<Id<CustomField>, CustomField> fields, Dictionary<Id<CustomFieldChoice>, CustomFieldChoice> choices)
        {
            this.fields = fields;
            this.choices = choices;
        }

        public static async Task<CustomNames> LoadAsync(LibraryDbContext db, IEnumerable<MetadataKey> keys, CancellationToken cancellationToken)
        {
            var ids = keys.Select(key => key.CustomField).OfType<Guid>().Distinct().Select(id => new Id<CustomField>(id)).ToList();
            return ids.Count == 0
                ? new CustomNames([], [])
                : new CustomNames(
                    await db.CustomFields.AsNoTracking().Where(field => ids.Contains(field.Id)).ToDictionaryAsync(field => field.Id, cancellationToken).ConfigureAwait(false),
                    await db.CustomFieldChoices.AsNoTracking().Where(choice => ids.Contains(choice.FieldId))
                        .ToDictionaryAsync(choice => choice.Id, cancellationToken).ConfigureAwait(false));
        }

        public HistoryRestoreState Check(Id<CustomField> id, MetadataState old)
        {
            if (fields.GetValueOrDefault(id) is not { DeletedAt: null } field)
            {
                return HistoryRestoreState.CustomFieldDeleted;
            }

            if (old.Value is null)
            {
                return HistoryRestoreState.Available;
            }

            if (CustomFieldValue.FromLogValue(old.Value) is not { } value)
            {
                return HistoryRestoreState.Unknown;
            }

            return value.Type != field.Type ? HistoryRestoreState.CustomFieldTypeChanged
                : value.ChoiceId is { } choice && !(choices.GetValueOrDefault(choice) is { DeletedAt: null } known && known.FieldId == id) ? HistoryRestoreState.ChoiceDeleted
                : HistoryRestoreState.Available;
        }

        public HistoryCustomField? Describe(MetadataKey key, MetadataState before, MetadataState? after)
        {
            if (key.CustomField is not { } guid)
            {
                return null;
            }

            var id = new Id<CustomField>(guid);
            var field = fields.GetValueOrDefault(id);
            return new HistoryCustomField(id, field?.Name, field?.Unit, field is not { DeletedAt: null }, WithName(before), WithName(after));
        }

        private CustomFieldValue? WithName(MetadataState? state) =>
            CustomFieldValue.FromLogValue(state?.Value) is not { } value ? null
            : value.ChoiceId is { } choice ? CustomFieldValue.FromChoice(choice, choices.GetValueOrDefault(choice)?.Name)
            : value;
    }
}

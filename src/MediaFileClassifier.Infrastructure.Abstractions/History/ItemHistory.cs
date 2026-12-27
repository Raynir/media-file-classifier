using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Infrastructure.Abstractions.History;

/// <summary>
/// A page of an item's edit history (E07-S07), newest first.
/// </summary>
/// <param name="Entries">The entries.</param>
/// <param name="Next">Where the next page starts, or <see langword="null"/> after the last one.</param>
public sealed record ItemHistoryPage(IReadOnlyList<ItemHistoryEntry> Entries, long? Next);

/// <summary>
/// What one operation changed on one item.
/// </summary>
/// <param name="Operation">The operation, with its kind, item count and the names its title needs.</param>
/// <param name="ChangedAt">When it last changed this item.</param>
/// <param name="ModelName">The model of an analysis, or <see langword="null"/> if it's not in the library any more.</param>
/// <param name="IsFirstValues">Whether it gave the item its first values, which are not kept one by one (D1165, D1209).</param>
/// <param name="Values">The changed values: fields, then tags, then custom fields.</param>
public sealed record ItemHistoryEntry(
    MetadataLogOperation Operation,
    DateTimeOffset ChangedAt,
    string? ModelName,
    bool IsFirstValues,
    IReadOnlyList<ItemHistoryValue> Values)
{
    /// <summary>
    /// Gets a value indicating whether at least one value can be restored.
    /// </summary>
    public bool CanRestore => Values.Any(value => value.Restore == HistoryRestoreState.Available);
}

/// <summary>
/// One changed value of an entry.
/// </summary>
/// <param name="Key">The field, tag or custom field.</param>
/// <param name="Before">What the item showed before.</param>
/// <param name="After">What the change left, or <see langword="null"/> if the history no longer tells.</param>
/// <param name="Restore">Whether <paramref name="Before"/> can be put back.</param>
/// <param name="Custom">The names of a custom field and its values, or <see langword="null"/> for another key.</param>
public sealed record ItemHistoryValue(
    MetadataKey Key,
    MetadataState Before,
    MetadataState? After,
    HistoryRestoreState Restore,
    HistoryCustomField? Custom);

/// <summary>
/// A custom field in the history, also a deleted one.
/// </summary>
/// <param name="Id">The field.</param>
/// <param name="Name">Its name now or when it was deleted; <see langword="null"/> if its definition is gone.</param>
/// <param name="Unit">The unit of a number.</param>
/// <param name="IsDeleted">Whether the field was deleted.</param>
/// <param name="Before">The value before, with the name of its choice, also of a deleted one.</param>
/// <param name="After">The value after.</param>
public sealed record HistoryCustomField(
    Id<CustomField> Id,
    string? Name,
    string? Unit,
    bool IsDeleted,
    CustomFieldValue? Before,
    CustomFieldValue? After);

/// <summary>
/// Whether an earlier value can be put back, and if not, why.
/// </summary>
public enum HistoryRestoreState
{
    /// <summary>It can be restored.</summary>
    Available,

    /// <summary>The item shows this value now.</summary>
    Current,

    /// <summary>The custom field was deleted.</summary>
    CustomFieldDeleted,

    /// <summary>The custom field has another type now.</summary>
    CustomFieldTypeChanged,

    /// <summary>The choice was deleted.</summary>
    ChoiceDeleted,

    /// <summary>A newer version of the app wrote this change.</summary>
    Unknown,
}

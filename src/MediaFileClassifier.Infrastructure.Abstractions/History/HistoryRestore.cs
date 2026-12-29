using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Infrastructure.Abstractions.History;

/// <summary>
/// Which values of a history entry a restore puts back (D1168).
/// </summary>
public sealed record HistoryRestoreTarget
{
    private readonly bool tags;

    private HistoryRestoreTarget(MetadataKey? key, bool tags) => (Key, this.tags) = (key, tags);

    /// <summary>
    /// Gets the whole change.
    /// </summary>
    public static HistoryRestoreTarget All { get; } = new(null, false);

    /// <summary>
    /// Gets the tags the change touched. They are one row in the history.
    /// </summary>
    public static HistoryRestoreTarget Tags { get; } = new(null, true);

    /// <summary>
    /// Gets the field, or <see langword="null"/> for tags and a whole change.
    /// </summary>
    public MetadataKey? Key { get; }

    /// <summary>
    /// Creates the target of one field or custom field.
    /// </summary>
    /// <param name="key">The key of the value.</param>
    /// <returns>The target.</returns>
    public static HistoryRestoreTarget Of(MetadataKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return key.Tag is null ? new HistoryRestoreTarget(key, false) : throw new ArgumentException("The tags of a change are restored together.", nameof(key));
    }

    /// <summary>
    /// Tells whether a value belongs to the target.
    /// </summary>
    /// <param name="key">The value's key.</param>
    /// <returns><see langword="true"/> if it does.</returns>
    public bool Includes(MetadataKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return tags ? key.Tag is not null : Key is null || Key == key;
    }
}

/// <summary>
/// What a restore would do to an item now.
/// </summary>
/// <param name="ChangedAt">When the change was made whose earlier values come back.</param>
/// <param name="Values">The values that would change.</param>
/// <param name="Unavailable">The number of values that can't be restored, for example of a deleted custom field.</param>
public sealed record HistoryRestorePreview(DateTimeOffset ChangedAt, IReadOnlyList<HistoryRestoreValue> Values, int Unavailable)
{
    /// <summary>
    /// Gets the number of values that were changed again after the change, and go back too.
    /// </summary>
    public int ChangedSince => Values.Count(value => value.ChangedSince);
}

/// <summary>
/// One value of a restore.
/// </summary>
/// <param name="Key">The field, tag or custom field.</param>
/// <param name="Now">What the item shows now.</param>
/// <param name="After">What it shows after the restore. With the source AI or Technical it follows the AI or the file again (D1169).</param>
/// <param name="ChangedSince">Whether the value was changed again after the change.</param>
/// <param name="Custom">The names of a custom field, with the values now and after the restore.</param>
public sealed record HistoryRestoreValue(MetadataKey Key, MetadataState Now, MetadataState After, bool ChangedSince, HistoryCustomField? Custom);

/// <summary>
/// A restore that was written.
/// </summary>
/// <param name="OperationId">Its entry in the history, which undoes it.</param>
/// <param name="Keys">The values that changed.</param>
/// <param name="Unavailable">The number of values that couldn't be restored.</param>
public sealed record HistoryRestoreResult(Id<MetadataOperation> OperationId, IReadOnlyList<MetadataKey> Keys, int Unavailable)
{
    /// <summary>
    /// Gets the picture the item is hidden behind by now, or <see langword="null"/> if it's shown. A hidden item isn't
    /// restored, as the user wouldn't see the values: nothing was written, and the view that asked is out of date.
    /// </summary>
    public Id<MediaItem>? HiddenBehind { get; init; }
}

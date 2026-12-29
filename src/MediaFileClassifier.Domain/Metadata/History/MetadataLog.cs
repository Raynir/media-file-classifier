using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Metadata.History;

/// <summary>
/// A logged operation (E07-S07). It's written with its first change and grows with each write.
/// </summary>
public sealed class MetadataLogOperation
{
    /// <summary>
    /// Gets the row key, which the changes refer to.
    /// </summary>
    public long Id { get; init; }

    /// <summary>
    /// Gets the operation's ID.
    /// </summary>
    public Id<MetadataOperation> OperationId { get; init; }

    /// <summary>
    /// Gets what the operation is.
    /// </summary>
    public MetadataOperationKind Kind { get; init; }

    /// <summary>
    /// Gets the time of its first change.
    /// </summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>
    /// Gets the time of its last change. Pruning goes by it, so an operation is never cut in half.
    /// </summary>
    public DateTimeOffset LastChangedAt { get; init; }

    /// <summary>
    /// Gets the number of items it changed. Removing an item later doesn't lower it.
    /// </summary>
    public int ItemCount { get; init; }

    /// <summary>
    /// Gets the job that ran it, if any. The job may be gone.
    /// </summary>
    public Id<ProcessingJob>? JobId { get; init; }

    /// <summary>
    /// Gets the names its title needs.
    /// </summary>
    public MetadataOperationDetail? Detail { get; init; }

    /// <summary>
    /// Gets the operation it undoes, which may have been pruned.
    /// </summary>
    public Id<MetadataOperation>? Undoes { get; init; }

    /// <summary>
    /// Gets a value indicating whether its changes hold every stored row of the tags.
    /// </summary>
    public bool KeepsTagLayers { get; init; }

    /// <summary>
    /// Gets the time an undo of it finished; <see langword="null"/> also after an undo that was stopped.
    /// </summary>
    public DateTimeOffset? UndoneAt { get; init; }

    /// <summary>
    /// Gets a value indicating whether it was pruned and only waits for its rows to be deleted. Queries leave it out.
    /// </summary>
    public bool IsPruned { get; init; }
}

/// <summary>
/// One logged change of one item: a field or tag and what it was before.
/// </summary>
public sealed class MetadataLogChange
{
    /// <summary>
    /// Gets the row key. Later changes have higher keys.
    /// </summary>
    public long Id { get; init; }

    /// <summary>
    /// Gets the row key of the operation.
    /// </summary>
    public long OperationRowId { get; init; }

    /// <summary>
    /// Gets the item.
    /// </summary>
    public Id<MediaItem> ItemId { get; init; }

    /// <summary>
    /// Gets the field or tag.
    /// </summary>
    public required MetadataKey Key { get; init; }

    /// <summary>
    /// Gets the time of the change.
    /// </summary>
    public DateTimeOffset ChangedAt { get; init; }

    /// <summary>
    /// Gets where the old value came from.
    /// </summary>
    public MetadataChangeSource OldSource { get; init; }

    /// <summary>
    /// Gets the old value, or the old spelling of a tag; <see langword="null"/> when there was none.
    /// </summary>
    public FieldValue? OldValue { get; init; }

    /// <summary>
    /// Gets the <see cref="MetadataState.Fingerprint"/> of the new state. The new value itself is the old value of the
    /// next change of the same key, or what the item shows now.
    /// </summary>
    public long NewFingerprint { get; init; }

    /// <summary>
    /// Gets everything stored about the tag before, when the operation keeps it and there was something.
    /// </summary>
    public TagLayers? TagLayers { get; init; }

    /// <summary>
    /// Gets the state before the change.
    /// </summary>
    public MetadataState Before => new(OldSource, OldValue);
}

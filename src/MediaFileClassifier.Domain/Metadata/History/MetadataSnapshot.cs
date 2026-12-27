namespace MediaFileClassifier.Domain.Metadata.History;

/// <summary>
/// What an item showed at one moment: the effective value of every field, its tags and its rejected tags, each with
/// its source. Two snapshots around a write give the changes to log.
/// </summary>
public sealed class MetadataSnapshot
{
    private readonly Dictionary<MetadataKey, MetadataState> states = [];
    private readonly Dictionary<MetadataKey, TagLayers>? layers;

    private MetadataSnapshot(ItemMetadata metadata, bool keepTagLayers)
    {
        HasRuns = metadata.Runs.Any(run => !run.IsStaged);
        foreach (var value in metadata.GetEffectiveValues())
        {
            states[MetadataKey.Of(value.Field)] = new MetadataState(SourceOf(value.Source, value.Origin), value.Value);
        }

        foreach (var tag in metadata.GetEffectiveTags())
        {
            states[MetadataKey.Of(tag.Tag)] = new MetadataState(
                SourceOf(tag.Source, tag.Origin),
                FieldValue.FromText(tag.Tag.Value).WithOtherForm(tag.IsOtherFormDerived ? null : tag.OtherForm));
        }

        foreach (var rejection in metadata.Rejections)
        {
            states.TryAdd(MetadataKey.Of(rejection.Tag), new MetadataState(MetadataChangeSource.Rejected, FieldValue.FromText(rejection.Tag.Value)));
        }

        foreach (var custom in metadata.CustomValues)
        {
            states[MetadataKey.OfCustomField(custom.FieldId.Value)] = new MetadataState(MetadataChangeSource.Edited, custom.Value.ToLogValue());
        }

        layers = keepTagLayers ? metadata.CaptureTagLayers() : null;
    }

    /// <summary>
    /// Gets a value indicating whether the item had AI runs, without those staged for review, which show nothing yet.
    /// </summary>
    public bool HasRuns { get; }

    /// <summary>
    /// Gets a value indicating whether the item showed nothing at all.
    /// </summary>
    public bool IsEmpty => states.Count == 0;

    /// <summary>
    /// Gets the state of a field or tag.
    /// </summary>
    /// <param name="key">The key.</param>
    public MetadataState this[MetadataKey key] => states.GetValueOrDefault(key, MetadataState.None);

    /// <summary>
    /// Takes the snapshot, which later changes of the metadata don't affect.
    /// </summary>
    /// <param name="metadata">The metadata.</param>
    /// <param name="keepTagLayers">Whether to keep the rows of every tag too, for an operation that rewrites tags of all layers.</param>
    /// <returns>The snapshot.</returns>
    public static MetadataSnapshot Of(ItemMetadata metadata, bool keepTagLayers = false)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        return new MetadataSnapshot(metadata, keepTagLayers);
    }

    /// <summary>
    /// Finds what differs in a later snapshot of the same item. With tag layers, a tag whose rows changed counts too,
    /// even if the item shows the same as before.
    /// </summary>
    /// <param name="after">The later snapshot.</param>
    /// <returns>The changes, fields first.</returns>
    public IReadOnlyList<MetadataChange> ChangesTo(MetadataSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(after);

        List<MetadataChange> changes = [];
        foreach (var key in AllKeys().Concat(after.AllKeys()).Distinct())
        {
            var (old, current) = (this[key], after[key]);
            var rows = layers?.GetValueOrDefault(key);
            if (old != current || (layers is not null && !SameRows(rows, after.layers?.GetValueOrDefault(key))))
            {
                changes.Add(new MetadataChange(key, old, current, rows));
            }
        }

        return changes;
    }

    private static bool SameRows(TagLayers? first, TagLayers? second) => first is null ? second is null : first.HasSameRows(second);

    private static MetadataChangeSource SourceOf(MetadataSource source, UserValueOrigin? origin) => source switch
    {
        MetadataSource.User => origin == UserValueOrigin.Accepted ? MetadataChangeSource.Accepted : MetadataChangeSource.Edited,
        MetadataSource.AI => MetadataChangeSource.AI,
        _ => MetadataChangeSource.Technical,
    };

    private IEnumerable<MetadataKey> AllKeys() => layers is null ? states.Keys : states.Keys.Concat(layers.Keys);
}

/// <summary>
/// One change of an item: what it showed for a field or tag before and after.
/// </summary>
/// <param name="Key">The field or tag.</param>
/// <param name="Before">The state before.</param>
/// <param name="After">The state after.</param>
/// <param name="TagLayers">Everything stored about the tag before, when the operation keeps it.</param>
public sealed record MetadataChange(MetadataKey Key, MetadataState Before, MetadataState After, TagLayers? TagLayers);

using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// Why an item's sidecar has to be updated (E07-S10-T03).
/// </summary>
/// <param name="Keys">The fields and tags known to have changed. One the item no longer has is taken out of the sidecar.</param>
/// <param name="ReadsHistory">Whether an earlier change may have missed the sidecar, so the item's edit history names more
/// changed fields and tags (DNEW-573).</param>
public sealed record SidecarNeed(IReadOnlySet<MetadataKey> Keys, bool ReadsHistory = false)
{
    /// <summary>
    /// Gets the need of an item whose sidecar only has to have the current values.
    /// </summary>
    public static SidecarNeed Update { get; } = new(new HashSet<MetadataKey>());

    /// <summary>
    /// Gets the need of an item whose sidecar may have missed changes.
    /// </summary>
    public static SidecarNeed Check { get; } = new(new HashSet<MetadataKey>(), true);

    /// <summary>
    /// Adds another need of the same item.
    /// </summary>
    /// <param name="other">The other need, or null for none.</param>
    /// <returns>Both.</returns>
    public SidecarNeed And(SidecarNeed? other) =>
        other is null ? this : new SidecarNeed(Keys.Union(other.Keys).ToHashSet(), ReadsHistory || other.ReadsHistory);
}

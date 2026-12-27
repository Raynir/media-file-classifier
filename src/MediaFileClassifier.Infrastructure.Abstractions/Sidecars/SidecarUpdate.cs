using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// The changes to merge into a sidecar. Everything not named here stays as it is, including keywords of other tools.
/// </summary>
public sealed record SidecarUpdate
{
    /// <summary>
    /// Gets the change to the title (<c>dc:title</c>).
    /// </summary>
    public SidecarText Title { get; init; } = SidecarText.Keep;

    /// <summary>
    /// Gets the change to the description (<c>dc:description</c>).
    /// </summary>
    public SidecarText Description { get; init; } = SidecarText.Keep;

    /// <summary>
    /// Gets the tags the item has, added to <c>dc:subject</c> where missing.
    /// </summary>
    public IReadOnlyCollection<TagName> Tags { get; init; } = [];

    /// <summary>
    /// Gets the tags the item no longer has, taken out of <c>dc:subject</c>. A tag that is also in <see cref="Tags"/>
    /// stays, in the spelling given there.
    /// </summary>
    public IReadOnlyCollection<TagName> RemovedTags { get; init; } = [];
}

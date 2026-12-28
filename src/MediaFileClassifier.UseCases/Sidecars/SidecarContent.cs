using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// Turns an item's metadata into the update of its sidecar: what the app shows, AI values included (DNEW-562).
/// </summary>
internal static class SidecarContent
{
    /// <summary>
    /// Makes the update.
    /// </summary>
    /// <param name="metadata">The metadata shown for the file.</param>
    /// <param name="changed">The fields and tags known to have changed. One that is gone now is taken out of the sidecar,
    /// and a tag that is still there gets its current spelling.</param>
    /// <returns>The update, or null if there is nothing to write or take out.</returns>
    public static SidecarUpdate? Of(ItemMetadata metadata, IReadOnlySet<MetadataKey> changed)
    {
        var tags = metadata.GetEffectiveTags().Select(tag => tag.Tag).ToList();
        var update = new SidecarUpdate
        {
            Title = Text(metadata, DescriptiveField.Title, changed),
            Description = Text(metadata, DescriptiveField.Description, changed),
            Tags = tags,

            // A key has no case, so "paris" renamed to "Paris" is named here too: the merger keeps the spelling in Tags.
            RemovedTags = [.. changed.Select(key => key.Tag).OfType<TagName>()],
        };
        return update.Title == SidecarText.Keep && update.Description == SidecarText.Keep && tags.Count == 0 && update.RemovedTags.Count == 0
            ? null
            : update;
    }

    // A field that never had a value here keeps the other tool's (D1205). An empty user value hides the AI's, so the
    // user cleared the field.
    private static SidecarText Text(ItemMetadata metadata, DescriptiveField field, IReadOnlySet<MetadataKey> changed)
    {
        var value = metadata.GetEffectiveValue(field) is { Value: { IsList: false } text } ? text.Items[0] : string.Empty;
        return !string.IsNullOrWhiteSpace(value) ? SidecarText.Set(value)
            : metadata.GetUserValue(field) is not null || changed.Contains(MetadataKey.Of(field)) ? SidecarText.Clear
            : SidecarText.Keep;
    }
}

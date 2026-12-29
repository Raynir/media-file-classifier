using System.Text.Json.Serialization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

/// <summary>
/// A temporary list of items to show, such as those whose values don't fit a custom field's new type. It is never saved.
/// </summary>
/// <param name="Ids">The items.</param>
/// <param name="Label">What the chip says.</param>
public sealed record ItemListValue(IReadOnlyList<Id<MediaItem>> Ids, string Label) : FilterValue
{
    /// <summary>
    /// The ID of the filter that takes the list.
    /// </summary>
    public const string FilterId = "itemList";

    /// <inheritdoc />
    [JsonIgnore]
    public override bool IsEmpty => Ids.Count == 0;

    /// <inheritdoc />
    public bool Equals(ItemListValue? other) => other is not null && Label == other.Label && Ids.SequenceEqual(other.Ids);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Label, Ids.Count);
}

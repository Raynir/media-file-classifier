using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.UseCases.Search.SearchResults;

/// <summary>
/// A custom field the results can be sorted by (E07-S06): any type but Text.
/// </summary>
/// <param name="Id">The field.</param>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its type.</param>
/// <param name="Choices">The choices of a Choice field, in order.</param>
public sealed record SortField(Id<CustomField> Id, string Name, CustomFieldType Type, IReadOnlyList<Id<CustomFieldChoice>> Choices)
{
    /// <summary>
    /// Tells whether the other one puts items in the same order. A new name doesn't change it.
    /// </summary>
    /// <param name="other">The field as it was read another time.</param>
    /// <returns>Whether the order is the same.</returns>
    public bool SortsLike(SortField other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Id == other.Id && Type == other.Type && Choices.SequenceEqual(other.Choices);
    }
}

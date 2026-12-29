using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Search;

/// <summary>
/// One entry of the sort dropdown (E10-S04-T02).
/// </summary>
/// <param name="Mode">The sort mode.</param>
/// <param name="Text">Its name, e.g. "Date taken", or the custom field's name.</param>
/// <param name="Field">The field of <see cref="SortMode.CustomField"/>.</param>
/// <param name="HasDivider">Whether a divider is above it: the first custom field, under the app's own orders.</param>
public sealed record SortOptionViewModel(SortMode Mode, string Text, SortField? Field = null, bool HasDivider = false)
{
    /// <summary>
    /// Tells whether results in this order have this entry chosen.
    /// </summary>
    /// <param name="sort">The order.</param>
    /// <returns>Whether it is the same mode and field, in either direction.</returns>
    public bool Matches(SortChoice sort)
    {
        ArgumentNullException.ThrowIfNull(sort);
        return Mode == sort.Mode && Field?.Id == sort.FieldId;
    }

    /// <inheritdoc />
    public override string ToString() => Text;
}

using System.Diagnostics.CodeAnalysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Search;

namespace MediaFileClassifier.UseCases.Search.SearchResults;

/// <summary>
/// An order the user picked for the results (E10-S04-T02): a sort mode and whether it runs descending. Relevance is
/// always best first, so its direction is ignored.
/// </summary>
/// <param name="Mode">The sort mode.</param>
/// <param name="Descending">Whether it runs descending: Z to A, newest, largest first.</param>
public sealed record SortChoice(SortMode Mode, bool Descending)
{
    private const string FieldPrefix = nameof(SortMode.CustomField) + ":";

    /// <summary>
    /// Gets the field to sort by, for <see cref="SortMode.CustomField"/> only.
    /// </summary>
    public Id<CustomField>? FieldId { get; init; }

    /// <summary>
    /// Gets the default while searching: relevance (E10-S04).
    /// </summary>
    public static SortChoice SearchDefault { get; } = new(SortMode.Relevance, Descending: true);

    /// <summary>
    /// Gets the default while browsing: date taken, newest first (E10-S04).
    /// </summary>
    public static SortChoice BrowseDefault { get; } = new(SortMode.Date, Descending: true);

    /// <summary>
    /// Gets the value of <see cref="SearchQuery.ReverseSort"/> for this order: the search reverses a mode's natural
    /// direction, which is A to Z for names and descending for the others.
    /// </summary>
    public bool ReverseSort => Mode switch
    {
        SortMode.Relevance or SortMode.Manual => false,
        SortMode.Name => Descending,
        _ => !Descending,
    };

    /// <summary>
    /// Makes the order a mode starts with when the user picks it: names A to Z, the others newest or largest first.
    /// </summary>
    /// <param name="mode">The mode.</param>
    /// <returns>The order.</returns>
    public static SortChoice Natural(SortMode mode) => new(mode, Descending: mode != SortMode.Name);

    /// <summary>
    /// Makes the order a custom field starts with when the user picks it: the largest, newest or best first, and choices
    /// in the order of their list (E07-S06).
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns>The order.</returns>
    public static SortChoice Natural(SortField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return new(SortMode.CustomField, Descending: field.Type != CustomFieldType.Choice) { FieldId = field.Id };
    }

    /// <summary>
    /// Gets the order of a collection that is open (D701): the user's manual order. It has no direction.
    /// </summary>
    public static SortChoice ManualOrder { get; } = new(SortMode.Manual, Descending: false);

    /// <summary>
    /// Reads a stored order, as <see cref="ToString"/> writes it.
    /// </summary>
    /// <param name="text">The stored text, e.g. <c>Name asc</c>, or <c>CustomField:{id} desc</c>.</param>
    /// <param name="choice">The order, if the text is one.</param>
    /// <returns><see langword="true"/> if the text is an order.</returns>
    public static bool TryParse(string? text, [NotNullWhen(true)] out SortChoice? choice)
    {
        choice = null;
        var parts = text?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 2 } || parts[1] is not ("asc" or "desc"))
        {
            return false;
        }

        if (parts[0].StartsWith(FieldPrefix, StringComparison.Ordinal))
        {
            if (!Guid.TryParse(parts[0].AsSpan(FieldPrefix.Length), out var field))
            {
                return false;
            }

            choice = new SortChoice(SortMode.CustomField, parts[1] == "desc") { FieldId = new Id<CustomField>(field) };
            return true;
        }

        if (!Enum.TryParse<SortMode>(parts[0], ignoreCase: false, out var mode)
            || !Enum.IsDefined(mode)
            || mode == SortMode.CustomField)
        {
            return false;
        }

        choice = new SortChoice(mode, parts[1] == "desc");
        return true;
    }

    /// <summary>
    /// Writes the order for the settings, e.g. <c>Name asc</c>.
    /// </summary>
    /// <returns>The text.</returns>
    public override string ToString() => $"{(FieldId is { } field ? FieldPrefix + field : Mode)} {(Descending ? "desc" : "asc")}";
}

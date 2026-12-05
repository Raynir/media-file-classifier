namespace MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

/// <summary>
/// The values a <see cref="FilterValueKind.MultiSelect"/> or <see cref="FilterValueKind.IncludeExclude"/> filter offers,
/// for the filter panel's check boxes or picker, and the presets of a <see cref="FilterValueKind.DateRange"/> or
/// <see cref="FilterValueKind.Resolution"/> filter. A <see cref="FilterValueKind.Folder"/> filter offers the indexed folders for
/// no prefix and a folder's or subfolder's subfolders for its value as the prefix. A filter definition implements it when it has a list to offer.
/// </summary>
public interface IFilterOptions
{
    /// <summary>
    /// Gets the values to offer.
    /// </summary>
    /// <param name="prefix">Text typed into a picker, to narrow the list, or <see langword="null"/> for every value. A fixed
    /// list (e.g. statuses or presets) ignores it and always returns every value, since the panel narrows it by the
    /// localised text it shows; dynamic lists (tags, folders) use it.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The values, in display order.</returns>
    ValueTask<IReadOnlyList<FilterOption>> GetOptionsAsync(string? prefix, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a value indicating whether each value stands for a thing that can go away, such as a collection (E11-S02-T05).
    /// The UI then drops values the list no longer offers, silently, shows one chip per value and reloads the list when
    /// the things change. Defaults to <see langword="false"/>.
    /// </summary>
    bool ValuesAreEntities => false;
}

/// <summary>
/// One value a filter offers. The UI shows <see cref="DisplayNameKey"/>'s resource text if set, else
/// <see cref="DisplayName"/>, else <see cref="Value"/>.
/// </summary>
/// <param name="Value">The value stored in the filter state.</param>
/// <param name="DisplayNameKey">The resource key of its label, or <see langword="null"/>.</param>
/// <param name="DisplayName">Its label as is (e.g. a tag or <c>JPEG</c>), or <see langword="null"/>.</param>
/// <param name="IsOffline">Whether it can't be reached now, e.g. an Offline folder (D025), so the UI marks it. It can
/// still be picked: its items stay in the library.</param>
/// <param name="Count">How many items it matches, shown next to it, or <see langword="null"/> for no count.</param>
/// <param name="Depth">How deep it sits in a tree of options (E11-S04): 0 for the top level. The list is in tree order, each
/// option's children right after it.</param>
/// <param name="HasChildren">Whether it has sub-options, so its value can also stand for them (see <see cref="SubOptionValue"/>).</param>
public sealed record FilterOption(string Value, string? DisplayNameKey = null, string? DisplayName = null, bool IsOffline = false, int? Count = null, int Depth = 0, bool HasChildren = false);

/// <summary>
/// How a value of a filter with a tree of options says it includes the option's sub-options too (E11-S04): the value with a
/// <c>+</c> after it, such as <c>3f2a…+</c>. Without it the value stands for the option alone.
/// </summary>
public static class SubOptionValue
{
    /// <summary>
    /// The mark after a value that includes its sub-options.
    /// </summary>
    public const char Mark = '+';

    /// <summary>
    /// Adds the mark to a value.
    /// </summary>
    /// <param name="value">The option's value.</param>
    /// <returns>The value that includes its sub-options.</returns>
    public static string With(string value) => value + Mark;

    /// <summary>
    /// Tells whether a value includes its sub-options.
    /// </summary>
    /// <param name="value">A stored value.</param>
    /// <returns>Whether it ends with the mark.</returns>
    public static bool Includes(string value) => value.Length > 0 && value[^1] == Mark;

    /// <summary>
    /// Gets the option's value, without the mark.
    /// </summary>
    /// <param name="value">A stored value.</param>
    /// <returns>The value without the mark.</returns>
    public static string Of(string value) => Includes(value) ? value[..^1] : value;
}

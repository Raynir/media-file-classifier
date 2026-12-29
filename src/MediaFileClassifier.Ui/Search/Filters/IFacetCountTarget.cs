using MediaFileClassifier.Infrastructure.Abstractions.Search;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// A filter control that shows counts beside its values (E10-S06).
/// </summary>
internal interface IFacetCountTarget
{
    /// <summary>
    /// Raised when <see cref="NamedValues"/> may have changed.
    /// </summary>
    event EventHandler? NamedValuesChanged;

    /// <summary>
    /// Gets a value indicating whether the control shows counts for its filter.
    /// </summary>
    bool HasCounts => true;

    /// <summary>
    /// Gets the values to count, for a filter that counts only those on screen (tags and collections), or
    /// <see langword="null"/> to count every value.
    /// </summary>
    IReadOnlyList<string>? NamedValues { get; }

    /// <summary>
    /// Shows a filter's counts, or removes the numbers for <see langword="null"/>.
    /// </summary>
    /// <param name="counts">The counts.</param>
    void ShowCounts(FacetCounts? counts);

    /// <summary>
    /// Greys the numbers shown until the next ones.
    /// </summary>
    void MarkCountsStale();

    /// <summary>
    /// Says the first numbers are on their way.
    /// </summary>
    void MarkCountsLoading();
}

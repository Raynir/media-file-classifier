using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// Builds the control for a filter from its <see cref="FilterValueKind"/> (E10-S02-T01).
/// </summary>
public static class FilterEditorFactory
{
    /// <summary>
    /// Creates the control for a filter.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="clock">The clock of delayed input, or <see langword="null"/> for the system's.</param>
    /// <returns>The control.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The filter's kind has no control.</exception>
    public static FilterEditorViewModel Create(IFilterDefinition filter, Localizer localizer, TimeProvider? clock = null) => filter.Kind switch
    {
        FilterValueKind.MultiSelect => new MultiSelectFilterViewModel(filter, localizer),
        FilterValueKind.Range => new RangeFilterViewModel(filter, localizer, clock),
        FilterValueKind.DateRange => new DateRangeFilterViewModel(filter, localizer),
        FilterValueKind.Resolution => new ResolutionFilterViewModel(filter, localizer),
        FilterValueKind.Boolean when filter is ITickBoxFilter => new BooleanFilterViewModel(filter, localizer),
        FilterValueKind.Boolean => new YesNoFilterViewModel(filter, localizer),
        FilterValueKind.SingleSelect => new SingleSelectFilterViewModel(filter, localizer),
        FilterValueKind.Text => new TextFilterViewModel(filter, localizer, clock),
        FilterValueKind.IncludeExclude => new TagFilterViewModel(filter, localizer),
        _ => throw new ArgumentOutOfRangeException(nameof(filter), filter.Kind, $"Filter {filter.Id} has a kind without a control."),
    };

    /// <summary>
    /// Creates the control for a filter, or nothing for a kind without one, so a filter of a kind this UI doesn't know
    /// yet is left out of the panel instead of breaking it.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="clock">The clock of delayed input, or <see langword="null"/> for the system's.</param>
    /// <returns>The control, or <see langword="null"/>.</returns>
    public static FilterEditorViewModel? TryCreate(IFilterDefinition filter, Localizer localizer, TimeProvider? clock = null) =>
        filter.Kind is FilterValueKind.MultiSelect or FilterValueKind.Range or FilterValueKind.DateRange or FilterValueKind.Resolution
            or FilterValueKind.Boolean or FilterValueKind.IncludeExclude or FilterValueKind.SingleSelect or FilterValueKind.Text
            ? Create(filter, localizer, clock)
            : null;
}

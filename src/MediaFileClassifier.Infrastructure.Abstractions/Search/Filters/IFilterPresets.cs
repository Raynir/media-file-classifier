namespace MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

/// <summary>
/// Implemented by a date range filter (E10-S02-T01) to tell the filter panel which presets it offers. A preset's ID goes
/// into <see cref="DateRangeValue.Preset"/> and is resolved when the search runs, so saved searches stay relative.
/// </summary>
public interface IFilterPresets
{
    /// <summary>
    /// Gets the presets, in the order the panel shows them.
    /// </summary>
    IReadOnlyList<FilterPreset> Presets { get; }
}

/// <summary>
/// A named range a date filter resolves, e.g. the last seven days.
/// </summary>
/// <param name="Id">The ID stored in the filter's value, e.g. <c>last-7-days</c>; never changes.</param>
/// <param name="DisplayNameKey">The resource key of its name.</param>
/// <param name="Min">For a range filter, the preset's lower limit, included.</param>
/// <param name="Max">For a range filter, the preset's upper limit, included.</param>
public sealed record FilterPreset(string Id, string DisplayNameKey, double? Min = null, double? Max = null);

/// <summary>
/// The dates a date filter's preset stands for today, so the calendar boxes can show them.
/// </summary>
public interface IFilterPresetDates
{
    /// <summary>
    /// Gets a preset's first and last day.
    /// </summary>
    /// <param name="preset">The preset's id.</param>
    /// <returns>The days, both included, or <c>null</c> for an unknown preset.</returns>
    (DateTime First, DateTime Last)? DaysOf(string preset);
}

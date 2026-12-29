namespace MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

/// <summary>
/// Implemented by a numeric range filter (E10-S02-T01) to describe its number box in the filter panel. A filter that
/// doesn't implement it gets plain unitless boxes.
/// </summary>
public interface IFilterRangeInfo
{
    /// <summary>
    /// Gets the resource key of the unit shown beside the boxes (e.g. megapixels), or <see langword="null"/> for none.
    /// </summary>
    string? UnitKey { get; }

    /// <summary>
    /// Gets the unit as is, for one the user named, or <see langword="null"/> to look up <see cref="UnitKey"/>.
    /// </summary>
    string? Unit => null;

    /// <summary>
    /// Gets the lowest value the box accepts, or <see langword="null"/> for no lower bound.
    /// </summary>
    double? Minimum { get; }

    /// <summary>
    /// Gets the highest value the box accepts, or <see langword="null"/> for no upper bound.
    /// </summary>
    double? Maximum { get; }

    /// <summary>
    /// Gets how the two boxes read and write their values.
    /// </summary>
    RangeFormat Format => RangeFormat.Number;
}

/// <summary>
/// How a range filter's values are typed and shown.
/// </summary>
public enum RangeFormat
{
    /// <summary>Plain numbers.</summary>
    Number,

    /// <summary>Values in seconds; a plain number typed is minutes, and <c>1:30</c> and <c>90 s</c> work too.</summary>
    Duration,

    /// <summary>Values in bytes; a plain number typed is megabytes, and <c>500 KB</c> and <c>1.5 GB</c> work too.</summary>
    FileSize,

    /// <summary>Numbers with all their digits, read as the values of a number field are.</summary>
    Exact,
}

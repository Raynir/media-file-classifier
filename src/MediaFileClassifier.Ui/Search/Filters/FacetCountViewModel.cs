using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// The number beside one filter value in the Filters flyout (E10-S06): how many items the value would find.
/// </summary>
public sealed partial class FacetCountViewModel : ViewModelBase
{
    private const int CompactFrom = 100_000;

    private readonly Localizer localizer;
    private readonly bool compact;

    /// <summary>
    /// Initializes a new instance of the <see cref="FacetCountViewModel"/> class.
    /// </summary>
    /// <param name="localizer">The localized texts.</param>
    /// <param name="compact">Whether a large number is shortened ("120K"), as in the three-way switches.</param>
    public FacetCountViewModel(Localizer localizer, bool compact = false)
    {
        this.localizer = localizer;
        this.compact = compact;
    }

    /// <summary>
    /// Gets the count, or <see langword="null"/> for no number.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(IsZero), nameof(IsGrey), nameof(ToolTip))]
    public partial int? Count { get; private set; }

    /// <summary>
    /// Gets a value indicating whether there may be more items than the count says, as the search was cut.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(IsZero), nameof(IsGrey), nameof(ToolTip))]
    public partial bool IsAtLeast { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the number is of earlier results and a new one is on its way.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGrey))]
    public partial bool IsStale { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the first number is taking a while.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    public partial bool IsLoading { get; private set; }

    /// <summary>
    /// Gets what shows at the end of the row, empty for nothing.
    /// </summary>
    public string Text
    {
        get
        {
            if (Count is not { } count)
            {
                return IsLoading ? localizer.Get("Filter_CountLoading") : string.Empty;
            }

            var number = compact && count >= CompactFrom
                ? localizer.Format("Filter_CountThousands", Format.Number(count / 1000))
                : Format.Number(count);
            return IsAtLeast ? localizer.Format("Filter_CountAtLeast", number) : number;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the value finds nothing.
    /// </summary>
    public bool IsZero => Count == 0;

    /// <summary>
    /// Gets a value indicating whether the number is drawn grey: it's zero, or about to be replaced.
    /// </summary>
    public bool IsGrey => IsStale || IsZero;

    /// <summary>
    /// Gets what the number with a plus means, or <see langword="null"/>.
    /// </summary>
    public string? ToolTip => Count is { } count && IsAtLeast ? localizer.Format("Filter_CountTooltip", Format.Number(count)) : null;

    /// <summary>
    /// The accessible name of a row: its label, and the count when there is one.
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns>The name.</returns>
    public string Name(string label) => Count switch
    {
        null => label,
        1 when IsAtLeast => localizer.Format("Filter_CountNameAtLeast_One", label),
        { } count when IsAtLeast => localizer.Format("Filter_CountNameAtLeast", label, Format.Number(count)),
        0 => localizer.Format("Filter_CountNameNone", label),
        1 => localizer.Format("Filter_CountName_One", label),
        { } count => localizer.Format("Filter_CountName", label, Format.Number(count)),
    };

    /// <summary>
    /// Shows the number of a value from a filter's counts; without counts, or without one for the value, no number.
    /// </summary>
    /// <param name="counts">The filter's counts.</param>
    /// <param name="value">The value, as it was named to the count.</param>
    public void Show(FacetCounts? counts, string value)
    {
        int? count = counts is not null && counts.Counts.TryGetValue(value, out var found) ? found : null;

        // A cut search that found none of a value can't say it finds none (D1196).
        var atLeast = counts is { LimitReached: true } && count > 0;
        if (counts is { LimitReached: true } && count == 0)
        {
            count = null;
        }

        IsStale = false;
        IsLoading = false;
        IsAtLeast = atLeast;
        Count = count;
    }

    /// <summary>
    /// Greys the number until the next one.
    /// </summary>
    public void MarkStale() => IsStale = true;

    /// <summary>
    /// Says the first number is on its way; a row with a number keeps it.
    /// </summary>
    public void MarkLoading() => IsLoading = Count is null;
}

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Libraries.GetItemsByDate;

namespace MediaFileClassifier.Ui.ViewModels.Dashboard;

/// <summary>
/// The bars of the dashboard's chart by year or month (MFC-868). A refresh changes the bars it has in place, so the one
/// with the focus keeps it.
/// </summary>
/// <param name="localizer">UI strings.</param>
/// <param name="open">Opens the items of a bar.</param>
public sealed partial class DateChartViewModel(Localizer localizer, Action<ItemsByDateBar> open) : ViewModelBase
{
    /// <summary>The height of the plot, which the highest bar fills.</summary>
    public const double PlotHeight = 120;

    // An empty year keeps its place, and one with few items stays visible beside a full one.
    private const double MinHeight = 2;

    /// <summary>
    /// Gets the bars, oldest first.
    /// </summary>
    public ObservableCollection<DateChartBar> Bars { get; } = [];

    /// <summary>
    /// Shows other figures.
    /// </summary>
    /// <param name="items">The items by year or month.</param>
    public void Show(ItemsByDate items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var highest = items.Bars.Max(bar => bar.Count);
        var highestShown = false;
        for (var i = 0; i < items.Bars.Count; i++)
        {
            var figures = items.Bars[i];
            var key = (figures.From, figures.To);
            var bar = Bars.FirstOrDefault(existing => existing.Key == key);
            if (bar is null)
            {
                bar = new DateChartBar(key, open);
                Bars.Insert(i, bar);
            }
            else if (Bars.IndexOf(bar) is var at && at != i)
            {
                Bars.Move(at, i);
            }

            var label = Label(figures, items.ByMonth);
            var text = localizer.Format($"Dashboard_Chart_Bar_{(figures.Count == 1 ? "One" : "Other")}", label, Format.Number(figures.Count));
            bar.Figures = figures;
            bar.Label = label;
            bar.Tip = text;
            bar.AccessibleName = localizer.Format("Dashboard_Chart_Bar_Name", text);
            bar.Height = figures.Count == 0 || highest == 0 ? 0 : Math.Max(MinHeight, PlotHeight * figures.Count / highest);

            // Only the highest bar has its number written on it, and only one of them when several are as high.
            var isHighest = !highestShown && figures.Count == highest && highest > 0;
            highestShown |= isHighest;
            bar.Value = isHighest ? Format.Number(figures.Count) : string.Empty;
        }

        while (Bars.Count > items.Bars.Count)
        {
            Bars.RemoveAt(Bars.Count - 1);
        }

        if (!Bars.Any(bar => bar.IsTabStop) && Bars.Count > 0)
        {
            Bars[0].IsTabStop = true;
        }
    }

    /// <summary>
    /// Makes a bar the one that Tab reaches.
    /// </summary>
    /// <param name="current">The bar that has the focus.</param>
    public void MakeCurrent(DateChartBar current)
    {
        ArgumentNullException.ThrowIfNull(current);
        foreach (var bar in Bars)
        {
            bar.IsTabStop = ReferenceEquals(bar, current);
        }
    }

    private string Label(ItemsByDateBar bar, bool byMonth) =>
        bar.From is not { } from ? localizer.Get("Dashboard_Chart_Earlier")
        : bar.To is null ? localizer.Get("Dashboard_Chart_Later")
        : byMonth ? from.ToString("MMM yyyy", CultureInfo.CurrentCulture)
        : from.Year.ToString(CultureInfo.CurrentCulture);
}

/// <summary>
/// One bar of the chart by year or month.
/// </summary>
/// <param name="key">What identifies the bar across refreshes.</param>
/// <param name="open">Opens the items of the bar.</param>
public sealed partial class DateChartBar((DateTime? From, DateTime? To) key, Action<ItemsByDateBar> open) : ViewModelBase
{
    /// <summary>
    /// Gets what identifies the bar across refreshes: its first day and the day after its last one.
    /// </summary>
    public (DateTime? From, DateTime? To) Key { get; } = key;

    /// <summary>
    /// Gets or sets the period and count behind the bar.
    /// </summary>
    public ItemsByDateBar? Figures { get; set; }

    /// <summary>Gets or sets the year, month, "Earlier" or "Later" under the bar.</summary>
    [ObservableProperty]
    public partial string Label { get; set; } = string.Empty;

    /// <summary>Gets or sets what hovering or focusing shows, e.g. "2024: 3,120 items".</summary>
    [ObservableProperty]
    public partial string Tip { get; set; } = string.Empty;

    /// <summary>Gets or sets what a screen reader says.</summary>
    [ObservableProperty]
    public partial string AccessibleName { get; set; } = string.Empty;

    /// <summary>Gets or sets the number written above the highest bar, else nothing.</summary>
    [ObservableProperty]
    public partial string Value { get; set; } = string.Empty;

    /// <summary>Gets or sets the height of the bar.</summary>
    [ObservableProperty]
    public partial double Height { get; set; }

    /// <summary>Gets or sets a value indicating whether Tab reaches this bar: the chart is one stop.</summary>
    [ObservableProperty]
    public partial bool IsTabStop { get; set; }

    [RelayCommand]
    private void Open()
    {
        if (Figures is { } figures)
        {
            open(figures);
        }
    }
}

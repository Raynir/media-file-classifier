using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Libraries.GetItemsByDate;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediatR;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// The chart "Photos and videos by year", or by month when everything lies close together (MFC-868).
/// </summary>
/// <param name="sender">Counts the items by year or month.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="navigator">Opens the media browser with the Date filter.</param>
public sealed class DateChartDashboard(ISender sender, Localizer localizer, BrowserNavigator navigator) : IDashboardContributor
{
    /// <summary>The ID of the chart.</summary>
    public const string ChartId = "library.dates";

    /// <summary>The shortest time between two counts: the query reads every item's date.</summary>
    public static readonly TimeSpan ChartInterval = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public void Register(DashboardViewModel dashboard)
    {
        ArgumentNullException.ThrowIfNull(dashboard);

        var chart = new DateChartViewModel(localizer, Open);
        dashboard.Add(new DashboardPart(ChartId, "Dashboard_Chart_Years", 100, DashboardPlace.Middle, chart, token => LoadAsync(chart, token))
        {
            MinInterval = ChartInterval,
        });
    }

    private async Task<PartFigures?> LoadAsync(DateChartViewModel chart, CancellationToken cancellationToken)
    {
        var items = await sender.Send(new GetItemsByDateQuery(), cancellationToken);

        // One bar says nothing that the Items tile doesn't.
        return items is { Bars.Count: > 1 }
            ? new PartFigures(items.ByMonth ? localizer.Get("Dashboard_Chart_Months") : null, () => chart.Show(items))
            : null;
    }

    private void Open(ItemsByDateBar bar) =>
        navigator.Open(BrowseScope.All, FilterState.Empty.Set(QueryFilterIds.Date, bar.FilterValue));
}

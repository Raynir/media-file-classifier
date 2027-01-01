using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Libraries.Statistics;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Libraries.GetLibraryStatistics;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// What the library's statistics (E02-S05) give the dashboard: the Items tile and the missing files.
/// </summary>
/// <param name="statistics">Counts the items at most once a second, also for the status bar.</param>
/// <param name="navigator">Opens the media browser with a filter.</param>
/// <param name="localizer">UI strings.</param>
public sealed class LibraryDashboard(LibraryStatisticsMonitor statistics, BrowserNavigator navigator, Localizer localizer) : IDashboardContributor
{
    /// <summary>The ID of the Items tile.</summary>
    public const string ItemsId = "library.items";

    /// <summary>The ID of the missing files row.</summary>
    public const string MissingId = "items.missing";

    /// <inheritdoc />
    public void Register(DashboardViewModel dashboard)
    {
        ArgumentNullException.ThrowIfNull(dashboard);

        dashboard.Add(new DashboardTile(ItemsId, "Dashboard_Items", 100, LoadItemsAsync, () => Open(FilterState.Empty), "Dashboard_Opens_All")
        {
            FollowsItems = false,
            Follow = FollowStatistics,
        });
        dashboard.Add(new AttentionRow(MissingId, "Dashboard_Missing", 400, AttentionSeverity.Warning, LoadMissingAsync, () => Open(DashboardFilters.Missing), "Dashboard_Opens_List")
        {
            FollowsItems = false,
            Follow = FollowStatistics,
        });
    }

    private EventFollow FollowStatistics(Action ask)
    {
        statistics.Start();
        return new EventFollow(handler => statistics.Changed += handler, handler => statistics.Changed -= handler, ask);
    }

    private async Task<TileFigures?> LoadItemsAsync(CancellationToken cancellationToken)
    {
        var counts = await ReadAsync();
        return new TileFigures(Format.Number(counts.Total))
        {
            Lines =
            [
                Line(counts.Images, "Dashboard_Images", MediaType.Image, ChartColor.Images),
                Line(counts.AnimatedImages, "Dashboard_Animated", MediaType.AnimatedImage, ChartColor.Animated),
                Line(counts.Videos, "Dashboard_Videos", MediaType.Video, ChartColor.Videos),
            ],
        };
    }

    private async Task<AttentionFigures?> LoadMissingAsync(CancellationToken cancellationToken) =>
        (await ReadAsync()).Missing is > 0 and var missing ? new AttentionFigures(Count("Dashboard_MissingFiles", missing)) : null;

    private async Task<LibraryStatistics> ReadAsync() =>
        await statistics.GetCurrentAsync() ?? throw new InvalidOperationException("The library's statistics couldn't be read.");

    private TileLine Line(int count, string key, MediaType type, ChartColor color) =>
        new(Count(key, count), () => Open(DashboardFilters.Of(type)), color, count);

    private string Count(string key, int count) => localizer.Format($"{key}_{(count == 1 ? "One" : "Other")}", Format.Number(count));

    private void Open(FilterState filters) => navigator.Open(BrowseScope.All, filters);
}

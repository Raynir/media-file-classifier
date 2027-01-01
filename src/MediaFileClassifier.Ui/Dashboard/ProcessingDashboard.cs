using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Libraries.Statistics;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Search.Filters;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// What processing gives the dashboard: the Indexed tile.
/// </summary>
/// <param name="statistics">Counts the items.</param>
/// <param name="navigator">Opens the media browser with a filter.</param>
/// <param name="feed">The throttled job progress, for the time left.</param>
/// <param name="pause">Knows whether processing is paused, and resumes it.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="status">The status bar's indicator, which says why processing waits, or <see langword="null"/>.</param>
public sealed class ProcessingDashboard(
    LibraryStatisticsMonitor statistics,
    BrowserNavigator navigator,
    ProgressFeed feed,
    ProcessingPause pause,
    Localizer localizer,
    ProcessingStatusSegment? status = null) : IDashboardContributor
{
    /// <summary>The ID of the Indexed tile.</summary>
    public const string IndexedId = "library.indexed";

    private readonly ProgressText progress = new(localizer);

    /// <inheritdoc />
    public void Register(DashboardViewModel dashboard)
    {
        ArgumentNullException.ThrowIfNull(dashboard);

        dashboard.Add(new DashboardTile(IndexedId, "Dashboard_Indexed", 200, LoadIndexedAsync, () => Open(DashboardFilters.Indexed), "Dashboard_Opens_Indexed")
        {
            FollowsItems = false,
            Follow = FollowProcessing,
        });
    }

    private IDisposable FollowProcessing(Action ask)
    {
        statistics.Start();
        return new Following(
            new EventFollow(handler => statistics.Changed += handler, handler => statistics.Changed -= handler, ask),
            new EventFollow(handler => pause.Changed += handler, handler => pause.Changed -= handler, ask),
            FollowProgress(ask));
    }

    private Following FollowProgress(Action ask)
    {
        EventHandler<ProgressSummary> handler = (_, _) => ask();
        feed.Updated += handler;
        return new Following(new Unsubscribe(() => feed.Updated -= handler));
    }

    private async Task<TileFigures?> LoadIndexedAsync(CancellationToken cancellationToken)
    {
        var counts = await statistics.GetCurrentAsync() ?? throw new InvalidOperationException("The library's statistics couldn't be read.");
        var share = counts.Total == 0 ? 0 : (double)counts.Indexed / counts.Total;
        var lines = new List<TileLine>();
        if (counts.Pending > 0)
        {
            var key = counts.Pending == 1 ? "Dashboard_Pending_One" : "Dashboard_Pending_Other";
            lines.Add(new TileLine(localizer.Format(key, Format.Number(counts.Pending)), () => Open(DashboardFilters.Pending)));
        }

        var isPaused = pause.IsPaused;
        if (WorkText(isPaused) is { } work)
        {
            lines.Add(new TileLine(work));
        }

        return new TileFigures(Format.Number(counts.Indexed))
        {
            Lines = lines,
            Progress = share,

            // Rounded down, so it says 100% only when everything is indexed.
            ProgressText = localizer.Format("Dashboard_Percent", Format.Number((int)Math.Floor(share * 100))),
            Button = isPaused ? new DashboardButton(localizer.Get("Dashboard_Resume"), new RelayCommand(pause.ResumeAll)) : null,
        };
    }

    // The status bar's words for why processing waits, else the time left.
    private string? WorkText(bool isPaused)
    {
        if (isPaused)
        {
            return localizer.Get("Processing_PausedStatus");
        }

        if (status is { IsWaiting: true })
        {
            return status.Text;
        }

        var summary = feed.Current;
        return summary.ActiveJobCount > 0 && summary.TimeRemaining is { } time
            ? localizer.Format("Dashboard_TimeLeft", progress.TimeLeft(time))
            : null;
    }

    private void Open(FilterState filters) => navigator.Open(BrowseScope.All, filters);

    private sealed class Unsubscribe(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }

    private sealed class Following(params IDisposable[] parts) : IDisposable
    {
        public void Dispose()
        {
            foreach (var part in parts)
            {
                part.Dispose();
            }
        }
    }
}

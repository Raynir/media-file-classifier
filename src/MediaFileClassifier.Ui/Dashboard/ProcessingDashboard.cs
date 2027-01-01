using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Libraries.Statistics;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Processing.GetProcessingQueue;
using MediaFileClassifier.UseCases.Search.Filters;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// What processing and analysis give the dashboard: the Indexed tile, and the rows for unavailable AI providers and
/// outdated analysis.
/// </summary>
/// <param name="statistics">Counts the items.</param>
/// <param name="navigator">Opens the media browser with a filter.</param>
/// <param name="feed">The throttled job progress, for the time left.</param>
/// <param name="pause">Knows whether processing is paused, and resumes it.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="sender">Counts the outdated items.</param>
/// <param name="services">Finds what a click or a button runs.</param>
/// <param name="status">The status bar's indicator, which says why processing waits, or <see langword="null"/>.</param>
/// <param name="breaker">Knows which providers are unavailable, or <see langword="null"/> where there's no job system.</param>
public sealed class ProcessingDashboard(
    LibraryStatisticsMonitor statistics,
    BrowserNavigator navigator,
    ProgressFeed feed,
    ProcessingPause pause,
    Localizer localizer,
    ISender sender,
    IServiceProvider services,
    ProcessingStatusSegment? status = null,
    IProviderCircuitBreaker? breaker = null) : IDashboardContributor
{
    /// <summary>The ID of the Indexed tile.</summary>
    public const string IndexedId = "library.indexed";

    /// <summary>The ID of the unavailable AI providers row.</summary>
    public const string ProvidersId = "processing.providers";

    /// <summary>The ID of the outdated analysis row.</summary>
    public const string OutdatedId = "analysis.outdated";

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
        dashboard.Add(new AttentionRow(ProvidersId, "Dashboard_Providers", 100, AttentionSeverity.Error, LoadProvidersAsync, ShowModelSettings, "Dashboard_Opens_ModelSettings")
        {
            FollowsItems = false,
            Follow = FollowProviders,
            ShowsDuringFirstImport = true,
        });
        dashboard.Add(new AttentionRow(OutdatedId, "Dashboard_Outdated", 800, AttentionSeverity.Information, LoadOutdatedAsync, () => Open(DashboardFilters.Outdated), "Dashboard_Opens_List")
        {
            // Counting reads every analysis run, and a changed profile raises no item change.
            MinInterval = TimeSpan.FromSeconds(10),
            Every = TimeSpan.FromMinutes(1),

            // A re-analysis that ends or is cancelled enables the button again.
            Follow = FollowJobs,
        });
    }

    private IDisposable FollowProcessing(Action ask)
    {
        statistics.Start();
        var counts = new EventFollow(handler => statistics.Changed += handler, handler => statistics.Changed -= handler, ask);
        var paused = new EventFollow(handler => pause.Changed += handler, handler => pause.Changed -= handler, ask);
        EventHandler<ProgressSummary> progressed = (_, _) => ask();
        feed.Updated += progressed;
        return new Following(() =>
        {
            counts.Dispose();
            paused.Dispose();
            feed.Updated -= progressed;
        });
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

    private IDisposable FollowJobs(Action ask)
    {
        EventHandler<ProgressSummary> progressed = (_, _) => ask();
        feed.Updated += progressed;
        return new Following(() => feed.Updated -= progressed);
    }

    private IDisposable FollowProviders(Action ask) =>
        breaker is null
            ? new Following(() => { })
            : new EventFollow(handler => breaker.Changed += handler, handler => breaker.Changed -= handler, ask);

    private Task<AttentionFigures?> LoadProvidersAsync(CancellationToken cancellationToken)
    {
        if (breaker?.OpenCircuits is not { Count: > 0 } open)
        {
            return Task.FromResult<AttentionFigures?>(null);
        }

        var one = open.Count == 1;
        var text = one
            ? localizer.Format("Dashboard_ProviderUnavailable_One", open[0].DisplayName)
            : localizer.Format("Dashboard_ProviderUnavailable_Other", Format.Number(open.Count));
        var check = new DashboardButton(localizer.Get("Dashboard_CheckNow"), new AsyncRelayCommand(() => breaker.CheckNowAsync()));
        return Task.FromResult<AttentionFigures?>(new AttentionFigures(text, one ? open[0].Message : null, check));
    }

    private async Task<AttentionFigures?> LoadOutdatedAsync(CancellationToken cancellationToken)
    {
        // Counted as the browser counts the filter, so the figure is what the click shows (D1359).
        var results = await sender.Send(new SearchMediaQuery { Filters = DashboardFilters.Outdated, Limit = 1, IncludeMatchedFields = false }, cancellationToken);
        if (results.TotalCount is not (> 0 and var count))
        {
            return null;
        }

        var analyze = await AnalyzeButtonAsync(cancellationToken);
        var key = count == 1 ? "Dashboard_OutdatedItems_One" : "Dashboard_OutdatedItems_Other";
        return new AttentionFigures(localizer.Format(key, Format.Number(count)), Button: analyze);
    }

    // Disabled while a re-analysis waits or runs: the items stay outdated until it has processed them.
    private async Task<DashboardButton?> AnalyzeButtonAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<AnalysisRunner>() is not { } runner)
        {
            return null;
        }

        var queue = await sender.Send(new GetProcessingQueueQuery(0), cancellationToken);
        var queued = queue.Unfinished.Any(job => AnalyzeScopeCommandHandler.IsOutdatedJob(job.Description));
        AsyncRelayCommand command = null!;
        command = new AsyncRelayCommand(
            async () =>
            {
                // At once, not only when the row loads again.
                queued = await runner.StartAsync(AnalysisScope.Outdated) is not null;
                command.NotifyCanExecuteChanged();
            },
            () => !queued);
        return new DashboardButton(localizer.Get("Dashboard_Analyze"), command, queued ? localizer.Get("Dashboard_AnalysisQueued") : null);
    }

    private void ShowModelSettings() => services.GetService<SettingsWindowPresenter>()?.Show(SettingCategories.AiModels);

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
}

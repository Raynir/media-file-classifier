using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Libraries.GetIndexedFolders;
using MediaFileClassifier.UseCases.Libraries.CountOfflineFolders;
using MediaFileClassifier.UseCases.Libraries.CheckFolderAvailability;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Libraries.Statistics;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Libraries.GetLibraryDiskUsage;
using MediaFileClassifier.UseCases.Libraries.GetLibraryStatistics;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// What the library's statistics (E02-S05) give the dashboard: the Items, Media files and Library data tiles, and the
/// rows for failed items, missing files, duplicates and offline folders.
/// </summary>
/// <param name="statistics">Counts the items at most once a second, also for the status bar.</param>
/// <param name="navigator">Opens the media browser with a filter.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="sender">Reads the library's disk usage.</param>
/// <param name="services">Finds what a click opens.</param>
/// <param name="feed">The job progress: discovery notices a folder going offline.</param>
/// <param name="folderStatus">Tells when a folder went Offline or came back, or <see langword="null"/>.</param>
public sealed class LibraryDashboard(
    LibraryStatisticsMonitor statistics,
    BrowserNavigator navigator,
    Localizer localizer,
    ISender sender,
    IServiceProvider services,
    ProgressFeed feed,
    FolderStatusChanges? folderStatus = null) : IDashboardContributor
{
    /// <summary>The ID of the Items tile.</summary>
    public const string ItemsId = "library.items";

    /// <summary>The ID of the Media files tile.</summary>
    public const string MediaId = "library.media";

    /// <summary>The ID of the Library data tile.</summary>
    public const string DataId = "library.data";

    /// <summary>The ID of the offline folders row.</summary>
    public const string OfflineId = "folders.offline";

    /// <summary>The ID of the failed items row.</summary>
    public const string FailedId = "items.failed";

    /// <summary>The ID of the duplicates row.</summary>
    public const string DuplicatesId = "items.duplicates";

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
        dashboard.Add(new DashboardTile(MediaId, "Dashboard_MediaFiles", 300, LoadMediaAsync, ShowInformation, "Dashboard_Opens_Information")
        {
            FollowsItems = false,
            Follow = FollowStatistics,
        });
        dashboard.Add(new DashboardTile(DataId, "Dashboard_LibraryData", 400, LoadDataAsync, ShowInformation, "Dashboard_Opens_Information")
        {
            FollowsItems = false,
            Every = LibraryInfoViewModel.DiskUsageInterval,
        });
        dashboard.Add(new AttentionRow(OfflineId, "Dashboard_Folders", 200, AttentionSeverity.Warning, LoadOfflineAsync, ShowFolders, "Dashboard_Opens_Folders")
        {
            FollowsItems = false,
            Follow = FollowFolders,
            ShowsDuringFirstImport = true,
        });
        dashboard.Add(new AttentionRow(FailedId, "Dashboard_Failed", 300, AttentionSeverity.Warning, LoadFailedAsync, () => Open(DashboardFilters.Failed), "Dashboard_Opens_List")
        {
            FollowsItems = false,
            Follow = FollowStatistics,
        });
        dashboard.Add(new AttentionRow(DuplicatesId, "Dashboard_Duplicates", 700, AttentionSeverity.Information, LoadDuplicatesAsync, () => services.GetService<NavigationPanelViewModel>()?.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.DuplicatesKey), "Dashboard_Opens_List")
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

    private async Task<TileFigures?> LoadMediaAsync(CancellationToken cancellationToken)
    {
        var counts = await ReadAsync();
        List<TileLine> lines =
        [
            SizeLine(counts.ImagesSizeBytes, "Dashboard_Images", MediaType.Image, ChartColor.Images),
            SizeLine(counts.AnimatedImagesSizeBytes, "Dashboard_Animated", MediaType.AnimatedImage, ChartColor.Animated),
            SizeLine(counts.VideosSizeBytes, "Dashboard_Videos", MediaType.Video, ChartColor.Videos),
        ];
        if (counts.IncludesPairedRaw)
        {
            lines.Add(new TileLine(localizer.Get("LibraryInfo_IncludesPairedRaw")));
        }

        return new TileFigures(Format.FileSize(counts.MediaSizeBytes)) { Lines = lines };
    }

    private async Task<TileFigures?> LoadDataAsync(CancellationToken cancellationToken)
    {
        // A second younger than the timer's interval, so each tick measures again.
        var usage = await sender.Send(new GetLibraryDiskUsageQuery(LibraryInfoViewModel.DiskUsageInterval - TimeSpan.FromSeconds(1)), cancellationToken)
            ?? throw new InvalidOperationException("The library's disk usage couldn't be measured.");
        return new TileFigures(Format.FileSize(usage.TotalBytes)) { Lines = [new TileLine(localizer.Get("Dashboard_DataParts"))] };
    }

    private async Task<AttentionFigures?> LoadMissingAsync(CancellationToken cancellationToken) =>
        (await ReadAsync()).Missing is > 0 and var missing ? new AttentionFigures(Count("Dashboard_MissingFiles", missing)) : null;

    private async Task<AttentionFigures?> LoadFailedAsync(CancellationToken cancellationToken)
    {
        if ((await ReadAsync()).Errors is not (> 0 and var failed))
        {
            return null;
        }

        DashboardButton? button = null;
        if (services.GetService<CommandRegistry>() is { } commands && commands.TryGet(RetryCommands.RetryLibrary, out var retry))
        {
            button = new DashboardButton(localizer.Get("Dashboard_Retry"), retry, retry.DisabledReason);
        }

        return new AttentionFigures(Count("Dashboard_FailedItems", failed), Button: button);
    }

    private async Task<AttentionFigures?> LoadDuplicatesAsync(CancellationToken cancellationToken)
    {
        await ReadAsync();
        var duplicates = statistics.Duplicates;
        if (duplicates.OpenGroups == 0)
        {
            return null;
        }

        var wasted = duplicates.WastedBytes > 0 ? localizer.Format("Dashboard_CouldBeFreed", Format.FileSize(duplicates.WastedBytes)) : null;
        return new AttentionFigures(Count("Dashboard_DuplicateGroups", duplicates.OpenGroups), wasted);
    }

    private async Task<AttentionFigures?> LoadOfflineAsync(CancellationToken cancellationToken)
    {
        var offline = await sender.Send(new CountOfflineFoldersQuery(), cancellationToken);
        if (offline == 0)
        {
            return null;
        }

        string? name = null;
        if (offline == 1
            && (await sender.Send(new GetIndexedFoldersQuery(), cancellationToken)).FirstOrDefault(folder => folder.State == IndexedFolderState.Offline) is { } only)
        {
            name = NameOf(only.Folder.DisplayPath);
        }

        return new AttentionFigures(Count("Dashboard_FoldersOffline", offline), name);
    }

    // "Photos (E:)": the folder's name, and where it was.
    private static string NameOf(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var root = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path) ?? string.Empty);
        return name.Length == 0 ? path : root.Length == 0 ? name : $"{name} ({root})";
    }

    private IDisposable FollowFolders(Action ask)
    {
        EventHandler<ProgressSummary> progress = (_, _) => ask();
        feed.Updated += progress;
        EventHandler status = (_, _) => ask();
        if (folderStatus is not null)
        {
            folderStatus.Changed += status;
        }

        return new Following(() =>
        {
            feed.Updated -= progress;
            if (folderStatus is not null)
            {
                folderStatus.Changed -= status;
            }
        });
    }

    private void ShowFolders() => _ = services.GetService<LibraryDialogs>()?.ShowIndexedFoldersAsync();

    private async Task<LibraryStatistics> ReadAsync() =>
        await statistics.GetCurrentAsync() ?? throw new InvalidOperationException("The library's statistics couldn't be read.");

    private TileLine Line(int count, string key, MediaType type, ChartColor color) =>
        new(Count(key, count), () => Open(DashboardFilters.Of(type)), color, count);

    private TileLine SizeLine(long bytes, string key, MediaType type, ChartColor color) =>
        new(localizer.Format($"{key}_Other", Format.FileSize(bytes)), () => Open(DashboardFilters.Of(type), SortChoice.Natural(SortMode.Size)), color, bytes);

    private void ShowInformation() => services.GetService<LibraryInfoPresenter>()?.Show();

    private string Count(string key, int count) => localizer.Format($"{key}_{(count == 1 ? "One" : "Other")}", Format.Number(count));

    private void Open(FilterState filters, SortChoice? sort = null) => navigator.Open(BrowseScope.All, filters, sort);
}

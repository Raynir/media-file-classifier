using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Libraries.GetIndexedFolders;
using MediaFileClassifier.UseCases.Review.GetReviewProgress;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// The Review page (E08-S01-T04, D622): the progress of the review queue, the scope and the order. It fills the main
/// content area in place of the media browser. The queue's content (tiles, single-item review) comes with E08-S02 and
/// E08-S04.
/// </summary>
public sealed partial class ReviewPageViewModel : ViewModelBase, IBrowserPage
{
    private static readonly TimeSpan RefreshDelay = TimeSpan.FromSeconds(1);

    private readonly ISender sender;
    private readonly TimeProvider clock;
    private readonly ILibrarySession session;
    private readonly Localizer localizer;
    private readonly ILogger logger;
    private IMediaItemRepository? watched;
    private IAnalyzerStateRepository? watchedAnalysis;
    private int generation;
    private bool refreshPending;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReviewPageViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the queries.</param>
    /// <param name="session">Holds the open library.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="logger">Logs figures that could not be loaded.</param>
    /// <param name="grid">The grid review of the queue (E08-S04), or <see langword="null"/> when it isn't offered.</param>
    /// <param name="clock">Times the refresh delay, or <see langword="null"/> for the system clock.</param>
    public ReviewPageViewModel(
        ISender sender,
        ILibrarySession session,
        Localizer localizer,
        ILogger<ReviewPageViewModel>? logger = null,
        ReviewGridViewModel? grid = null,
        TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.session = session;
        this.localizer = localizer;
        this.logger = logger ?? (ILogger)NullLogger.Instance;
        if (grid is not null)
        {
            grid.OpenRequested += (_, tile) => StartRequested?.Invoke(this, new ReviewStartRequest(grid.Scope, grid.Order, tile.Before));
        }
        Grid = grid;
        OrderOptions =
        [
            new(ReviewQueueOrder.NewestImportFirst, localizer.Get("Review_Order_Newest")),
            new(ReviewQueueOrder.OldestImportFirst, localizer.Get("Review_Order_Oldest")),
        ];
        SelectedOrder = OrderOptions[0];
        WholeLibrary = new ReviewScopeOption(ReviewQueueScope.Library, localizer.Get("Review_Scope_Library"));
        ScopeOptions = [WholeLibrary];
        SelectedScope = WholeLibrary;
        Header = localizer.Get("Review_Title");
    }

    /// <summary>
    /// Gets the page title.
    /// </summary>
    public string Header { get; }

    /// <summary>
    /// Gets the grid review of the queue (E08-S04), or <see langword="null"/>.
    /// </summary>
    public ReviewGridViewModel? Grid { get; }

    /// <summary>
    /// Gets the scopes to choose from: the whole library and each indexed folder.
    /// </summary>
    public ObservableCollection<ReviewScopeOption> ScopeOptions { get; }

    /// <summary>
    /// Gets the orders to choose from.
    /// </summary>
    public IReadOnlyList<ReviewOrderOption> OrderOptions { get; }

    /// <summary>
    /// Gets the whole-library scope option.
    /// </summary>
    public ReviewScopeOption WholeLibrary { get; }

    /// <summary>
    /// Gets or sets the scope whose queue the page shows.
    /// </summary>
    [ObservableProperty]
    public partial ReviewScopeOption? SelectedScope { get; set; }

    /// <summary>
    /// Gets or sets the order of the queue.
    /// </summary>
    [ObservableProperty]
    public partial ReviewOrderOption? SelectedOrder { get; set; }

    /// <summary>
    /// Gets the progress of the shown scope, or <c>null</c> while it loads.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartReviewingCommand))]
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(HasWork), nameof(IsCaughtUp), nameof(IsNothingAnalysed), nameof(IsScopeEmpty), nameof(LeftText), nameof(ProgressText), nameof(ProgressPercent), nameof(ProgressLabel))]
    public partial ReviewProgress? Progress { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the first figures are still loading.
    /// </summary>
    public bool IsLoading => Progress is null && !LoadFailed;

    /// <summary>
    /// Gets a value indicating whether the progress could not be loaded.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    public partial bool LoadFailed { get; private set; }

    /// <summary>
    /// Gets a value indicating whether items wait for review.
    /// </summary>
    public bool HasWork => Progress is { Pending: > 0 };

    /// <summary>
    /// Gets a value indicating whether every analysed item of the library is reviewed.
    /// </summary>
    public bool IsCaughtUp => Progress is { Pending: 0, Total: > 0 } && IsWholeLibrary;

    /// <summary>
    /// Gets a value indicating whether no item of the library has been analysed.
    /// </summary>
    public bool IsNothingAnalysed => Progress is { Total: 0 } && IsWholeLibrary;

    /// <summary>
    /// Gets a value indicating whether the chosen scope holds nothing to review.
    /// </summary>
    public bool IsScopeEmpty => Progress is { Pending: 0 } && !IsWholeLibrary;

    /// <summary>
    /// Gets the number of items left, as text: "1,760 left".
    /// </summary>
    public string LeftText => Progress is { } progress ? localizer.Format("Review_Left", progress.Pending) : string.Empty;

    /// <summary>
    /// Gets the reviewed count, as text: "1,240 of 3,000 reviewed (41%)".
    /// </summary>
    public string ProgressText => Progress is { Total: > 0 } progress
        ? localizer.Format("Review_ProgressPercent", progress.Reviewed, progress.Total, ProgressPercent)
        : string.Empty;

    /// <summary>
    /// Gets the reviewed share, 0 to 100, rounded down so the bar never shows done before it is.
    /// </summary>
    public int ProgressPercent => Progress is { Total: > 0 } progress ? (int)((long)progress.Reviewed * 100 / progress.Total) : 0;

    /// <summary>
    /// Gets the accessible name of the progress bar: "Review progress, 1,240 of 3,000 reviewed".
    /// </summary>
    public string ProgressLabel => Progress is { } progress ? localizer.Format("Review_ProgressLabel", progress.Reviewed, progress.Total) : localizer.Get("Review_Title");

    private bool IsWholeLibrary => SelectedScope is null || ReferenceEquals(SelectedScope, WholeLibrary);

    /// <summary>
    /// Raised when Start reviewing is chosen, with the scope and order to review in (E08-S02, D627).
    /// </summary>
    public event EventHandler<ReviewStartRequest>? StartRequested;

    /// <summary>
    /// Opens Single review on the queue of the chosen scope and order.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasWork))]
    public void StartReviewing() => StartRequested?.Invoke(
        this,
        new ReviewStartRequest(SelectedScope?.Scope ?? ReviewQueueScope.Library, SelectedOrder?.Value ?? ReviewQueueOrder.NewestImportFirst));

    /// <summary>
    /// Opens Single review at the first selected tile of the grid, else the focused one, else the top of the queue (the Single side of the Grid | Single switch).
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasWork))]
    public void OpenSingle()
    {
        if (Grid is { } grid && grid.OpenSelected())
        {
            return;
        }

        StartReviewing();
    }

    /// <summary>
    /// Loads the page and starts following the library. Call it when the page is shown.
    /// </summary>
    /// <returns>A task that completes when the figures are loaded.</returns>
    /// <param name="shown">The queue place Single review was on when it closed: the grid comes back to the page that holds it, with that tile focused (E08-S04-T03).</param>
    /// <param name="fromSingle">Single review was just left: the grid reads its page again, since items were decided there.</param>
    public async Task ActivateAsync(ReviewQueuePosition? shown = null, bool fromSingle = false)
    {
        Watch();
        await LoadScopesAsync();
        await OpenGridAsync(reopen: false);
        if (fromSingle && Grid is { IsActive: true } grid)
        {
            await (shown is not null ? grid.ShowAroundAsync(shown) : grid.ReloadAsync());
        }
    }

    /// <summary>
    /// Stops following the library. Call it when the page is replaced.
    /// </summary>
    public void Deactivate()
    {
        if (watched is not null)
        {
            watched.Changed -= OnItemsChanged;
            watched = null;
        }

        if (watchedAnalysis is not null)
        {
            watchedAnalysis.Changed -= OnItemsChanged;
            watchedAnalysis = null;
        }

        generation++;
        Grid?.Deactivate();
        Progress = null;
        LoadFailed = false;
        SelectedScope = WholeLibrary;
        while (ScopeOptions.Count > 1)
        {
            ScopeOptions.RemoveAt(ScopeOptions.Count - 1);
        }
    }

    /// <summary>
    /// Goes back to the whole library (the button of an empty scope).
    /// </summary>
    [RelayCommand]
    public void ShowWholeLibrary() => SelectedScope = WholeLibrary;

    /// <summary>
    /// Reloads the figures now.
    /// </summary>
    /// <returns>A task that completes when they're loaded.</returns>
    public async Task RefreshAsync()
    {
        var current = generation;
        var scope = SelectedScope?.Scope ?? ReviewQueueScope.Library;
        try
        {
            var progress = await sender.Send(new GetReviewProgressQuery(scope));
            if (current == generation && Equals(scope, SelectedScope?.Scope))
            {
                Progress = progress;
                LoadFailed = false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Called without an awaiter from change events and the scope list, so a failure is logged and shown, not thrown.
            LogRefreshFailed(logger, ex);
            if (current == generation)
            {
                Progress = null;
                LoadFailed = true;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the review progress")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception);

    partial void OnSelectedScopeChanged(ReviewScopeOption? value)
    {
        OnPropertyChanged(nameof(IsCaughtUp));
        OnPropertyChanged(nameof(IsNothingAnalysed));
        OnPropertyChanged(nameof(IsScopeEmpty));
        if (value is not null && watched is not null)
        {
            Progress = null;
            _ = RefreshAsync();
            _ = OpenGridAsync(reopen: true);
        }
    }

    partial void OnSelectedOrderChanged(ReviewOrderOption? value)
    {
        if (value is not null && watched is not null)
        {
            _ = OpenGridAsync(reopen: true);
        }
    }

    // The grid shows the queue of the chosen scope and order. Coming back to the page keeps the page it is on (and its
    // selection); a changed scope or order starts it over.
    private async Task OpenGridAsync(bool reopen)
    {
        if (Grid is not { } grid || watched is null)
        {
            return;
        }

        var wanted = SelectedScope?.Scope ?? ReviewQueueScope.Library;
        var wantedOrder = SelectedOrder?.Value ?? ReviewQueueOrder.NewestImportFirst;
        if (!reopen && grid.IsActive && Equals(grid.Scope, wanted) && grid.Order == wantedOrder)
        {
            return;
        }

        try
        {
            await grid.OpenAsync(wanted, wantedOrder);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRefreshFailed(logger, ex);
        }
    }

    private async Task LoadScopesAsync()
    {
        var current = generation;
        IReadOnlyList<IndexedFolderSummary> folders;
        try
        {
            folders = await sender.Send(new GetIndexedFoldersQuery());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRefreshFailed(logger, ex);
            folders = [];
        }

        if (current != generation)
        {
            return;
        }

        // Changed in place, so the list's selection isn't reset while the folders reload.
        var wanted = folders
            .Select(summary => new ReviewScopeOption(
                ReviewQueueScope.Folder(summary.Folder.Id),
                localizer.Format("Review_Scope_Folder", FolderName(summary.Folder.DisplayPath))))
            .ToList();
        for (var index = ScopeOptions.Count - 1; index > 0; index--)
        {
            if (!wanted.Contains(ScopeOptions[index]))
            {
                ScopeOptions.RemoveAt(index);
            }
        }

        foreach (var option in wanted.Where(option => !ScopeOptions.Contains(option)))
        {
            ScopeOptions.Add(option);
        }

        if (SelectedScope is null || !ScopeOptions.Contains(SelectedScope))
        {
            SelectedScope = WholeLibrary;
        }

        await RefreshAsync();
    }

    private static string FolderName(string displayPath)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(displayPath));
        return string.IsNullOrEmpty(name) ? displayPath : name;
    }

    private void Watch()
    {
        var items = session.Current?.Items;
        if (ReferenceEquals(items, watched))
        {
            return;
        }

        if (watched is not null)
        {
            watched.Changed -= OnItemsChanged;
        }

        watched = items;
        if (watched is not null)
        {
            watched.Changed += OnItemsChanged;
        }

        if (watchedAnalysis is not null)
        {
            watchedAnalysis.Changed -= OnItemsChanged;
        }

        watchedAnalysis = session.Current?.AnalyzerStates;
        if (watchedAnalysis is not null)
        {
            watchedAnalysis.Changed += OnItemsChanged;
        }
    }

    // The repository raises Changed after every write, many times a second during an import. The first one starts a
    // timer, and the refresh at its tick covers the rest.
    private void OnItemsChanged(object? sender, EventArgs e) => UiDispatch.Post(RequestRefresh);

    private void RequestRefresh()
    {
        if (refreshPending)
        {
            return;
        }

        refreshPending = true;
        _ = RefreshAfterDelayAsync();
    }

    private async Task RefreshAfterDelayAsync()
    {
        await Task.Delay(RefreshDelay, clock);
        refreshPending = false;
        if (watched is not null)
        {
            await RefreshAsync();
        }
    }
}

/// <summary>
/// A scope the Review page can show.
/// </summary>
/// <param name="Scope">The scope.</param>
/// <param name="Label">Its name.</param>
public sealed record ReviewScopeOption(ReviewQueueScope Scope, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// An order the review queue can be shown in.
/// </summary>
/// <param name="Value">The order.</param>
/// <param name="Label">Its name.</param>
public sealed record ReviewOrderOption(ReviewQueueOrder Value, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// The scope and order Start reviewing was chosen with.
/// </summary>
/// <param name="Scope">The scope.</param>
/// <param name="Order">The order.</param>
/// <param name="After">The queue place to start after (Open from the grid starts at a tile), or <see langword="null"/> for the top.</param>
public sealed record ReviewStartRequest(ReviewQueueScope Scope, ReviewQueueOrder Order, ReviewQueuePosition? After = null);

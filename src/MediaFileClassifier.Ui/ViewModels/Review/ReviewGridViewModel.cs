using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.UseCases.Review.GetReviewProgress;
using MediaFileClassifier.UseCases.Review.GetReviewQueuePage;
using MediaFileClassifier.UseCases.Review.GetReviewTiles;
using MediaFileClassifier.UseCases.Review.ReviewGridSettings;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// The Grid state of the Review page (E08-S04, D633 to D636): a page is a snapshot of the next N queue items shown as
/// tiles with their AI title and tags. Acting on items removes them from the page, which is not refilled; Next page loads
/// the N items after the last one of this page.
/// </summary>
public sealed partial class ReviewGridViewModel : ViewModelBase
{
    /// <summary>
    /// The smallest tile width, in device-independent pixels.
    /// </summary>
    public const int MinTileSize = 120;

    /// <summary>
    /// The largest tile width.
    /// </summary>
    public const int MaxTileSize = 320;

    /// <summary>
    /// The step of the tile size slider.
    /// </summary>
    public const int TileSizeStep = 10;

    private readonly LongVideoQuestion? longVideos;
    private readonly ISender sender;
    private readonly ThumbnailLoader loader;
    private readonly Localizer localizer;
    private readonly ILogger logger;
    private readonly ReviewUndoStack? undo;
    private readonly IReviewGridDialog? dialog;
    private readonly List<ReviewQueuePosition?> pageStarts = [null];
    private ReviewQueueScope scope = ReviewQueueScope.Library;
    private ReviewQueueOrder order = ReviewQueueOrder.NewestImportFirst;
    private ReviewQueuePosition? snapshotLast;
    private int snapshotCount;
    private int generation;
    private bool restoring;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReviewGridViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the use cases.</param>
    /// <param name="loader">Loads thumbnails.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="logger">Logs what could not be loaded.</param>
    /// <param name="undo">The review undo stack shared with Single review, or <see langword="null"/> for none.</param>
    /// <param name="dialog">Asks the confirmation of Accept all on this page, or <see langword="null"/> for none (the action then does nothing).</param>
    /// <param name="longVideos">Asks about long videos before a re-analysis.</param>
    public ReviewGridViewModel(ISender sender, ThumbnailLoader loader, Localizer localizer, ILogger<ReviewGridViewModel>? logger = null, ReviewUndoStack? undo = null, IReviewGridDialog? dialog = null, LongVideoQuestion? longVideos = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.loader = loader;
        this.localizer = localizer;
        this.undo = undo;
        this.dialog = dialog;
        this.longVideos = longVideos;
        this.logger = logger ?? (ILogger)NullLogger.Instance;
        Tiles = [];
    }

    /// <summary>
    /// Gets the page sizes to choose from.
    /// </summary>
    public static IReadOnlyList<int> PageSizes { get; } = [50, 100, 200];

    /// <summary>
    /// Gets the tiles of the page, in queue order.
    /// </summary>
    public ObservableCollection<ReviewTileViewModel> Tiles { get; }

    /// <summary>
    /// Gets or sets the display scale of the window, which picks the thumbnail size to load.
    /// </summary>
    public double RenderScaling { get; set; } = 1;

    /// <summary>
    /// Gets the scope of the queue the grid shows.
    /// </summary>
    public ReviewQueueScope Scope => scope;

    /// <summary>
    /// Gets the order of the queue the grid shows.
    /// </summary>
    public ReviewQueueOrder Order => order;

    /// <summary>
    /// Gets a value indicating whether the grid is open (a library's queue is loaded or loading).
    /// </summary>
    [ObservableProperty]
    public partial bool IsActive { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a page is loading.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageDone), nameof(CanGoNext), nameof(CanGoPrevious))]
    public partial bool IsLoading { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the queue could not be read.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageDone))]
    public partial bool LoadFailed { get; private set; }

    /// <summary>
    /// Gets the zero-based number of the shown page.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText), nameof(ItemsText), nameof(PageControlsText), nameof(CanGoPrevious))]
    public partial int PageIndex { get; private set; }

    /// <summary>
    /// Gets or sets how many queue items a page holds: 50, 100 or 200.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText), nameof(ItemsText), nameof(PageControlsText))]
    public partial int PageSize { get; set; } = 100;

    /// <summary>
    /// Gets or sets the tile width, from <see cref="MinTileSize"/> to <see cref="MaxTileSize"/>.
    /// </summary>
    [ObservableProperty]
    public partial int TileSize { get; set; } = 200;

    /// <summary>
    /// Gets the number of items waiting for review in the scope when the page was read.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText), nameof(ItemsText), nameof(PageControlsText), nameof(CanReviewSkipped), nameof(ReviewSkippedText), nameof(IsCaughtUp))]
    public partial int TotalPending { get; private set; }

    /// <summary>
    /// Gets the number of the last page, from 1.
    /// </summary>
    public int PageCount => Math.Max(PageIndex + 1, (int)Math.Ceiling(TotalItems / (double)PageSize));

    /// <summary>
    /// Gets the "of 1,760" in the items text: the items waiting when the page was read, never fewer than the range shown.
    /// </summary>
    public int TotalItems => Math.Max(TotalPending, (PageIndex * PageSize) + snapshotCount);

    /// <summary>
    /// Gets the "Page 1 of 18" text.
    /// </summary>
    public string PageText => localizer.Format("ReviewGrid_Page", Format.Number(PageIndex + 1), Format.Number(PageCount));

    /// <summary>
    /// Gets the "Items 1–100 of 1,760" text. The range is the page as it was read, and the total counts the items that
    /// were waiting then.
    /// </summary>
    public string ItemsText => snapshotCount == 0
        ? string.Empty
        : localizer.Format(
            "ReviewGrid_Items",
            Format.Number((PageIndex * PageSize) + 1),
            Format.Number((PageIndex * PageSize) + snapshotCount),
            Format.Number(TotalItems));

    /// <summary>
    /// Gets the short "‹ 1/18 ›" text between the page buttons of narrow windows.
    /// </summary>
    public string PageControlsText => localizer.Format("ReviewGrid_PageShort", Format.Number(PageIndex + 1), Format.Number(PageCount));

    /// <summary>
    /// Gets the "100 per page" text of a page size.
    /// </summary>
    /// <param name="size">The page size.</param>
    /// <returns>The text.</returns>
    public string PageSizeText(int size) => localizer.Format("ReviewGrid_PerPage", Format.Number(size));

    /// <summary>
    /// Gets a value indicating whether the page has nothing left to decide (everything on it was acted on, or the queue is
    /// empty).
    /// </summary>
    public bool IsPageDone => IsActive && !IsLoading && !LoadFailed && Tiles.Count == 0;

    /// <summary>
    /// Gets a value indicating whether nothing waits for review any more.
    /// </summary>
    public bool IsCaughtUp => IsPageDone && TotalPending == 0;

    /// <summary>
    /// Gets a value indicating whether items are left behind on earlier pages (or skipped) that Review skipped items brings back.
    /// </summary>
    public bool CanReviewSkipped => IsPageDone && TotalPending > 0 && !CanGoNext;

    /// <summary>
    /// Gets the text of the Review skipped items button.
    /// </summary>
    public string ReviewSkippedText => localizer.Format("Single_ReviewSkipped", Format.Number(TotalPending));

    /// <summary>
    /// Gets a value indicating whether another page follows this one.
    /// </summary>
    public bool CanGoNext => IsActive && !IsLoading && snapshotCount >= PageSize && snapshotLast is not null;

    /// <summary>
    /// Gets a value indicating whether a page precedes this one.
    /// </summary>
    public bool CanGoPrevious => IsActive && !IsLoading && PageIndex > 0;

    /// <summary>
    /// Opens the grid on the first page of a queue, or on the page that starts after a place in it.
    /// </summary>
    /// <param name="queueScope">The scope of the queue.</param>
    /// <param name="queueOrder">The order of the queue.</param>
    /// <returns>A task that completes when the page is shown.</returns>
    public async Task OpenAsync(ReviewQueueScope queueScope, ReviewQueueOrder queueOrder)
    {
        ArgumentNullException.ThrowIfNull(queueScope);

        scope = queueScope;
        order = queueOrder;
        IsActive = true;
        PageIndex = 0;
        pageStarts.Clear();
        pageStarts.Add(null);
        await LoadPreferencesAsync();
        await LoadPageAsync();
    }

    /// <summary>
    /// Lets go of the page and its pictures.
    /// </summary>
    public void Deactivate()
    {
        generation++;
        IsActive = false;
        IsLoading = false;
        LoadFailed = false;
        ClearTiles();
        snapshotCount = 0;
        snapshotLast = null;
        PageIndex = 0;
        TotalPending = 0;
        ResetSelection();
    }

    /// <summary>
    /// Reads the shown page again from where it starts: what was acted on is gone, what was left is still there and what
    /// came back (an undo, a re-analysis) shows.
    /// </summary>
    /// <returns>A task that completes when the page is shown.</returns>
    public Task ReloadAsync() => IsActive ? LoadPageAsync() : Task.CompletedTask;

    /// <summary>
    /// Loads the thumbnails of the tiles on screen. Called by the view for a tile that appears.
    /// </summary>
    /// <param name="tile">The tile.</param>
    public void LoadThumbnail(ReviewTileViewModel tile)
    {
        ArgumentNullException.ThrowIfNull(tile);

        tile.Load(ThumbnailLoader.SizeFor(tile.Width, RenderScaling));
    }

    /// <summary>
    /// Brings the first page of the queue back, from the top (the Review skipped items button).
    /// </summary>
    /// <returns>A task that completes when the page is shown.</returns>
    [RelayCommand]
    public Task ReviewSkippedAsync()
    {
        PageIndex = 0;
        pageStarts.Clear();
        pageStarts.Add(null);
        return LoadPageAsync();
    }

    /// <summary>
    /// Shows the next page: the items after the last one of this page.
    /// </summary>
    /// <returns>A task that completes when the page is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanGoNext))]
    public Task NextPageAsync()
    {
        pageStarts.RemoveRange(PageIndex + 1, pageStarts.Count - PageIndex - 1);
        pageStarts.Add(snapshotLast);
        PageIndex++;
        return LoadPageAsync();
    }

    /// <summary>
    /// Shows the previous page.
    /// </summary>
    /// <returns>A task that completes when the page is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    public Task PreviousPageAsync()
    {
        PageIndex--;
        return LoadPageAsync();
    }

    /// <summary>
    /// Makes the tiles larger or smaller.
    /// </summary>
    /// <param name="delta">The change in tile widths.</param>
    public void ResizeTiles(int delta) => TileSize = SnapTileSize(TileSize + delta);

    partial void OnTileSizeChanged(int value)
    {
        var snapped = SnapTileSize(value);
        if (snapped != value)
        {
            TileSize = snapped;
            return;
        }

        foreach (var tile in Tiles)
        {
            tile.Width = snapped;
            if (tile.Thumbnail is not null)
            {
                LoadThumbnail(tile);
            }
        }

        SavePreferences();
    }

    partial void OnPageSizeChanged(int value)
    {
        if (restoring)
        {
            return;
        }

        SavePreferences();
        if (IsActive)
        {
            // A new page size starts the pages over from the top, so the numbers stay consistent.
            PageIndex = 0;
            pageStarts.Clear();
            pageStarts.Add(null);
            _ = LoadPageAsync();
        }
    }

    partial void OnIsLoadingChanged(bool value)
    {
        NextPageCommand.NotifyCanExecuteChanged();
        PreviousPageCommand.NotifyCanExecuteChanged();
        OnActionStateChanged();
    }

    private static int SnapTileSize(double size) =>
        (int)Math.Clamp(Math.Round(size / TileSizeStep) * TileSizeStep, MinTileSize, MaxTileSize);

    private async Task LoadPreferencesAsync()
    {
        try
        {
            if (await sender.Send(new GetReviewGridPreferencesQuery()) is { } preferences)
            {
                restoring = true;
                try
                {
                    PageSize = PageSizes.Contains(preferences.PageSize) ? preferences.PageSize : 100;
                    TileSize = SnapTileSize(preferences.TileSize);
                }
                finally
                {
                    restoring = false;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
        }
    }

    private void SavePreferences()
    {
        if (restoring || !IsActive)
        {
            return;
        }

        _ = SavePreferencesAsync(new ReviewGridPreferences(PageSize, TileSize));
    }

    private async Task SavePreferencesAsync(ReviewGridPreferences preferences)
    {
        try
        {
            await sender.Send(new SetReviewGridPreferencesCommand(preferences));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
        }
    }

    private async Task LoadPageAsync()
    {
        var current = ++generation;
        IsLoading = true;
        LoadFailed = false;
        var after = pageStarts[PageIndex];
        try
        {
            var progress = sender.Send(new GetReviewProgressQuery(scope));
            var positions = await sender.Send(new GetReviewQueuePageQuery(scope, order, after, PageSize));
            var data = positions.Count == 0 ? [] : await sender.Send(new GetReviewTilesQuery([.. positions.Select(position => position.ItemId)]));
            var pending = (await progress).Pending;
            if (current != generation)
            {
                return;
            }

            ClearTiles();
            ResetSelection();
            var byItem = data.ToDictionary(tile => tile.Summary.Id);
            ReviewQueuePosition? before = after;
            foreach (var position in positions)
            {
                if (byItem.TryGetValue(position.ItemId, out var tile))
                {
                    Tiles.Add(new ReviewTileViewModel(tile, position, before, loader, localizer, TileSize));
                }

                before = position;
            }

            snapshotCount = positions.Count;
            snapshotLast = positions.Count > 0 ? positions[^1] : null;
            TotalPending = pending;
            OnTilesChanged();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
            if (current == generation)
            {
                LoadFailed = true;
            }
        }
        finally
        {
            if (current == generation)
            {
                IsLoading = false;
                OnTilesChanged();
            }
        }
    }

    private void ClearTiles()
    {
        foreach (var tile in Tiles)
        {
            tile.Clear();
        }

        Tiles.Clear();
    }

    private void OnTilesChanged()
    {
        OnPropertyChanged(nameof(IsPageDone));
        OnPropertyChanged(nameof(IsCaughtUp));
        OnPropertyChanged(nameof(CanReviewSkipped));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(ItemsText));
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(PageControlsText));
        NextPageCommand.NotifyCanExecuteChanged();
        PreviousPageCommand.NotifyCanExecuteChanged();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the review grid")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}

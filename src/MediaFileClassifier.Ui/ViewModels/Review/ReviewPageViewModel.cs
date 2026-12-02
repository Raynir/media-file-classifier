using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Libraries.GetIndexedFolders;
using MediaFileClassifier.UseCases.Review.GetReviewProgress;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// The Review page (E08-S01-T04, D622): the progress of the review queue, the scope and the order. It fills the main
/// content area in place of the media browser. The queue's content (tiles, single-item review) comes with E08-S02 and
/// E08-S04.
/// </summary>
public sealed partial class ReviewPageViewModel : ViewModelBase
{
    private static readonly TimeSpan RefreshDelay = TimeSpan.FromSeconds(1);

    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly Localizer localizer;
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
    public ReviewPageViewModel(ISender sender, ILibrarySession session, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.session = session;
        this.localizer = localizer;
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
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(HasWork), nameof(IsCaughtUp), nameof(IsNothingAnalysed), nameof(IsScopeEmpty), nameof(LeftText), nameof(ProgressText), nameof(ProgressPercent), nameof(ProgressLabel))]
    public partial ReviewProgress? Progress { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the first figures are still loading.
    /// </summary>
    public bool IsLoading => Progress is null;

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
    /// Loads the page and starts following the library. Call it when the page is shown.
    /// </summary>
    /// <returns>A task that completes when the figures are loaded.</returns>
    public Task ActivateAsync()
    {
        Watch();
        return LoadScopesAsync();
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
        Progress = null;
        ScopeOptions.Clear();
        ScopeOptions.Add(WholeLibrary);
        SelectedScope = WholeLibrary;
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
        var progress = await sender.Send(new GetReviewProgressQuery(scope));
        if (current == generation && Equals(scope, SelectedScope?.Scope))
        {
            Progress = progress;
        }
    }

    partial void OnSelectedScopeChanged(ReviewScopeOption? value)
    {
        OnPropertyChanged(nameof(IsCaughtUp));
        OnPropertyChanged(nameof(IsNothingAnalysed));
        OnPropertyChanged(nameof(IsScopeEmpty));
        if (value is not null && watched is not null)
        {
            Progress = null;
            _ = RefreshAsync();
        }
    }

    private async Task LoadScopesAsync()
    {
        var current = generation;
        var folders = await sender.Send(new GetIndexedFoldersQuery());
        if (current != generation)
        {
            return;
        }

        var selected = SelectedScope;
        ScopeOptions.Clear();
        ScopeOptions.Add(WholeLibrary);
        foreach (var summary in folders)
        {
            ScopeOptions.Add(new ReviewScopeOption(
                ReviewQueueScope.Folder(summary.Folder.Id),
                localizer.Format("Review_Scope_Folder", FolderName(summary.Folder.DisplayPath))));
        }

        SelectedScope = ScopeOptions.FirstOrDefault(option => Equals(option.Scope, selected?.Scope)) ?? WholeLibrary;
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
    private void OnItemsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RequestRefresh);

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
        await Task.Delay(RefreshDelay);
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

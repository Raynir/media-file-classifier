using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Review.ReanalyzeItems;
using MediaFileClassifier.UseCases.Review.ReviewItems;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// The review actions of the grid (E08-S04-T02): Accept, Reject and Re-analyze on the selection, Accept all on the page,
/// and Undo, with the confirmations of D419 (an inline question above 20 items, a dialog for the whole page).
/// </summary>
public sealed partial class ReviewGridViewModel
{
    /// <summary>
    /// The number of items above which an action on a selection asks first (E08-S04 spec, D419).
    /// </summary>
    public const int ConfirmAbove = 20;

    private CancellationTokenSource? actionCancellation;

    /// <summary>
    /// Gets a value indicating whether an action is running.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct), nameof(CanAccept), nameof(CanAcceptPage), nameof(CanUndo), nameof(IsAsking))]
    public partial bool IsActing { get; private set; }

    /// <summary>
    /// Gets the "12 of 40" text while a large action runs, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ActionProgressText { get; private set; }

    /// <summary>
    /// Gets what the last action could not do, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ActionError { get; private set; }

    /// <summary>
    /// Gets the action waiting for its inline confirmation, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking), nameof(IsNotAsking), nameof(AskQuestion), nameof(AskConfirmText), nameof(CanAct), nameof(CanAccept))]
    public partial ReviewUndoAction? PendingAction { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the selection bar asks to confirm an action.
    /// </summary>
    public bool IsAsking => PendingAction is not null && !IsActing;

    /// <summary>
    /// Gets a value indicating whether the selection bar shows its buttons.
    /// </summary>
    public bool IsNotAsking => PendingAction is null;

    /// <summary>
    /// Gets the "Accept 35 items?" question of the inline confirmation.
    /// </summary>
    public string AskQuestion => PendingAction is { } action
        ? localizer.Format(QuestionKey(action), Format.Number(PendingCount))
        : string.Empty;

    /// <summary>
    /// Gets the "Accept 35" text of the confirming button.
    /// </summary>
    public string AskConfirmText => PendingAction is { } action
        ? localizer.Format(ButtonKey(action), Format.Number(PendingCount))
        : string.Empty;

    /// <summary>
    /// Gets a value indicating whether Reject and Re-analyze can run on the selection.
    /// </summary>
    public bool CanAct => !IsActing && PendingAction is null && Targets().Count > 0;

    /// <summary>
    /// Gets a value indicating whether Accept can run: something is selected and at least one of it is available.
    /// </summary>
    public bool CanAccept => !IsActing && PendingAction is null && AcceptTargets().Count > 0;

    /// <summary>
    /// Gets the reason Accept is disabled, or <see langword="null"/>.
    /// </summary>
    public string? AcceptDisabledReason => HasSelection && AcceptTargets().Count == 0 ? localizer.Get("ReviewGrid_OfflineTile") : null;

    /// <summary>
    /// Gets a value indicating whether Accept all on this page can run.
    /// </summary>
    public bool CanAcceptPage => IsActive && !IsLoading && !IsActing && Tiles.Any(tile => !tile.IsOffline);

    /// <summary>
    /// Gets a value indicating whether the last review action can be undone.
    /// </summary>
    public bool CanUndo => !IsActing && undo?.Last is not null;

    /// <summary>
    /// Gets the "Accepted 12 · Undo" text of the last action on the stack (also the ones taken in Single review), or <see langword="null"/>.
    /// </summary>
    public string? UndoText => undo?.Last is { } entry
        ? localizer.Format(
            entry.Action switch
            {
                ReviewUndoAction.Accept => "ReviewGrid_Accepted",
                ReviewUndoAction.Reject => "ReviewGrid_Rejected",
                ReviewUndoAction.Reanalyze => "ReviewGrid_Reanalyzing",
                ReviewUndoAction.Edit => "ReviewGrid_Edited",
                _ => "ReviewGrid_Skipped",
            },
            Format.Number(entry.ItemIds.Count))
        : null;

    private int PendingCount { get; set; }

    /// <summary>
    /// Accepts the selected tiles (or the focused one when nothing is selected); offline ones are left out.
    /// </summary>
    /// <returns>A task that completes when the action is done.</returns>
    [RelayCommand]
    public Task AcceptAsync() => StartAsync(ReviewUndoAction.Accept, AcceptTargets());

    /// <summary>
    /// Rejects the selected tiles (or the focused one).
    /// </summary>
    /// <returns>A task that completes when the action is done.</returns>
    [RelayCommand]
    public Task RejectAsync() => StartAsync(ReviewUndoAction.Reject, Targets());

    /// <summary>
    /// Re-analyzes the selected tiles (or the focused one).
    /// </summary>
    /// <returns>A task that completes when the action is done.</returns>
    [RelayCommand]
    public Task ReanalyzeAsync() => StartAsync(ReviewUndoAction.Reanalyze, Targets());

    /// <summary>
    /// Accepts every available tile of the page after asking (the header button).
    /// </summary>
    /// <returns>A task that completes when the action is done.</returns>
    [RelayCommand]
    public async Task AcceptPageAsync()
    {
        if (!CanAcceptPage)
        {
            return;
        }

        var targets = Tiles.Where(tile => !tile.IsOffline).ToList();
        var left = Tiles.Count - targets.Count;
        if (dialog is null || !await dialog.AskAsync(new AcceptPageConfirmationViewModel(targets.Count, left, localizer)))
        {
            return;
        }

        // The page may have been read again while the dialog was open: act only on what the user was asked about.
        var current = Tiles.Where(tile => !tile.IsOffline).ToList();
        if (!CanAcceptPage || current.Count != targets.Count || !current.SequenceEqual(targets))
        {
            return;
        }

        await RunAsync(ReviewUndoAction.Accept, targets);
    }

    /// <summary>
    /// Runs the action that waits for its inline confirmation.
    /// </summary>
    /// <returns>A task that completes when the action is done.</returns>
    [RelayCommand]
    public async Task ConfirmPendingAsync()
    {
        if (PendingAction is not { } action)
        {
            return;
        }

        var targets = action == ReviewUndoAction.Accept ? AcceptTargets() : Targets();
        PendingAction = null;
        await RunAsync(action, targets);
    }

    /// <summary>
    /// Drops the inline confirmation.
    /// </summary>
    [RelayCommand]
    public void CancelPending()
    {
        PendingAction = null;
        PendingCount = 0;
        OnActionStateChanged();
    }

    /// <summary>
    /// Stops a running action; what was done stays done.
    /// </summary>
    [RelayCommand]
    public void Stop() => actionCancellation?.Cancel();

    /// <summary>
    /// Takes back the last review action and shows the page again.
    /// </summary>
    /// <returns>A task that completes when the page is shown.</returns>
    [RelayCommand]
    public async Task UndoAsync()
    {
        if (!CanUndo || sender is null)
        {
            return;
        }

        IsActing = true;
        ActionError = null;
        try
        {
            await sender.Send(new UndoReviewActionCommand());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogActionFailed(logger, ex);
            ActionError = localizer.Get("Single_SaveFailed");
        }
        finally
        {
            IsActing = false;
        }

        await ReloadAsync();
        OnActionStateChanged();
    }

    partial void OnSelectionChanged()
    {
        if (PendingAction is not null)
        {
            PendingAction = null;
        }

        OnActionStateChanged();
    }

    private static string QuestionKey(ReviewUndoAction action) => action switch
    {
        ReviewUndoAction.Reject => "ReviewGrid_RejectQuestion",
        ReviewUndoAction.Reanalyze => "ReviewGrid_ReanalyzeQuestion",
        _ => "ReviewGrid_AcceptQuestion",
    };

    private static string ButtonKey(ReviewUndoAction action) => action switch
    {
        ReviewUndoAction.Reject => "ReviewGrid_RejectCount",
        ReviewUndoAction.Reanalyze => "ReviewGrid_ReanalyzeCount",
        _ => "ReviewGrid_AcceptCount",
    };

    // The selected tiles, or the focused one when nothing is selected (the letter keys).
    private List<ReviewTileViewModel> Targets()
    {
        var selected = Tiles.Where(tile => tile.IsSelected).ToList();
        return selected.Count > 0 || FocusedTile is null || !Tiles.Contains(FocusedTile) ? selected : [FocusedTile];
    }

    private List<ReviewTileViewModel> AcceptTargets() => Targets().Where(tile => !tile.IsOffline).ToList();

    private async Task StartAsync(ReviewUndoAction action, List<ReviewTileViewModel> targets)
    {
        if (IsActing || targets.Count == 0 || PendingAction is not null)
        {
            return;
        }

        if (targets.Count > ConfirmAbove)
        {
            PendingCount = targets.Count;
            PendingAction = action;
            OnActionStateChanged();
            return;
        }

        await RunAsync(action, targets);
    }

    private async Task RunAsync(ReviewUndoAction action, List<ReviewTileViewModel> targets)
    {
        if (IsActing || targets.Count == 0)
        {
            return;
        }

        var ids = targets.Select(tile => tile.Id).ToList();
        using var cancellation = new CancellationTokenSource();
        actionCancellation = cancellation;
        IsActing = true;
        ActionError = null;
        ActionProgressText = null;
        IReadOnlyCollection<Id<MediaItem>> done = [];
        var cancelled = false;
        try
        {
            if (action == ReviewUndoAction.Reanalyze)
            {
                var answer = longVideos is null ? null : await longVideos.AskForItemsAsync(ids);
                if (answer is { Confirmed: false })
                {
                    return;
                }

                var result = await sender.Send(new ReanalyzeItemsCommand(ids) { ReduceLongVideos = answer?.Reduce ?? false }, cancellation.Token);
                if (result.JobId is null)
                {
                    ActionError = localizer.Get("Single_SaveFailed");
                }
                else
                {
                    done = result.ItemIds;
                }
            }
            else
            {
                var progress = new Progress<int>(count => ActionProgressText = localizer.Format("ReviewGrid_ActionProgress", Format.Number(count), Format.Number(ids.Count)));
                var result = await sender.Send(new ReviewItemsCommand(ids, action == ReviewUndoAction.Accept ? ReviewAction.Accept : ReviewAction.Reject, progress), cancellation.Token);
                if (result.Error is not null)
                {
                    ActionError = localizer.Get("Single_SaveFailed");
                }

                // Items decided before a failure are gone from the queue too.
                done = result.ReviewedItemIds;
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            LogActionFailed(logger, ex);
            ActionError = localizer.Get("Single_SaveFailed");
        }
        finally
        {
            actionCancellation = null;
            IsActing = false;
            ActionProgressText = null;
        }

        if (cancelled)
        {
            // What was done before the stop stays done; the page is read again to show what is left.
            await ReloadAsync();
        }
        else
        {
            RemoveTiles(done);
        }

        OnActionStateChanged();
    }

    // Takes the acted-on tiles off the page. The page isn't refilled (D634), so what is left is what wasn't decided.
    private void RemoveTiles(IReadOnlyCollection<Id<MediaItem>> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        var gone = ids.ToHashSet();
        var focusIndex = FocusedTile is { } focused ? Tiles.IndexOf(focused) : -1;
        var removed = 0;
        for (var index = Tiles.Count - 1; index >= 0; index--)
        {
            if (gone.Contains(Tiles[index].Id))
            {
                Tiles[index].Clear();
                Tiles.RemoveAt(index);
                removed++;
            }
        }

        TotalPending = Math.Max(0, TotalPending - removed);
        var keep = FocusedTile is { } current && Tiles.Contains(current) ? current : null;
        if (keep is null && Tiles.Count > 0 && focusIndex >= 0)
        {
            keep = Tiles[Math.Min(focusIndex, Tiles.Count - 1)];
        }

        FocusedTile = null;
        Focus(keep);
        anchor = keep is null ? -1 : Tiles.IndexOf(keep);
        UpdateSelection();
        OnTilesChanged();
    }

    private void OnActionStateChanged()
    {
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(CanAccept));
        OnPropertyChanged(nameof(AcceptDisabledReason));
        OnPropertyChanged(nameof(CanAcceptPage));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(UndoText));
        OnPropertyChanged(nameof(IsAsking));
        OnPropertyChanged(nameof(IsNotAsking));
        OnPropertyChanged(nameof(AskQuestion));
        OnPropertyChanged(nameof(AskConfirmText));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A review grid action failed")]
    private static partial void LogActionFailed(ILogger logger, Exception exception);
}

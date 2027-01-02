using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Review.GetSuggestionQueue;
using MediaFileClassifier.UseCases.Review.ResolveSuggestions;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// The New suggestions queue (E08-S06-T04, DNEW-B6): the comparison steps through every item with a pending suggestion
/// or a staged run ("Suggestions · 1 of 4", ‹ ›, Skip), Apply moves on once the item has nothing left to decide, and the
/// header's bulk actions settle the whole queue.
/// </summary>
public sealed partial class RunComparisonViewModel
{
    /// <summary>
    /// The number of items above which a bulk action shows its progress with Stop.
    /// </summary>
    internal const int LargeBulkThreshold = 500;

    private List<Id<MediaItem>> queue = [];
    private List<Id<MediaItem>> stagedItems = [];
    private CancellationTokenSource? bulk;

    /// <summary>
    /// Gets a value indicating whether the comparison steps through the New suggestions queue.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsQueueBar))]
    public partial bool IsQueue { get; private set; }

    /// <summary>
    /// Gets the shown item's place in the queue, from 0.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueText))]
    [NotifyCanExecuteChangedFor(nameof(PreviousItemCommand), nameof(SkipCommand))]
    public partial int QueueIndex { get; private set; }

    /// <summary>
    /// Gets the number of items in the queue.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueText), nameof(HasQueueItems))]
    [NotifyCanExecuteChangedFor(nameof(PreviousItemCommand), nameof(SkipCommand), nameof(AcceptAllSuggestionsCommand), nameof(DismissAllSuggestionsCommand))]
    public partial int QueueCount { get; private set; }

    /// <summary>
    /// Gets the number of queued items with a staged run; Approve all… and Discard all… show while there are any.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStagedItems))]
    [NotifyCanExecuteChangedFor(nameof(ApproveAllStagedCommand), nameof(DiscardAllStagedCommand))]
    public partial int StagedCount { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a bulk action is running.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(AcceptAllSuggestionsCommand),
        nameof(DismissAllSuggestionsCommand),
        nameof(ApproveAllStagedCommand),
        nameof(DiscardAllStagedCommand),
        nameof(PreviousItemCommand),
        nameof(SkipCommand))]
    [NotifyPropertyChangedFor(nameof(ShowsQueueBar))]
    public partial bool IsBulkRunning { get; private set; }

    /// <summary>
    /// Gets the progress of a large bulk action, e.g. "Applying 300 of 1,240 items…", or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? BulkProgressText { get; private set; }

    /// <summary>
    /// Gets what the last bulk action left to say (stopped or failed), or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsQueueBar))]
    public partial string? BulkMessage { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the queue was read and holds nothing: the page is then a centred title and
    /// text, with no preview and no queue bar (F1, MFC-1260).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsMessage), nameof(ShowsQueueBar))]
    public partial bool IsQueueEmpty { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the page's message line is shown; an empty queue says it in the centre instead.
    /// </summary>
    public bool ShowsMessage => Message is not null && !IsQueueEmpty;

    /// <summary>
    /// Gets a value indicating whether the queue bar is shown: not for an empty queue, unless a bulk action left
    /// something to say.
    /// </summary>
    public bool ShowsQueueBar => IsQueue && (!IsQueueEmpty || IsBulkRunning || BulkMessage is not null);

    /// <summary>
    /// Gets the queue line, e.g. "Suggestions · 1 of 4".
    /// </summary>
    public string QueueText => QueueCount == 0
        ? localizer.Get("Navigation_NewSuggestions")
        : localizer.Format("Compare_QueueTitle", Format.Number(QueueIndex + 1), Format.Number(QueueCount));

    /// <summary>
    /// Gets a value indicating whether the queue has items.
    /// </summary>
    public bool HasQueueItems => QueueCount > 0;

    /// <summary>
    /// Gets a value indicating whether some queued item has a staged run.
    /// </summary>
    public bool HasStagedItems => StagedCount > 0;

    /// <summary>
    /// Opens the New suggestions queue at its first item.
    /// </summary>
    /// <param name="onClose">What closing the comparison does, e.g. bring the browser back.</param>
    /// <returns>A task that completes when the first item is shown.</returns>
    public Task OpenQueueAsync(Action onClose)
    {
        ArgumentNullException.ThrowIfNull(onClose);

        close = onClose;
        IsQueue = true;
        QueueIndex = 0;
        guardRegistration ??= guard?.Register(new PendingChoices(this));
        return Loading = ReloadQueueAsync(null);
    }

    /// <summary>
    /// Reads the queue again, e.g. when a job added items, and stays on the item shown. Nothing happens while a bulk
    /// action runs (it reloads when done) or while choices on the item aren't applied, so none are lost.
    /// </summary>
    /// <returns>A task that completes when the queue is read.</returns>
    public Task RefreshQueueAsync() =>
        !IsQueue || disposed || IsBulkRunning || HasPendingChoices ? Task.CompletedTask : Loading = ReloadQueueAsync(ItemId);

    // Reads the queue again and shows the item asked for, or the one at the same place when it left the queue.
    private async Task ReloadQueueAsync(Id<MediaItem>? show)
    {
        SuggestionQueue read;
        try
        {
            read = await sender.Send(new GetSuggestionQueueQuery());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
            IsQueueEmpty = false;
            Message = localizer.Get("Compare_LoadFailed");
            return;
        }

        if (disposed)
        {
            return;
        }

        IsQueueEmpty = read.Items.Count == 0;
        queue = [.. read.Items];
        stagedItems = [.. read.StagedItems];
        StagedCount = stagedItems.Count;
        if (queue.Count == 0)
        {
            QueueCount = 0;
            QueueIndex = 0;
            ItemId = null;
            fileName = string.Empty;
            Title = localizer.Get("Navigation_NewSuggestions");
            Show(null);
            Message = localizer.Get("Compare_QueueEmpty");
            SetPreview(null);
            return;
        }

        var index = show is { } id ? queue.IndexOf(id) : -1;
        QueueCount = queue.Count;
        await GoToAsync(index >= 0 ? index : Math.Min(QueueIndex, queue.Count - 1));
    }

    private Task GoToAsync(int index)
    {
        QueueIndex = index;
        ItemId = queue[index];
        settledTags.Clear();
        return LoadAsync(queue[index]);
    }

    // Apply left nothing to decide on this item: the queue moves on to the next one, which takes this one's place once
    // the item has left the queue.
    private async Task AdvanceAsync()
    {
        var next = QueueIndex + 1 < queue.Count ? queue[QueueIndex + 1] : (Id<MediaItem>?)null;
        await ReloadQueueAsync(next);
    }

    /// <summary>
    /// Shows the previous item in the queue (←); unapplied choices ask Save / Discard / Stay first.
    /// </summary>
    /// <returns>A task that completes when the item is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private async Task PreviousItemAsync()
    {
        if (CanGoPrevious() && await ConfirmLeaveAsync())
        {
            await (Loading = GoToAsync(QueueIndex - 1));
        }
    }

    private bool CanGoPrevious() => IsQueue && QueueIndex > 0 && !IsBulkRunning;

    /// <summary>
    /// Moves on to the next item without changes (S, →), as in review; unapplied choices ask Save / Discard / Stay first.
    /// </summary>
    /// <returns>A task that completes when the item is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanSkip))]
    private async Task SkipAsync()
    {
        if (CanSkip() && await ConfirmLeaveAsync())
        {
            await (Loading = GoToAsync(QueueIndex + 1));
        }
    }

    private bool CanSkip() => IsQueue && QueueIndex + 1 < QueueCount && !IsBulkRunning;

    /// <summary>
    /// Accept all new suggestions…: after a confirmation with the item count, every queued item takes the new AI results.
    /// </summary>
    /// <returns>A task that completes when the action is done.</returns>
    [RelayCommand(CanExecute = nameof(CanRunOnQueue))]
    private Task AcceptAllSuggestionsAsync() => RunBulkAsync(SuggestionBulkAction.AcceptAll, queue);

    /// <summary>
    /// Dismiss all…: after a confirmation with the item count, every queued item keeps its current values.
    /// </summary>
    /// <returns>A task that completes when the action is done.</returns>
    [RelayCommand(CanExecute = nameof(CanRunOnQueue))]
    private Task DismissAllSuggestionsAsync() => RunBulkAsync(SuggestionBulkAction.DismissAll, queue);

    private bool CanRunOnQueue() => IsQueue && QueueCount > 0 && !IsBulkRunning;

    /// <summary>
    /// Approve all…: after a confirmation with the item count, every staged run is applied like a normal run (DNEW-B3).
    /// </summary>
    /// <returns>A task that completes when the action is done.</returns>
    [RelayCommand(CanExecute = nameof(CanRunOnStaged))]
    private Task ApproveAllStagedAsync() => RunBulkAsync(SuggestionBulkAction.ApproveStaged, stagedItems);

    /// <summary>
    /// Discard all…: after a confirmation with the item count, every staged run is deleted and nothing changes.
    /// </summary>
    /// <returns>A task that completes when the action is done.</returns>
    [RelayCommand(CanExecute = nameof(CanRunOnStaged))]
    private Task DiscardAllStagedAsync() => RunBulkAsync(SuggestionBulkAction.DiscardStaged, stagedItems);

    private bool CanRunOnStaged() => IsQueue && StagedCount > 0 && !IsBulkRunning;

    /// <summary>
    /// Stops a running bulk action after the batch it is writing. Items written already stay written.
    /// </summary>
    [RelayCommand]
    private void StopBulk() => bulk?.Cancel();

    private async Task RunBulkAsync(SuggestionBulkAction action, IReadOnlyList<Id<MediaItem>> items)
    {
        var ids = items.ToList();
        if (ids.Count == 0 || IsBulkRunning)
        {
            return;
        }

        var count = Format.Number(ids.Count);
        var (message, confirm) = action switch
        {
            SuggestionBulkAction.AcceptAll => (localizer.Plural("Compare_AcceptAllSuggestions_Confirm", ids.Count, count), localizer.Format("Compare_AcceptAllSuggestions_Button", count)),
            SuggestionBulkAction.DismissAll => (localizer.Plural("Compare_DismissAll_Confirm", ids.Count, count), localizer.Format("Compare_DismissAll_Button", count)),
            SuggestionBulkAction.ApproveStaged => (localizer.Plural("Compare_ApproveAllStaged_Confirm", ids.Count, count), localizer.Format("Compare_ApproveAllStaged_Button", count)),
            _ => (localizer.Plural("Compare_DiscardAllStaged_Confirm", ids.Count, count), localizer.Format("Compare_DiscardAllStaged_Button", count)),
        };
        // The action is confirmed first, so Cancel leaves the choices on the item as they are.
        if ((dialogs is not null && !await dialogs.ConfirmAsync(message, confirm, localizer.Get("Compare_Cancel"))) || !await ConfirmLeaveAsync())
        {
            return;
        }

        DiscardChoices();
        IsBulkRunning = true;
        BulkMessage = null;
        var stop = new CancellationTokenSource();
        bulk = stop;
        Progress<int>? progress = null;
        if (ids.Count > LargeBulkThreshold)
        {
            BulkProgressText = localizer.Plural("Compare_BulkProgress", ids.Count, Format.Number(0), count);
            var shown = new Progress<int>(handled => BulkProgressText = localizer.Plural("Compare_BulkProgress", ids.Count, Format.Number(handled), count));
            progress = shown;
        }

        try
        {
            var result = await sender.Send(new ResolveSuggestionsCommand(ids, action, progress is null ? null : new EveryHundred(progress, ids.Count)), stop.Token);
            if (result.Error is { } error)
            {
                BulkMessage = localizer.Format("Editor_Error_" + error.Code, error.Limit ?? 0, error.Tag ?? string.Empty);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user, or because its library closes.
            BulkMessage = localizer.Get("Compare_BulkStopped");
        }
        catch (Exception ex)
        {
            LogBulkFailed(logger, ex);
            BulkMessage = localizer.Get("Compare_BulkFailed");
        }
        finally
        {
            bulk = null;
            stop.Dispose();
            BulkProgressText = null;
            IsBulkRunning = false;
        }

        if (!disposed)
        {
            await (Loading = ReloadQueueAsync(ItemId));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't resolve the suggestions in bulk")]
    private static partial void LogBulkFailed(ILogger logger, Exception exception);

    // Passes on every 100th item handled (and the last), so a large action doesn't post one update per item to the UI.
    private sealed class EveryHundred(IProgress<int> inner, int total) : IProgress<int>
    {
        public void Report(int value)
        {
            if (value % 100 == 0 || value == total)
            {
                inner.Report(value);
            }
        }
    }
}

using System.Diagnostics;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.CustomFields;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;
using MediaFileClassifier.UseCases.Review.GetReviewProgress;
using MediaFileClassifier.UseCases.Review.GetReviewQueuePage;
using MediaFileClassifier.UseCases.Review.ReanalyzeItems;
using MediaFileClassifier.UseCases.Review.ReviewItems;
using MediaFileClassifier.UseCases.Review.SkipReviewItem;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// What the user decided on an item in this review session.
/// </summary>
public enum ReviewDecision
{
    /// <summary>Nothing yet.</summary>
    None,

    /// <summary>Accepted.</summary>
    Accepted,

    /// <summary>Saved after editing.</summary>
    Edited,

    /// <summary>Rejected.</summary>
    Rejected,

    /// <summary>Skipped: the item is still waiting in the queue.</summary>
    Skipped,
}

/// <summary>
/// Single-item review (E08-S02, D627 to D629): one item at a time from the review queue with a large preview, the AI
/// result pane and the action bar, with Accept, Edit, Skip, Re-analyze, Reject and Undo.
/// </summary>
public sealed partial class SingleReviewViewModel : ViewModelBase, IBrowserPage, IDisposable
{
    /// <summary>
    /// The number of upcoming items that are prepared (D021, E08-S02-T04).
    /// </summary>
    internal const int PreparedAhead = 3;

    private readonly LongVideoQuestion? longVideos;
    private readonly ISender sender;
    private readonly PreviewLoader previews;
    private readonly Localizer localizer;
    private readonly UnsavedChangesGuard? guard;
    private readonly ILogger logger;
    private readonly List<Entry> history = [];
    private List<ReviewQueuePosition> ahead = [];
    private ReviewQueueScope scope = ReviewQueueScope.Library;
    private ReviewQueueOrder order = ReviewQueueOrder.NewestImportFirst;
    private Action? close;
    private int cursor = -1;
    private int generation;
    private bool leavingItem;
    private IDisposable? guardRegistration;

    /// <summary>
    /// Initializes a new instance of the <see cref="SingleReviewViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the use cases.</param>
    /// <param name="previews">Loads thumbnails and the screen-sized image.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="guard">Asks Save / Discard / Stay when staged edits would be lost (D407).</param>
    /// <param name="video">The video player of the preview, or <see langword="null"/>.</param>
    /// <param name="strip">The keyframe strip under videos, or <see langword="null"/>.</param>
    /// <param name="logger">Logs what could not be loaded.</param>
    /// <param name="commands">The command registry, refreshed as the state changes so the shortcuts follow it, or <see langword="null"/>.</param>
    /// <param name="settings">Remembers whether the "My fields" section is open.</param>
    /// <param name="longVideos">Asks about long videos before a re-analysis.</param>
    public SingleReviewViewModel(
        ISender sender,
        PreviewLoader previews,
        Localizer localizer,
        UnsavedChangesGuard? guard = null,
        VideoPlayerViewModel? video = null,
        KeyframeStripViewModel? strip = null,
        ILogger<SingleReviewViewModel>? logger = null,
        CommandRegistry? commands = null,
        ISettingsService? settings = null,
        LongVideoQuestion? longVideos = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.previews = previews;
        this.localizer = localizer;
        this.guard = guard;
        this.longVideos = longVideos;
        this.logger = logger ?? (ILogger)NullLogger.Instance;
        Video = video;
        Strip = strip;
        Editor = new MetadataEditorViewModel(sender, localizer, logger);
        Editor.Saved += OnEditorSaved;
        Editor.CustomFields.Connect(settings, commands is not null && commands.TryGet(CustomFieldCommands.CustomFields, out var manage)
            ? manage.ExecuteAsync
            : null);
        Title = localizer.Get("Review_Title");
        if (commands is not null)
        {
            // The shortcuts apply only while Single review is open and the action fits, so they follow its state.
            PropertyChanged += (_, _) => UiDispatch.Post(commands.Refresh);
        }
    }

    /// <summary>
    /// Raised when the view should focus the editor (Edit was chosen).
    /// </summary>
    public event EventHandler? EditStarted;

    /// <summary>
    /// Raised when the view should toggle the preview between Fit and 1:1.
    /// </summary>
    public event EventHandler? ZoomToggleRequested;

    /// <summary>
    /// Gets the editor the pane swaps to (E07-S02, D019).
    /// </summary>
    public MetadataEditorViewModel Editor { get; }

    /// <summary>
    /// Gets the video player of the preview.
    /// </summary>
    public VideoPlayerViewModel? Video { get; }

    /// <summary>
    /// Gets the keyframe strip under a video.
    /// </summary>
    public KeyframeStripViewModel? Strip { get; }

    /// <summary>
    /// Gets the scope title, e.g. "Pending review".
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// Gets or sets the longest edge, in pixels, the screen-sized image is decoded to.
    /// </summary>
    public int ScreenPixels { get; set; } = 2560;

    /// <summary>
    /// Gets a value indicating whether Single review is open.
    /// </summary>
    [ObservableProperty]
    public partial bool IsActive { get; private set; }

    /// <summary>
    /// Gets the shown item, or <see langword="null"/> at the end of the queue or while the first item loads.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItem), nameof(PositionText), nameof(Heading), nameof(Subheading), nameof(ReviewedLine), nameof(IsAiRejected), nameof(IsOffline))]
    public partial ItemDetails? Item { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the first item or a step is still loading.
    /// </summary>
    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the queue could not be read.
    /// </summary>
    [ObservableProperty]
    public partial bool LoadFailed { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the queue has run out (the end-of-queue screen).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItem), nameof(CanReviewSkipped), nameof(ReviewSkippedText), nameof(EndCounts), nameof(IsAllCaughtUp))]
    public partial bool IsEnded { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the pane shows the editor.
    /// </summary>
    [ObservableProperty]
    public partial bool IsEditing { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a review action is being written.
    /// </summary>
    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>
    /// Gets what the last action reported when it failed, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ActionError { get; private set; }

    /// <summary>
    /// Gets the library's review progress, kept in step locally between reads.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(ProgressPercent), nameof(PositionText), nameof(CanReviewSkipped), nameof(ReviewSkippedText), nameof(IsAllCaughtUp))]
    public partial ReviewProgress? Progress { get; private set; }

    /// <summary>
    /// Gets the line for the last action, e.g. <c>Accepted "IMG_0411"</c>, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    public partial string? UndoText { get; private set; }

    /// <summary>
    /// Gets the number of items reviewed in this session.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EndCounts))]
    public partial int SessionReviewed { get; private set; }

    /// <summary>
    /// Gets the bitmap the preview shows: the thumbnail first, then the screen-sized image.
    /// </summary>
    [ObservableProperty]
    public partial Avalonia.Media.Imaging.Bitmap? PreviewBitmap { get; private set; }

    /// <summary>
    /// Gets the orientation the preview bitmap is shown with.
    /// </summary>
    [ObservableProperty]
    public partial ImageOrientation PreviewOrientation { get; private set; } = ImageOrientation.Normal;

    /// <summary>
    /// Gets the size the preview zooms in true pixels of.
    /// </summary>
    [ObservableProperty]
    public partial Size PreviewImageSize { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the preview has no image yet (the spinner shows).
    /// </summary>
    [ObservableProperty]
    public partial bool IsPreviewLoading { get; private set; }

    /// <summary>
    /// Gets the milliseconds the last step took until the item and its editor were shown, for the T04 target.
    /// </summary>
    [ObservableProperty]
    public partial double LastStepMilliseconds { get; private set; }

    /// <summary>
    /// Gets a value indicating whether an item is shown.
    /// </summary>
    public bool HasItem => Item is not null && !IsEnded;

    /// <summary>
    /// Gets the item's title or file name, the heading of the pane.
    /// </summary>
    public string Heading => Item?.Title ?? Item?.FileName ?? string.Empty;

    /// <summary>
    /// Gets the line under the heading: the file name, folder, dimensions and size.
    /// </summary>
    public string Subheading => Item is null
        ? string.Empty
        : string.Join(
            " · ",
            new[]
            {
                Item.FileName,
                Item.Location.FolderName,
                TechnicalRows.ShownSize(Item.Technical) is { } size ? $"{size.Width}×{size.Height}" : null,
                Format.FileSize(Item.SizeBytes),
            }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>
    /// Gets the "Reviewed · Accepted · 1 Dec 2026" line of an item stepped back to, or <see langword="null"/>.
    /// </summary>
    public string? ReviewedLine => Item is { ReviewStatus: ReviewStatus.Reviewed, ReviewOutcome: { } outcome } item
        ? localizer.Format("Single_ReviewedLine", localizer.Get("Single_Outcome_" + outcome), item.ReviewedAt is { } at ? Format.Date(at) : string.Empty)
        : null;

    /// <summary>
    /// Gets a value indicating whether the item's AI results were rejected.
    /// </summary>
    public bool IsAiRejected => Item is { ReviewOutcome: ReviewOutcome.Rejected };

    /// <summary>
    /// Gets a value indicating whether the item's file is not available (offline or missing).
    /// </summary>
    public bool IsOffline => Item is { Location.Availability: not ItemAvailability.Available };

    /// <summary>
    /// Gets the "1,241 of 3,000 reviewed" text.
    /// </summary>
    public string ProgressText => Progress is { Total: > 0 } progress
        ? localizer.Format("Single_Progress", Format.Number(progress.Reviewed), Format.Number(progress.Total))
        : string.Empty;

    /// <summary>
    /// Gets the progress in percent, for the bar.
    /// </summary>
    public int ProgressPercent => Progress is { Total: > 0 } progress ? (int)((long)progress.Reviewed * 100 / progress.Total) : 0;

    /// <summary>
    /// Gets the number of the shown item in this pass through the queue, from 1.
    /// </summary>
    public int Number => cursor + 1;

    /// <summary>
    /// Gets the number of items in this pass through the queue: the ones behind, the shown one and those to come.
    /// </summary>
    public int PassTotal
    {
        get
        {
            var skippedBefore = history.Take(Math.Max(cursor, 0)).Count(entry => entry.Decision == ReviewDecision.Skipped);
            var pending = Progress?.Pending ?? 0;
            var currentReviewed = Item is { ReviewStatus: ReviewStatus.Reviewed } ? 1 : 0;
            return Math.Max(Number, cursor + Math.Max(0, pending - skippedBefore) + currentReviewed);
        }
    }

    /// <summary>
    /// Gets the "12 of 1,760" position of the shown item in this pass through the queue.
    /// </summary>
    public string PositionText => Item is null || cursor < 0
        ? string.Empty
        : localizer.Format("Single_Position", Format.Number(Number), Format.Number(PassTotal));

    /// <summary>
    /// Gets the accessible name of the position, e.g. "Item 12 of 1,760".
    /// </summary>
    public string ItemAccessibleName => localizer.Format("Single_ItemName", Format.Number(Number), Format.Number(PassTotal));

    /// <summary>
    /// Gets the end-of-queue line, e.g. "120 reviewed in this session · 14 skipped are still waiting".
    /// </summary>
    public string EndCounts => localizer.Format("Single_EndCounts", Format.Number(SessionReviewed), Format.Number(history.Count(entry => entry.Decision == ReviewDecision.Skipped)));

    /// <summary>
    /// Gets a value indicating whether nothing is left at all (no skipped items waiting).
    /// </summary>
    public bool IsAllCaughtUp => IsEnded && Progress is { Pending: 0 };

    /// <summary>
    /// Gets a value indicating whether items are left to start again from the top.
    /// </summary>
    public bool CanReviewSkipped => IsEnded && Progress is { Pending: > 0 };

    /// <summary>
    /// Gets the text of the Review skipped items button.
    /// </summary>
    public string ReviewSkippedText => localizer.Format("Single_ReviewSkipped", Format.Number(Progress?.Pending ?? 0));

    /// <summary>
    /// Opens Single review at the start of a queue.
    /// </summary>
    /// <param name="queueScope">The scope of the queue.</param>
    /// <param name="queueOrder">The order of the queue.</param>
    /// <param name="onClose">What leaving the review does, e.g. bring the Review page back.</param>
    /// <param name="after">The place in the queue to start after, so the first item is the one that follows it (Open from the grid), or <see langword="null"/> for the top.</param>
    /// <returns>A task that completes when the first item is shown.</returns>
    public async Task OpenAsync(ReviewQueueScope queueScope, ReviewQueueOrder queueOrder, Action onClose, ReviewQueuePosition? after = null)
    {
        ArgumentNullException.ThrowIfNull(queueScope);
        ArgumentNullException.ThrowIfNull(onClose);

        scope = queueScope;
        order = queueOrder;
        close = onClose;
        SessionReviewed = 0;
        UndoText = null;
        IsActive = true;
        guardRegistration ??= guard?.Register(new MetadataEditorStagedChanges(Editor, () => Heading));
        await RestartAsync(after);
    }

    /// <summary>
    /// Gets the queue position of the item shown, or <see langword="null"/> when none is (the end screen), so the grid can
    /// come back to it (E08-S04-T03).
    /// </summary>
    public ReviewQueuePosition? CurrentPosition => cursor >= 0 && cursor < history.Count ? history[cursor].Position : null;

    /// <inheritdoc />
    public bool AsksBeforeLeaving => true;

    /// <summary>
    /// Leaves Single review without asking (the caller has asked), and lets go of what was prepared.
    /// </summary>
    public void Deactivate()
    {
        generation++;
        IsActive = false;
        IsEditing = false;
        Editor.SaveReview = null;
        Editor.Cancel();
        history.Clear();
        ahead = [];
        cursor = -1;
        Item = null;
        IsEnded = false;
        SetImage(null, owned: false);
        ClearPrepared();
        Video?.Show(null);
        Strip?.Show(null);
        guardRegistration?.Dispose();
        guardRegistration = null;
    }

    /// <inheritdoc />
    Task<bool> IBrowserPage.ConfirmLeaveAsync() => ConfirmLeaveItemAsync();

    /// <summary>
    /// Asks what to do with staged edits, when there are any (D407).
    /// </summary>
    /// <returns><see langword="true"/> to go on, <see langword="false"/> to stay.</returns>
    public async Task<bool> ConfirmLeaveItemAsync()
    {
        if (!Editor.IsDirty || guard is null)
        {
            return true;
        }

        leavingItem = true;
        try
        {
            return await guard.ConfirmLeaveAsync(new MetadataEditorStagedChanges(Editor, () => Heading));
        }
        finally
        {
            leavingItem = false;
        }
    }

    /// <summary>
    /// Leaves Single review: Esc, the Grid button and ✕ (E08-S02, D627). Asks about staged edits first.
    /// </summary>
    /// <returns>A task that completes when the review is closed or the user stayed.</returns>
    [RelayCommand]
    public async Task LeaveAsync()
    {
        if (!IsActive || !await ConfirmLeaveItemAsync())
        {
            return;
        }

        close?.Invoke();
    }

    /// <summary>
    /// Esc: leaves the editor while editing (Cancel), otherwise leaves Single review.
    /// </summary>
    /// <returns>A task that completes when done.</returns>
    public Task EscapeAsync()
    {
        if (IsEditing)
        {
            CancelEdit();
            return Task.CompletedTask;
        }

        return LeaveAsync();
    }

    /// <summary>
    /// Discards the staged edits and returns to the read-only pane of the same item.
    /// </summary>
    public void CancelEdit()
    {
        Editor.Cancel();
        EndEditing();
    }

    /// <summary>
    /// Saves the staged edits (Ctrl+Enter), which marks the item Edited and moves on (D019, D666).
    /// </summary>
    /// <returns>A task that completes when the save is done.</returns>
    [RelayCommand]
    public Task SaveEditAsync() => IsEditing && Editor.IsDirty ? Editor.SaveAsync() : Task.CompletedTask;

    /// <summary>
    /// Asks the view to toggle the preview between Fit and 1:1 (Z).
    /// </summary>
    public void ToggleZoom() => ZoomToggleRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Plays or pauses the shown video (Space).
    /// </summary>
    public void TogglePlay()
    {
        if (Video is { IsActive: true } video && video.TogglePlayCommand.CanExecute(null))
        {
            video.TogglePlayCommand.Execute(null);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Deactivate();
        Editor.Saved -= OnEditorSaved;
        originalLoading?.Dispose();
        originalLoading = null;
    }

    /// <summary>
    /// Gets a value indicating whether Accept, Edit, Skip and Reject can run now.
    /// </summary>
    internal bool CanAct => IsActive && HasItem && !IsEditing && !IsBusy;

    /// <summary>
    /// Gets a value indicating whether Previous can run now.
    /// </summary>
    internal bool CanGoBack => IsActive && !IsBusy && cursor > 0;

    /// <summary>
    /// Gets a value indicating whether Undo can run now: there is a last action to take back.
    /// </summary>
    internal bool CanUndo => IsActive && !IsBusy && !IsEditing && UndoText is not null;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task AcceptAsync() => ReviewCurrentAsync(ReviewAction.Accept, ReviewDecision.Accepted, "Single_Accepted");

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task RejectAsync() => ReviewCurrentAsync(ReviewAction.Reject, ReviewDecision.Rejected, "Single_Rejected");

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Edit()
    {
        IsEditing = true;
        Editor.SaveReview = ReviewOutcome.Edited;
        RefreshCommands();
        EditStarted?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task SkipAsync() => StepAsync(async () =>
    {
        if (cursor < 0 || cursor >= history.Count)
        {
            return;
        }

        var entry = history[cursor];
        var current = generation;
        if (!await ConfirmLeaveItemAsync() || current != generation)
        {
            return;
        }

        if (entry.Decision == ReviewDecision.None)
        {
            entry.Decision = ReviewDecision.Skipped;
        }

        UndoText = localizer.Format("Single_Skipped", Heading);
        try
        {
            await sender.Send(new SkipReviewItemCommand(entry.Position.ItemId));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogActionFailed(logger, ex);
        }

        // Leaving the review while the skip was written ends this step.
        if (current != generation)
        {
            return;
        }

        await AdvanceAsync();
    });

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task ReanalyzeAsync() => StepAsync(async () =>
    {
        if (Item is not { } item || cursor < 0 || cursor >= history.Count)
        {
            return;
        }

        var entry = history[cursor];
        var current = generation;
        ActionError = null;
        try
        {
            var answer = longVideos is null ? null : await longVideos.AskForItemsAsync([item.Id]);
            if (answer is { Confirmed: false })
            {
                return;
            }

            var result = await sender.Send(new ReanalyzeItemsCommand([item.Id]) { ReduceLongVideos = answer?.Reduce ?? false });
            if (result.JobId is null)
            {
                ActionError = localizer.Get("Single_SaveFailed");
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogActionFailed(logger, ex);
            ActionError = localizer.Get("Single_SaveFailed");
            return;
        }

        // The item leaves the queue now and comes back when the run is done, so it is walked on like a skipped one.
        entry.Decision = ReviewDecision.Skipped;
        UndoText = localizer.Format("Single_Reanalyzing", Heading);
        if (current == generation)
        {
            await AdvanceAsync();
        }
    });

    // Takes back the last review action (D615, D616) and steps back to its item, as it was before.
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private Task UndoAsync() => StepAsync(async () =>
    {
        UndoReviewActionResult result;
        ActionError = null;
        try
        {
            result = await sender.Send(new UndoReviewActionCommand());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogActionFailed(logger, ex);
            ActionError = localizer.Get("Single_SaveFailed");
            return;
        }

        UndoText = null;
        if (result.Action is null)
        {
            return;
        }

        var index = result.ItemIds.Count == 1 ? history.FindLastIndex(entry => entry.Position.ItemId == result.ItemIds[0]) : -1;
        if (index < 0)
        {
            // The item is not in this walk (an action taken on the Review page): only the figures change.
            await RefreshProgressAsync();
            return;
        }

        var back = history[index];
        if (back.Decision is ReviewDecision.Accepted or ReviewDecision.Edited or ReviewDecision.Rejected)
        {
            SessionReviewed = Math.Max(0, SessionReviewed - 1);
            Progress = Progress is { } progress ? new ReviewProgress(Math.Max(0, progress.Reviewed - 1), progress.Pending + 1) : null;
        }

        back.Decision = ReviewDecision.None;
        RefreshDetails(back.Position.ItemId);
        cursor = index;
        await ShowCurrentAsync();
    });

    private async Task RefreshProgressAsync()
    {
        try
        {
            Progress = await sender.Send(new GetReviewProgressQuery(scope));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task PreviousAsync() => StepAsync(async () =>
    {
        var current = generation;
        if (!await ConfirmLeaveItemAsync() || current != generation)
        {
            return;
        }

        cursor = Math.Min(cursor, history.Count) - 1;
        await ShowCurrentAsync();
    });

    [RelayCommand]
    private Task ReviewSkippedAsync() => RestartAsync();

    private Task ReviewCurrentAsync(ReviewAction action, ReviewDecision decision, string textKey) => StepAsync(async () =>
    {
        if (Item is not { } item || cursor < 0 || cursor >= history.Count)
        {
            return;
        }

        var entry = history[cursor];
        var current = generation;
        ActionError = null;
        try
        {
            var result = await sender.Send(new ReviewItemsCommand([item.Id], action));
            if (result.Error is not null)
            {
                ActionError = localizer.Get("Single_SaveFailed");
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogActionFailed(logger, ex);
            ActionError = localizer.Get("Single_SaveFailed");
            return;
        }

        MarkReviewed(entry, item, decision, textKey);
        if (current == generation)
        {
            await AdvanceAsync();
        }
    });

    // Runs a step through the queue. Nothing else runs until the next item is shown, so a key held down cannot act on
    // the item that is being left, and a failure is logged and shown instead of going unobserved.
    private async Task StepAsync(Func<Task> step)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        RefreshCommands();
        try
        {
            await step();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
            IsLoading = false;
            LoadFailed = true;
        }
        finally
        {
            IsBusy = false;
            RefreshCommands();
        }
    }

    private void MarkReviewed(Entry entry, ItemDetails item, ReviewDecision decision, string textKey)
    {
        entry.Decision = decision;
        if (item.ReviewStatus == ReviewStatus.Unreviewed)
        {
            SessionReviewed++;
            Progress = Progress is { } progress ? new ReviewProgress(progress.Reviewed + 1, Math.Max(0, progress.Pending - 1)) : null;
        }

        UndoText = localizer.Format(textKey, item.Title ?? item.FileName);
        RefreshDetails(item.Id);
    }

    private void OnEditorSaved(object? sender, EventArgs e)
    {
        if (!IsEditing || Item is not { } item || cursor < 0 || cursor >= history.Count)
        {
            return;
        }

        MarkReviewed(history[cursor], item, ReviewDecision.Edited, "Single_Edited");
        EndEditing();
        if (!leavingItem)
        {
            _ = StepAsync(AdvanceAsync);
        }
    }

    private void EndEditing()
    {
        IsEditing = false;
        Editor.SaveReview = null;
        RefreshCommands();
    }

    private async Task RestartAsync(ReviewQueuePosition? after = null)
    {
        var current = ++generation;
        history.Clear();
        cursor = -1;
        ahead = [];
        IsEnded = false;
        Item = null;
        IsLoading = true;
        LoadFailed = false;
        try
        {
            var progress = sender.Send(new GetReviewProgressQuery(scope));
            var page = await sender.Send(new GetReviewQueuePageQuery(scope, order, after, PreparedAhead + 1));
            if (current != generation)
            {
                return;
            }

            if (page.Count == 0)
            {
                Progress = await progress;
                await EndAsync();
                return;
            }

            // The figures are in place before the first item shows, so every step adjusts a known count: a read that
            // answered after a step would put back the count from before it (MFC-1174).
            await ApplyProgressAsync(progress, current);
            if (current != generation)
            {
                return;
            }

            history.Add(new Entry(page[0]));
            ahead = [.. page.Skip(1)];
            cursor = 0;
            await ShowCurrentAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
            if (current == generation)
            {
                LoadFailed = true;
                IsLoading = false;
            }
        }
    }

    private async Task ApplyProgressAsync(Task<ReviewProgress> read, int current)
    {
        try
        {
            var progress = await read;

            // A read from before leaving or reopening the review answers too late for the walk it belonged to.
            if (IsActive && current == generation)
            {
                Progress = progress;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
        }
    }

    // Moves to the next item: one stepped back from, else the next one of the queue, else the end screen.
    private async Task AdvanceAsync()
    {
        if (cursor + 1 < history.Count)
        {
            cursor++;
            await ShowCurrentAsync();
            return;
        }

        if (ahead.Count == 0)
        {
            var current = generation;
            var read = await ReadAheadAsync();
            if (current != generation)
            {
                return;
            }

            if (!read)
            {
                // The queue could not be read: that is not the end of it.
                IsLoading = false;
                LoadFailed = true;
                return;
            }
        }

        if (ahead.Count == 0)
        {
            await EndAsync();
            return;
        }

        history.Add(new Entry(ahead[0]));
        ahead.RemoveAt(0);
        cursor = history.Count - 1;
        await ShowCurrentAsync();
    }

    private async Task EndAsync()
    {
        generation++;
        cursor = history.Count;
        Item = null;
        IsEditing = false;
        IsLoading = false;
        IsEnded = true;
        originalLoading?.Cancel();
        IsPreviewLoading = false;
        SetImage(null, owned: false);
        Video?.Show(null);
        Strip?.Show(null);
        RefreshCommands();
        try
        {
            Progress = await sender.Send(new GetReviewProgressQuery(scope));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
        }

        OnPropertyChanged(nameof(EndCounts));
    }

    private async Task ShowCurrentAsync()
    {
        var current = ++generation;
        var watch = Stopwatch.StartNew();
        var entry = history[cursor];
        IsEnded = false;
        PrepareWindow();
        var slot = slots[entry.Position.ItemId];
        ItemDetails? details;
        try
        {
            details = await slot.Details;
        }
        catch (OperationCanceledException)
        {
            // The slot was let go of: another step or leaving the review took over.
            return;
        }
        catch (Exception ex)
        {
            LogLoadFailed(logger, ex);
            details = null;
        }

        if (current != generation)
        {
            return;
        }

        if (details is null)
        {
            // The item was removed or can't be read: it leaves the walk, and the next one shows.
            DropSlot(entry.Position.ItemId);
            history.RemoveAt(cursor);
            cursor--;
            await AdvanceAsync();
            return;
        }

        IsEditing = false;
        Editor.SaveReview = null;
        Item = details;
        await Editor.LoadAsync(details.Id);
        if (current != generation)
        {
            return;
        }

        IsLoading = false;
        ActionError = null;
        watch.Stop();
        LastStepMilliseconds = watch.Elapsed.TotalMilliseconds;
        RaiseNavigationChanged();
        _ = ShowPreviewAsync(details, slot, current);
        _ = ReadAheadAsync();
    }

    private void RaiseNavigationChanged()
    {
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(ItemAccessibleName));
        OnPropertyChanged(nameof(EndCounts));
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        AcceptCommand.NotifyCanExecuteChanged();
        RejectCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        SkipCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        ReanalyzeCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(CanGoBack));
    }

    private sealed class Entry(ReviewQueuePosition position)
    {
        public ReviewQueuePosition Position { get; } = position;

        public ReviewDecision Decision { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the review queue or an item of it")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A review action failed")]
    private static partial void LogActionFailed(ILogger logger, Exception exception);
}

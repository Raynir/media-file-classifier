using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Tags;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Tags.GetTagOperations;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediaFileClassifier.UseCases.Tags.ResumeTagOperation;
using MediaFileClassifier.UseCases.Tags.StopTagOperation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Tags;

/// <summary>
/// Follows the tag operations for as long as the app runs (E07-S05-T01): what runs now and how far it is, and the
/// notification when one finishes or fails, whichever page is shown.
/// </summary>
public sealed partial class TagOperationMonitor : IDisposable
{
    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly INotificationService notifications;
    private readonly Localizer localizer;
    private readonly TagOperationQueue queue;
    private readonly ITagDialogs dialogs;
    private readonly ILogger logger;
    private readonly ITagItemsNavigator? pages;
    private readonly TimeProvider clock;
    private readonly HashSet<Id<MetadataOperation>> followed = [];
    private readonly HashSet<(Id<MetadataOperation> Id, DateTimeOffset ChangedAt)> told = [];
    private IOpenLibrary? library;
    private int posted;
    private bool isLoading;
    private bool isStale;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagOperationMonitor"/> class.
    /// </summary>
    /// <param name="sender">Sends the requests.</param>
    /// <param name="session">The open library.</param>
    /// <param name="notifications">Shows how an operation ended.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="queue">Says when operations change.</param>
    /// <param name="dialogs">Asks before an undo.</param>
    /// <param name="logger">Logs requests that failed.</param>
    /// <param name="pages">Goes to the Changes tab from a toast, or <see langword="null"/>.</param>
    /// <param name="clock">Times the work, or <see langword="null"/> for the system clock.</param>
    public TagOperationMonitor(
        ISender sender,
        ILibrarySession session,
        INotificationService notifications,
        Localizer localizer,
        TagOperationQueue queue,
        ITagDialogs dialogs,
        ILogger<TagOperationMonitor>? logger = null,
        ITagItemsNavigator? pages = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(queue);
        this.sender = sender;
        this.session = session;
        this.notifications = notifications;
        this.localizer = localizer;
        this.queue = queue;
        this.dialogs = dialogs;
        this.pages = pages;
        this.clock = clock ?? TimeProvider.System;
        this.logger = logger ?? (ILogger)NullLogger.Instance;
        queue.Changed += OnQueueChanged;
        session.CurrentChanged += OnLibraryChanged;
    }

    /// <summary>Raised on the UI thread when what runs, what waits or how far it is changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Gets the operation that runs, or the next one to run.</summary>
    public TagOperation? Running { get; private set; }

    /// <summary>Gets the number of operations that wait behind <see cref="Running"/>.</summary>
    public int Waiting { get; private set; }

    /// <summary>Gets how far <see cref="Running"/> is, or <see langword="null"/> before it reports.</summary>
    public TagOperationProgress? Progress => queue.Progress is { } progress && progress.OperationId == Running?.OperationId ? progress : null;

    /// <summary>Gets the tags that the running and waiting operations touch.</summary>
    public IReadOnlySet<TagName> Busy { get; private set; } = new HashSet<TagName>();

    /// <summary>Gets every change, newest first, or <see langword="null"/> before the first read of the library.</summary>
    public IReadOnlyList<TagOperation>? Operations { get; private set; }

    /// <summary>Gets a value indicating whether the last read failed.</summary>
    public bool HasFailed { get; private set; }

    /// <summary>Gets the task of the latest read; tests wait for it.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Reads the operations again.
    /// </summary>
    /// <returns>A task that completes when they're read.</returns>
    public Task RefreshAsync()
    {
        if (isLoading)
        {
            isStale = true;
            return Loading;
        }

        return Loading = LoadAsync();
    }

    /// <summary>
    /// Starts an operation and follows it to its end. A refusal is told at once.
    /// </summary>
    /// <param name="request">Sends the merge, delete, continue or undo.</param>
    /// <returns>Whether it was queued.</returns>
    public async Task<bool> StartAsync(IRequest<TagOperationResult> request)
    {
        TagOperationResult? result = null;
        try
        {
            result = await Task.Run(() => sender.Send(request)).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogRequestFailed(logger, exception);
        }

        if (result is not { Outcome: TagOperationOutcome.Queued, OperationId: { } id })
        {
            if (result?.Outcome != TagOperationOutcome.NothingToDo)
            {
                notifications.Warning(localizer.Get(result?.Outcome == TagOperationOutcome.ImportRunning ? "Tags_ImportRunning" : "Tags_NotStarted"));
            }

            return false;
        }

        followed.Add(id);
        await RefreshAsync().ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// Stops the running operation; what it did stays.
    /// </summary>
    /// <returns>A task that completes when the stop is asked for.</returns>
    public async Task StopAsync()
    {
        if (Running is not { } running)
        {
            return;
        }

        try
        {
            await Task.Run(() => sender.Send(new StopTagOperationCommand(running.OperationId))).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogRequestFailed(logger, exception);
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Asks, then undoes an operation. Right after it ended, the question is skipped when no item changed since.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="alwaysAsk">Whether to ask even when nothing changed since.</param>
    /// <returns>A task that completes when the undo is queued or refused.</returns>
    public async Task UndoAsync(TagOperation operation, bool alwaysAsk)
    {
        ArgumentNullException.ThrowIfNull(operation);
        try
        {
            var counts = await Task.Run(() => sender.Send(new PreviewTagUndoQuery(operation.OperationId))).ConfigureAwait(true);
            if ((alwaysAsk || counts.SkippedItems > 0 || counts.SkippedValues > 0)
                && !await dialogs.ShowAsync(new UndoTagDialogViewModel(localizer, operation, counts)).ConfigureAwait(true))
            {
                return;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogRequestFailed(logger, exception);
            notifications.Warning(localizer.Get("Tags_NotStarted"));
            return;
        }

        await StartAsync(new UndoTagOperationCommand(operation.OperationId)).ConfigureAwait(true);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        queue.Changed -= OnQueueChanged;
        session.CurrentChanged -= OnLibraryChanged;
    }

    // Raised on background threads, once for every batch of items: one read is posted at a time.
    private void OnQueueChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref posted, 1) == 0)
        {
            UiDispatch.Post(() =>
            {
                Volatile.Write(ref posted, 0);
                _ = RefreshAsync();
            });
        }
    }

    private async Task LoadAsync()
    {
        isLoading = true;
        try
        {
            do
            {
                isStale = false;
                try
                {
                    var open = session.Current;
                    if (!ReferenceEquals(open, library))
                    {
                        Forget(open);
                    }

                    var operations = await Task.Run(() => sender.Send(new GetTagOperationsQuery(0, int.MaxValue))).ConfigureAwait(true);
                    if (ReferenceEquals(session.Current, open))
                    {
                        Apply(operations);
                    }
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    LogRequestFailed(logger, exception);
                    HasFailed = true;
                    Changed?.Invoke(this, EventArgs.Empty);
                }
            }
            while (isStale);
        }
        finally
        {
            isLoading = false;
        }
    }

    private void Forget(IOpenLibrary? open)
    {
        library = open;
        followed.Clear();
        told.Clear();
        Operations = null;
        HasFailed = false;
        Running = null;
        Waiting = 0;
        Busy = new HashSet<TagName>();
    }

    // Raised on any thread: the old library's changes and buttons go at once.
    private void OnLibraryChanged(object? sender, EventArgs e) => UiDispatch.Post(() =>
    {
        if (ReferenceEquals(session.Current, library))
        {
            return;
        }

        Forget(session.Current);
        Changed?.Invoke(this, EventArgs.Empty);
        if (library is not null)
        {
            _ = RefreshAsync();
        }
    });

    private void Apply(IReadOnlyList<TagOperation> operations)
    {
        Operations = operations;
        HasFailed = false;
        var active = operations.Where(operation => operation.IsActive)
            .OrderBy(operation => operation.Waiting is null ? 0 : 1)
            .ThenBy(operation => operation.ChangedAt)
            .ToList();
        foreach (var operation in active)
        {
            followed.Add(operation.OperationId);
        }

        Running = active.Count > 0 ? active[0] : null;
        Waiting = Math.Max(0, active.Count - 1);
        Busy = active.SelectMany(operation => operation.Target is { } target ? operation.Sources.Append(target) : operation.Sources).ToHashSet();
        foreach (var operation in operations)
        {
            if (!operation.IsActive && followed.Contains(operation.OperationId) && told.Add((operation.OperationId, operation.ChangedAt)))
            {
                Tell(operation);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    // A stop was asked for, and an undo was too, so neither is told.
    private void Tell(TagOperation operation)
    {
        var ran = library;
        var about = NotificationLibrary.From(ran);
        Func<Task> InItsLibrary(Func<Task> action) => () => ReferenceEquals(session.Current, ran) ? action() : Task.CompletedTask;
        var undo = new NotificationAction(localizer.Get("Tags_Undo"), InItsLibrary(() => UndoAsync(operation, alwaysAsk: false)));
        if (operation.State == TagOperationState.Failed)
        {
            var message = localizer.Plural("Tags_Done_Failed", operation.TotalItems, Format.Number(operation.ChangedItems), Format.Number(operation.TotalItems));
            var again = new NotificationAction(localizer.Get("Tags_TryAgain"), InItsLibrary(() => StartAsync(new ContinueTagOperationCommand(operation.OperationId))));
            notifications.Notify(new Notification(message, NotificationSeverity.Error, again) { SecondAction = undo, Library = about });
        }
        else if (operation.State == TagOperationState.Completed)
        {
            var show = pages is null ? null : new NotificationAction(localizer.Get("Tags_ShowInChanges"), InItsLibrary(() =>
            {
                pages.ShowChanges();
                return Task.CompletedTask;
            }));
            notifications.Notify(new Notification(Describe(operation), NotificationSeverity.Info, undo) { SecondAction = show, Kept = true, Library = about, Duration = clock.GetUtcNow() - operation.CreatedAt });
        }
    }

    private string Describe(TagOperation operation)
    {
        var sources = TagTexts.Join(localizer, operation.Sources);
        var items = TagTexts.Items(localizer, operation.ChangedItems);
        var one = operation.Sources.Count == 1;
        return operation.Kind switch
        {
            MetadataOperationKind.TagRename => localizer.Format("Tags_Done_Rename", sources, operation.Target?.Value ?? string.Empty, items),
            MetadataOperationKind.TagMerge => localizer.Format(one ? "Tags_Done_Merge_One" : "Tags_Done_Merge", sources, operation.Target?.Value ?? string.Empty, items),
            _ when operation.Blocks => localizer.Format(one ? "Tags_Done_Block_One" : "Tags_Done_Block", sources, items),
            _ => localizer.Format(one ? "Tags_Done_Delete_One" : "Tags_Done_Delete", sources, items),
        };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A tag operation request failed")]
    private static partial void LogRequestFailed(ILogger logger, Exception exception);
}

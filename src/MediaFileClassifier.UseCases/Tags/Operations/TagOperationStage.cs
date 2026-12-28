using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Activity.RecordActivity;
using MediaFileClassifier.UseCases.Metadata;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Tags.Operations;

/// <summary>
/// Runs one library-wide tag operation, or its undo (E07-S05-T02). It looks for the items that still have the old tags, so
/// after a restart, a pause or a stop it goes on with what is left. The items are written in batches of 100 through the
/// logged write path, each with its search index row.
/// </summary>
/// <param name="queue">The queue of operations.</param>
/// <param name="publisher">Announces the changed items.</param>
/// <param name="sender">Records the activity.</param>
/// <param name="clock">The clock.</param>
/// <param name="logger">Logger.</param>
public sealed partial class TagOperationStage(TagOperationQueue queue, IPublisher publisher, ISender sender, TimeProvider clock, ILogger<TagOperationStage> logger)
    : ILimitExemptStage
{
    /// <inheritdoc />
    public string Stage => TagOperationJobs.Stage;

    /// <inheritdoc />
    public ResourcePool Pool => ResourcePool.Io;

    /// <inheritdoc />
    public async Task HandleAsync(WorkItemContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var library = context.Library;
        var id = Id<MetadataOperation>.Parse(context.WorkItem.Payload ?? throw new InvalidOperationException("The work item names no tag operation."));
        using (await queue.HoldAsync(cancellationToken).ConfigureAwait(false))
        {
            using var run = queue.Start(context.Scheduler, id, cancellationToken);

            // Not with the operation's own token: a stop that comes now ends it below, once it has begun.
            if (await BeginAsync(library, id, context.WorkItem.JobId, cancellationToken).ConfigureAwait(false) is { } operation)
            {
                await RunAsync(library, operation, run, cancellationToken).ConfigureAwait(false);
            }
        }

        try
        {
            await queue.DispatchAsync(context.Scheduler, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or OperationCanceledException))
        {
            // This operation is done. The next one starts when the user opens the tag changes or asks for another.
            LogNextFailed(exception);
        }
    }

    private async Task<TagOperation?> BeginAsync(IOpenLibrary library, Id<MetadataOperation> id, Id<ProcessingJob> jobId, CancellationToken cancellationToken)
    {
        if (await library.TagOperations.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { IsActive: true } stored)
        {
            // Stopped before its turn came, or done by a job that was queued twice.
            return null;
        }

        if (stored.Waiting is null)
        {
            // Goes on after a pause or a restart; its rules are active.
            return stored;
        }

        // Looked up now, as operations that ran since it was asked for may have changed it.
        var form = stored is { Waiting: TagOperationAction.Run, Target: { } target } && !stored.Sources.Contains(target)
            ? await library.TagOperations.FindWrittenFormAsync(target, cancellationToken).ConfigureAwait(false)
            : null;
        var begun = await library.TagOperations.UpdateAsync(id, (operation, rules) => operation.Begin(rules, jobId, form, clock.GetUtcNow()), cancellationToken)
            .ConfigureAwait(false);
        queue.RaiseChanged();
        return begun;
    }

    private async Task RunAsync(IOpenLibrary library, TagOperation operation, TagOperationQueue.RunningOperation run, CancellationToken cancellationToken)
    {
        var written = new List<Id<MediaItem>>();
        var counts = new Counts(operation);
        try
        {
            if (operation.State == TagOperationState.Undoing)
            {
                await UndoAsync(library, operation, run, written, counts).ConfigureAwait(false);
            }
            else
            {
                await ChangeAsync(library, operation, run, written, counts).ConfigureAwait(false);
            }

            await EndAsync(library, operation, isComplete: true, hasFailed: false, counts).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (run.IsStopRequested)
        {
            await EndAsync(library, operation, isComplete: false, hasFailed: false, counts).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Paused or closed: the operation stays running and goes on with the job. If the job was cancelled in the
            // processing panel, the queue hears of it and stops the operation.
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogFailed(exception, operation.Kind);
            await EndAsync(library, operation, isComplete: false, hasFailed: true, counts).ConfigureAwait(false);

            // Without the inner exception, so the failure isn't taken for a transient one and retried: the user decides.
            throw new TagOperationException($"The tags couldn't be changed: {exception.Message}");
        }
        finally
        {
            if (written.Count > 0)
            {
                await publisher.Publish(new ItemsMetadataChanged([.. written.Distinct()], ItemMetadataChange.Tags), CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task ChangeAsync(
        IOpenLibrary library,
        TagOperation operation,
        TagOperationQueue.RunningOperation run,
        List<Id<MediaItem>> written,
        Counts counts)
    {
        var logged = new MetadataOperation(operation.Kind)
        {
            Id = operation.OperationId,
            JobId = operation.JobId,
            Detail = new MetadataOperationDetail { Name = string.Join(", ", operation.Sources.Select(source => source.Value)), NewName = operation.Target?.Value },
        };
        var isFirst = true;
        while (true)
        {
            var items = await library.TagOperations.GetItemsAsync(operation, run.Token).ConfigureAwait(false);
            var shown = items.Where(item => item.IsShown).Select(item => item.ItemId).ToHashSet();
            if (isFirst)
            {
                // What was done before a restart isn't stored, but what is left tells it.
                counts.Changed = Math.Max(operation.ChangedItems, operation.TotalItems - shown.Count);
                counts.Total = counts.Changed + shown.Count;
                if (counts.Total != operation.TotalItems)
                {
                    await library.TagOperations.UpdateAsync(
                        operation.OperationId, (stored, rules) => (stored with { TotalItems = counts.Total }, rules), run.Token).ConfigureAwait(false);
                }

                isFirst = false;
            }

            run.Report(isUndo: false, counts.Changed, counts.Total);
            if (items.Count == 0)
            {
                return;
            }

            var changed = await library.Metadata.UpdateManyAsync(
                [.. items.Select(item => item.ItemId)],
                logged,
                operation.Change,
                batch =>
                {
                    written.AddRange(batch);
                    counts.Changed = Math.Min(counts.Total, counts.Changed + batch.Count(shown.Contains));
                    run.Report(isUndo: false, counts.Changed, counts.Total);
                },
                run.Token).ConfigureAwait(false);
            if (changed.Count == 0)
            {
                return;
            }
        }
    }

    private static async Task UndoAsync(
        IOpenLibrary library,
        TagOperation operation,
        TagOperationQueue.RunningOperation run,
        List<Id<MediaItem>> written,
        Counts counts)
    {
        var total = (await library.MetadataHistory.GetOperationAsync(operation.OperationId, run.Token).ConfigureAwait(false))?.ItemCount ?? 0;
        run.Report(isUndo: true, 0, total);
        var undone = await library.MetadataHistory.UndoAsync(
            operation.OperationId,
            batch =>
            {
                written.AddRange(batch);
                counts.Restored += batch.Count;
            },
            new Reporter(done => run.Report(isUndo: true, done, total)),
            run.Token).ConfigureAwait(false);
        counts.Skipped = undone.SkippedItems;
    }

    // Not with the job's token: the items are written, so the operation must say so.
    private async Task EndAsync(IOpenLibrary library, TagOperation operation, bool isComplete, bool hasFailed, Counts counts)
    {
        var ended = await queue.EndAsync(
            library,
            operation.OperationId,
            isComplete,
            hasFailed,
            CancellationToken.None,
            stored => stored with { ChangedItems = counts.Changed, RestoredItems = counts.Restored, SkippedItems = counts.Skipped }).ConfigureAwait(false);

        // One entry per operation (D1182): a stopped one gets it when it's continued to its end.
        if (ended is null || ended.State is not (TagOperationState.Completed or TagOperationState.Failed or TagOperationState.Undone))
        {
            return;
        }

        var isUndo = ended.State == TagOperationState.Undone;
        await sender.Send(
            new RecordActivityCommand(
                ActivityEventType.TagChange,
                hasFailed ? ActivitySeverity.Error : ActivitySeverity.Info,
                string.Join(", ", ended.Sources.Select(source => source.Value)) + (ended.Target is { } target ? $" → {target}" : string.Empty),
                new Dictionary<string, long>
                {
                    [isUndo ? ActivityCounts.Restored : ActivityCounts.Items] = isUndo ? ended.RestoredItems : ended.ChangedItems,
                    [ActivityCounts.TagKind] = (long)ended.Kind,
                    [ActivityCounts.TagSources] = ended.Sources.Count,
                })
            {
                Library = library,
            },
            CancellationToken.None).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A {Kind} of tags failed")]
    private partial void LogFailed(Exception exception, MetadataOperationKind kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not start the next tag operation")]
    private partial void LogNextFailed(Exception exception);

    private sealed class Counts(TagOperation operation)
    {
        public int Total { get; set; } = operation.TotalItems;

        public int Changed { get; set; } = operation.ChangedItems;

        public int Restored { get; set; } = operation.RestoredItems;

        public int Skipped { get; set; } = operation.SkippedItems;
    }

    // Progress<T> would report on another thread, and out of order.
    private sealed class Reporter(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}

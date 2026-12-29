using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Activity.RecordActivity;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Pairs;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.UndoReviewAction;

/// <summary>
/// Undoes the newest review action of the session (E08-S03-T04, Ctrl+Z and Edit &gt; Undo review action): Accept, Edit
/// and Reject put each item's user layer, run rejections and review state back as they were, in one transaction per batch;
/// Re-analyze cancels its job, so items not analysed yet stay as they were and those analysed keep the new results; Skip
/// changes nothing. The view then shows <see cref="UndoReviewActionResult.ItemIds"/> again. Items changed since the action
/// are overwritten too, as with the bulk-edit undo.
/// </summary>
public sealed record UndoReviewActionCommand : IRequest<UndoReviewActionResult>;

/// <summary>
/// What <see cref="UndoReviewActionCommand"/> undid.
/// </summary>
/// <param name="Action">The action undone, or <see langword="null"/> if there was nothing to undo.</param>
/// <param name="ItemIds">The items of the action, to show again.</param>
public sealed record UndoReviewActionResult(ReviewUndoAction? Action, IReadOnlyList<Id<MediaItem>> ItemIds);

/// <summary>
/// Handles <see cref="UndoReviewActionCommand"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="stack">The undo stack.</param>
/// <param name="publisher">Publishes the metadata change.</param>
/// <param name="jobs">Runs the jobs, to cancel a re-analysis, or <see langword="null"/> without background processing.</param>
/// <param name="sender">Records the event in the activity log, or <see langword="null"/> for none.</param>
/// <param name="work">The running work a library switch waits for, or <see langword="null"/> for none.</param>
public sealed class UndoReviewActionCommandHandler(
    ILibrarySession session,
    ReviewUndoStack stack,
    IPublisher publisher,
    IJobSystem? jobs = null,
    ISender? sender = null,
    LibraryWorkRegistry? work = null)
    : IRequestHandler<UndoReviewActionCommand, UndoReviewActionResult>
{
    /// <inheritdoc />
    public async Task<UndoReviewActionResult> Handle(UndoReviewActionCommand request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return new UndoReviewActionResult(null, []);
        }

        // A library switch waits for the undo; one that is already closing the library leaves the action to be undone later.
        using var running = work?.Begin(library, LibraryWorkKind.Undo, cancellationToken);
        if (running?.Token.IsCancellationRequested == true || stack.Pop() is not { } entry)
        {
            return new UndoReviewActionResult(null, []);
        }

        switch (entry.Action)
        {
            case ReviewUndoAction.Skip:
                return new UndoReviewActionResult(entry.Action, entry.ItemIds);
            case ReviewUndoAction.Reanalyze:
                // A job that finished or is gone can't be cancelled; its results stay, like any finished re-analysis.
                if (entry.JobId is { } jobId && jobs?.Current is { } scheduler)
                {
                    try
                    {
                        await scheduler.CancelJobAsync(jobId, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // D616: the action stays undoable, so the user can try again.
                        stack.Push(entry);
                        throw;
                    }
                }

                await RecordAsync(entry.ItemIds.Count).ConfigureAwait(false);
                return new UndoReviewActionResult(entry.Action, entry.ItemIds);
        }

        var restored = new List<Id<MediaItem>>();
        var others = new List<Id<MediaItem>>();
        var failed = false;
        try
        {
            // First the other files the values went to when a pair changed (MFC-675): their review state isn't touched.
            var before = entry.Snapshots.ToDictionary(pair => pair.Key, pair => pair.Value.Metadata.UserLayer);
            foreach (var (id, layer) in entry.Pictures)
            {
                before.TryAdd(id, layer);
            }

            var operation = MetadataOperation.UndoOf(MetadataOperationKind.Review);
            var followers = await PairedItems.FindFollowersAsync(library, before, entry.Hidden).ConfigureAwait(false);
            if (entry.Pictures.Count > 0)
            {
                // The pictures' own layers, so with their suggestions.
                await library.Metadata.UpdateManyAsync(
                    [.. entry.Pictures.Keys],
                    operation,
                    metadata =>
                    {
                        metadata.RestoreUserLayer(entry.Pictures[metadata.ItemId]);
                        return true;
                    },
                    others.AddRange,
                    CancellationToken.None).ConfigureAwait(false);
            }

            await PairedItems.RestoreAsync(library, followers, operation, others.AddRange).ConfigureAwait(false);
            entry = entry with { Hidden = null, Pictures = new Dictionary<Id<MediaItem>, UserLayerSnapshot>() };

            // Not cancellable: half an undo would leave the items in a mix that no one chose.
            await library.Items.RestoreReviewAsync(
                entry.Snapshots.ToDictionary(pair => pair.Key, pair => pair.Value.Review),
                operation,
                metadata =>
                {
                    metadata.RestoreReviewLayer(entry.Snapshots[metadata.ItemId].Metadata);
                    return true;
                },
                restored.AddRange,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            failed = true;

            // D616: what wasn't put back stays undoable, so the user can try again.
            var done = restored.ToHashSet();
            var left = entry.ItemIds.Where(id => !done.Contains(id)).ToList();
            stack.Push(entry with
            {
                ItemIds = left,
                Snapshots = entry.Snapshots.Where(pair => !done.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value),
            });
            throw;
        }
        finally
        {
            if (restored.Count + others.Count > 0)
            {
                try
                {
                    await publisher.Publish(
                        new ItemsMetadataChanged([.. restored, .. others], ItemMetadataChange.Fields | ItemMetadataChange.Tags | ItemMetadataChange.CustomFields)
                        {
                            Fields = Enum.GetValues<DescriptiveField>().ToHashSet(),
                        },
                        CancellationToken.None).ConfigureAwait(false);
                    if (restored.Count > 0)
                    {
                        await RecordAsync(restored.Count).ConfigureAwait(false);
                    }
                }
                catch (Exception) when (failed)
                {
                    // The restore's own failure is the one to report, not a handler's that ran because of it.
                }
            }
        }

        // Only the items that were put back: one removed since is not shown again.
        var restoredSet = restored.Concat(others).ToHashSet();
        return new UndoReviewActionResult(entry.Action, [.. entry.ItemIds.Where(restoredSet.Contains)]);

        async Task RecordAsync(int count)
        {
            if (sender is not null)
            {
                await sender.Send(
                    new RecordActivityCommand(
                        ActivityEventType.Review,
                        Counts: new Dictionary<string, long> { [ActivityCounts.Restored] = count },
                        ItemId: entry.ItemIds.Count == 1 ? entry.ItemIds[0] : null) { Library = library },
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}

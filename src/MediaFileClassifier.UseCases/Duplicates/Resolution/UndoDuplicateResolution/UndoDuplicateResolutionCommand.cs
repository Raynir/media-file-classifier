using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Exclusions.RestoreExcludedItems;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Duplicates.Resolution.UndoDuplicateResolution;

/// <summary>
/// Undoes an entry of the duplicate resolution log (E12-S04-T06). For a resolved group, the members removed from the
/// library come back (a trashed file isn't on disk, so its item turns Missing until the file is restored from the system
/// trash), and the merge is reverted where the keeper still holds the merged values, so later edits stay. For a group
/// marked as not duplicates, this is "Mark as duplicates again". Either way the group is Open again if it still exists.
/// </summary>
/// <param name="ResolutionId">The log entry.</param>
public sealed record UndoDuplicateResolutionCommand(Id<DuplicateResolution> ResolutionId) : IRequest<UndoDuplicateResolutionResult>;

/// <summary>
/// Whether an entry was undone, or why not.
/// </summary>
public enum UndoDuplicateResolutionStatus
{
    /// <summary>The entry was undone.</summary>
    Undone,

    /// <summary>No library is open, or there's no entry with the ID.</summary>
    NotFound,

    /// <summary>The entry was undone before.</summary>
    AlreadyUndone,
}

/// <summary>
/// What <see cref="UndoDuplicateResolutionCommand"/> did.
/// </summary>
/// <param name="Status">Whether the entry was undone.</param>
/// <param name="Restored">What bringing the removed members back did, or <see langword="null"/> when none was removed.</param>
/// <param name="Revert">What reverting the merge did, or <see langword="null"/> when no merge was reverted.</param>
public sealed record UndoDuplicateResolutionResult(
    UndoDuplicateResolutionStatus Status,
    RestoreExcludedItemsResult? Restored = null,
    MetadataMergeRevertOutcome? Revert = null);

/// <summary>
/// Handles <see cref="UndoDuplicateResolutionCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="sender">Sends the restore of the removed members.</param>
/// <param name="publisher">Publishes the keeper's metadata change.</param>
/// <param name="clock">Gives the time.</param>
/// <param name="logger">Logs what was undone.</param>
/// <param name="work">The running work a library switch waits for, or <see langword="null"/> for none.</param>
public sealed class UndoDuplicateResolutionCommandHandler(
    ILibrarySession session,
    ISender sender,
    IPublisher publisher,
    TimeProvider clock,
    ILogger<UndoDuplicateResolutionCommandHandler> logger,
    LibraryWorkRegistry? work = null) : IRequestHandler<UndoDuplicateResolutionCommand, UndoDuplicateResolutionResult>
{
    /// <summary>
    /// Undoes the entry.
    /// </summary>
    /// <param name="request">The command.</param>
    /// <param name="cancellationToken">Cancels until the entry is marked undone; after that the undo completes.</param>
    /// <returns>What was done.</returns>
    public async Task<UndoDuplicateResolutionResult> Handle(UndoDuplicateResolutionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return new UndoDuplicateResolutionResult(UndoDuplicateResolutionStatus.NotFound);
        }

        // A library switch or quitting waits for the undo, so it registers before the first await. One that is already
        // closing the library leaves the entry as it is.
        using var running = work?.Begin(library, LibraryWorkKind.Undo, cancellationToken);
        if (running?.Token.IsCancellationRequested == true
            || await library.DuplicateResolutions.GetAsync(request.ResolutionId, cancellationToken).ConfigureAwait(false) is not { } entry)
        {
            return new UndoDuplicateResolutionResult(UndoDuplicateResolutionStatus.NotFound);
        }

        // Marking it first, in one transaction with the group's state, means two undos of one entry can't both run.
        var now = clock.GetUtcNow();
        if (!await library.DuplicateResolutions.MarkUndoneAsync(entry.Resolution.Id, DuplicateGroupState.Open, now, cancellationToken).ConfigureAwait(false))
        {
            return new UndoDuplicateResolutionResult(UndoDuplicateResolutionStatus.AlreadyUndone);
        }

        var resolution = entry.Resolution;
        if (resolution.Kind == DuplicateResolutionKind.Ignored)
        {
            logger.LogInformation("Marked duplicate group {Group} as duplicates again", resolution.GroupId);
            return new UndoDuplicateResolutionResult(UndoDuplicateResolutionStatus.Undone);
        }

        // Not cancellable from here on: the entry says undone, so every part must follow.
        RestoreExcludedItemsResult? restored = null;
        MetadataMergeRevertOutcome? revert = null;
        List<Id<MediaItem>> removed = [.. entry.Members.Where(member => WasRemoved(member.Action)).Select(member => member.ItemId)];
        try
        {
            if (removed.Count > 0)
            {
                restored = await sender.Send(new RestoreExcludedItemsCommand(removed), CancellationToken.None).ConfigureAwait(false);
            }

            if (resolution.Merge is { } record && resolution.KeeperId is { } keeperId)
            {
                revert = await DuplicateMergeRevert.RevertAsync(library, publisher, keeperId, record, now).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Half an undo must not stay marked as done: put the entry and its group back so the user can try again.
            logger.LogError(ex, "Undoing the resolution of duplicate group {Group} failed; the entry is marked as not undone", resolution.GroupId);
            await library.DuplicateResolutions.UnmarkUndoneAsync(resolution.Id, GroupStateBeforeUndo(resolution.Kind), clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        logger.LogInformation(
            "Undid the resolution of duplicate group {Group}: {Restored} removed members back, merge reverted: {Reverted}, fields kept for later edits: {Kept}",
            resolution.GroupId,
            removed.Count,
            revert?.Changed ?? false,
            revert?.KeptFields.Count ?? 0);
        return new UndoDuplicateResolutionResult(UndoDuplicateResolutionStatus.Undone, restored, revert);
    }

    private static DuplicateGroupState GroupStateBeforeUndo(DuplicateResolutionKind kind) =>
        kind == DuplicateResolutionKind.Ignored ? DuplicateGroupState.Ignored : DuplicateGroupState.Resolved;

    private static bool WasRemoved(DuplicateMemberAction action) => action is DuplicateMemberAction.Removed
        or DuplicateMemberAction.Trashed
        or DuplicateMemberAction.TrashSkipped
        or DuplicateMemberAction.TrashFailed
        or DuplicateMemberAction.TrashRequested;
}

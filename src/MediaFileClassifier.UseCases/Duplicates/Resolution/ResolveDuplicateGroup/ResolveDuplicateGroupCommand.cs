using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Duplicates.MergeMetadata;
using MediaFileClassifier.UseCases.Exclusions.ExcludeItems;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Duplicates.Resolution.ResolveDuplicateGroup;

/// <summary>
/// Resolves an open duplicate group with a keeper (E12-S04-T03): optionally merges the others' metadata into the keeper,
/// marks the group Resolved and logs what happens to each member, then removes the others from the library if asked and,
/// only when the user opted in, moves their files to the system trash (E12-S04-T04, D024). The log entry is written
/// before anything else changes the others or their files, so it names every member and every file handed to the trash
/// even if the app stops half way. The keeper is never removed or trashed (<see cref="DuplicateResolutionPlan"/>), and
/// a file the trash refuses stays where it is: nothing is ever deleted permanently.
/// </summary>
/// <param name="GroupId">The group.</param>
/// <param name="KeeperId">The member to keep.</param>
/// <param name="Options">What the user chose.</param>
/// <param name="Choices">The value the user picked per conflicting field; none keeps the keeper's values (D594).</param>
/// <param name="ExpectedMembers">The members the user saw (a bulk plan); the group is refused if its members differ now. None skips the check.</param>
public sealed record ResolveDuplicateGroupCommand(
    Id<DuplicateGroup> GroupId,
    Id<MediaItem> KeeperId,
    DuplicateResolutionOptions Options,
    IReadOnlyDictionary<DescriptiveField, FieldValue>? Choices = null,
    IReadOnlyCollection<Id<MediaItem>>? ExpectedMembers = null) : IRequest<ResolveDuplicateGroupResult>;

/// <summary>
/// Whether a group was resolved, or why not.
/// </summary>
public enum ResolveDuplicateGroupStatus
{
    /// <summary>The group was resolved.</summary>
    Resolved,

    /// <summary>No library is open, or the group doesn't exist or isn't open any more.</summary>
    GroupNotOpen,

    /// <summary>The keeper isn't a member of the group.</summary>
    KeeperNotMember,

    /// <summary>The keeper's file can't be kept: it's Missing or Excluded, or its folder is offline.</summary>
    KeeperUnavailable,
}

/// <summary>
/// What <see cref="ResolveDuplicateGroupCommand"/> did.
/// </summary>
/// <param name="Status">Whether the group was resolved.</param>
/// <param name="ResolutionId">The log entry, when it was resolved.</param>
/// <param name="Members">What happened to each member, the keeper first; empty when it wasn't resolved.</param>
/// <param name="Merge">What the merge changed, or <see langword="null"/> when no merge ran.</param>
public sealed record ResolveDuplicateGroupResult(
    ResolveDuplicateGroupStatus Status,
    Id<DuplicateResolution>? ResolutionId,
    IReadOnlyList<DuplicateResolutionMember> Members,
    MergeMetadataResult? Merge)
{
    /// <summary>
    /// Gets the members whose file was not moved to the trash although the user asked for it.
    /// </summary>
    public IReadOnlyList<DuplicateResolutionMember> Problems =>
        [.. Members.Where(member => member.Action is DuplicateMemberAction.TrashSkipped or DuplicateMemberAction.TrashFailed)];

    /// <summary>
    /// Makes the result of a group that wasn't resolved.
    /// </summary>
    /// <param name="status">Why.</param>
    /// <returns>The result.</returns>
    public static ResolveDuplicateGroupResult NotResolved(ResolveDuplicateGroupStatus status) => new(status, null, [], null);
}

/// <summary>
/// Handles <see cref="ResolveDuplicateGroupCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="sender">Sends the merge and the removal.</param>
/// <param name="publisher">Publishes the keeper's change when a merge is reverted.</param>
/// <param name="clock">Gives the time.</param>
/// <param name="logger">Logs what was resolved.</param>
/// <param name="trash">Moves files to the system trash; <see langword="null"/> on a platform without one, and then every
/// file to trash is skipped.</param>
/// <param name="work">Keeps the hidden app from quitting by itself meanwhile.</param>
public sealed class ResolveDuplicateGroupCommandHandler(
    ILibrarySession session,
    ISender sender,
    IPublisher publisher,
    TimeProvider clock,
    ILogger<ResolveDuplicateGroupCommandHandler> logger,
    IFileTrash? trash = null,
    LibraryWorkRegistry? work = null) : IRequestHandler<ResolveDuplicateGroupCommand, ResolveDuplicateGroupResult>
{
    /// <summary>
    /// Resolves the group.
    /// </summary>
    /// <param name="request">The command.</param>
    /// <param name="cancellationToken">Cancels until the first change is written; after that the resolution completes.</param>
    /// <returns>What was done.</returns>
    public async Task<ResolveDuplicateGroupResult> Handle(ResolveDuplicateGroupCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Options);

        using var running = work?.Hold();
        if (session.Current is not { } library
            || await library.Duplicates.GetAsync(request.GroupId, cancellationToken).ConfigureAwait(false) is not { State: DuplicateGroupState.Open } group)
        {
            return ResolveDuplicateGroupResult.NotResolved(ResolveDuplicateGroupStatus.GroupNotOpen);
        }

        var memberIds = (await library.Duplicates.GetMembersAsync(group.Id, cancellationToken).ConfigureAwait(false))
            .Select(member => member.ItemId)
            .Distinct()
            .ToList();
        if (!memberIds.Contains(request.KeeperId))
        {
            return ResolveDuplicateGroupResult.NotResolved(ResolveDuplicateGroupStatus.KeeperNotMember);
        }

        // A bulk plan lists the members it shows the user; a member that joined since is never removed or trashed unseen.
        if (request.ExpectedMembers is not null && !memberIds.ToHashSet().SetEquals(request.ExpectedMembers))
        {
            return ResolveDuplicateGroupResult.NotResolved(ResolveDuplicateGroupStatus.GroupNotOpen);
        }

        if (memberIds.Count < 2)
        {
            return ResolveDuplicateGroupResult.NotResolved(ResolveDuplicateGroupStatus.GroupNotOpen);
        }

        var summaries = (await library.Items.GetSummariesByIdsAsync(memberIds, cancellationToken).ConfigureAwait(false)).ToDictionary(summary => summary.Id);
        if (!summaries.TryGetValue(request.KeeperId, out var keeper) || keeper.Status is MediaItemStatus.Missing or MediaItemStatus.Excluded || keeper.IsFolderOffline)
        {
            return ResolveDuplicateGroupResult.NotResolved(ResolveDuplicateGroupStatus.KeeperUnavailable);
        }

        var plan = DuplicateResolutionPlan.Create(memberIds, request.KeeperId, request.Options);
        Id<MediaItem>[] ordered = [plan.KeeperId, .. plan.Others];
        var paths = await DuplicateMemberPaths.GetAsync(library, ordered, cancellationToken).ConfigureAwait(false);

        MergeMetadataResult? merge = null;
        if (request.Options.MergeMetadata)
        {
            merge = await sender.Send(new MergeMetadataCommand(plan.KeeperId, plan.Others, request.Choices), cancellationToken).ConfigureAwait(false);
        }

        // Not cancellable from here on: the merge may be written, so the log entry and the removal must follow.
        var resolution = DuplicateResolution.Resolved(group, plan.KeeperId, request.Options, merge?.Record, clock.GetUtcNow());
        List<DuplicateResolutionMember> rows =
        [
            .. ordered.Select(id => new DuplicateResolutionMember(
                resolution.Id,
                id,
                paths.TryGetValue(id, out var path) ? path.DisplayPath : string.Empty,
                plan.PlannedAction(id))),
        ];
        if (!await library.DuplicateResolutions.AddAsync(resolution, rows, DuplicateGroupState.Resolved, CancellationToken.None).ConfigureAwait(false))
        {
            // The group dissolved or was resolved elsewhere after it was read; the others stay in the library. With no log
            // entry the merge couldn't be undone, so it's reverted now.
            logger.LogWarning("Duplicate group {Group} disappeared while it was being resolved", group.Id);
            if (merge?.Record is { } record)
            {
                await DuplicateMergeRevert.RevertAsync(library, publisher, plan.KeeperId, record, clock.GetUtcNow()).ConfigureAwait(false);
            }

            return ResolveDuplicateGroupResult.NotResolved(ResolveDuplicateGroupStatus.GroupNotOpen);
        }

        if (plan.ToRemove.Count > 0)
        {
            // The RAW file hidden behind a removed copy isn't a duplicate, and the user wasn't shown it: it stays, and is
            // shown on its own.
            await sender.Send(new ExcludeItemsCommand(plan.ToRemove) { KeepHidden = true }, CancellationToken.None).ConfigureAwait(false);
        }

        if (plan.ToTrash.Count > 0)
        {
            // A member whose folder is offline or whose file was missing at the last scan isn't trashed: whatever is at
            // its path now may be another file, e.g. on another drive with the same letter.
            HashSet<Id<MediaItem>> unreachable =
            [
                .. summaries.Values.Where(summary => summary.IsFolderOffline || summary.Status == MediaItemStatus.Missing).Select(summary => summary.Id),
            ];
            rows = await MoveToTrashAsync(library, plan, paths, unreachable, rows).ConfigureAwait(false);
        }

        logger.LogInformation(
            "Resolved duplicate group {Group}: kept {Keeper}, removed {Removed} of {Count} members, merged metadata: {Merged}",
            group.Id,
            plan.KeeperId,
            plan.ToRemove.Count,
            ordered.Length,
            request.Options.MergeMetadata);
        return new ResolveDuplicateGroupResult(ResolveDuplicateGroupStatus.Resolved, resolution.Id, rows, merge);
    }

    private static DuplicateResolutionMember ToRow(DuplicateResolutionMember row, TrashResult result) => result.Outcome switch
    {
        TrashOutcome.Moved => row with { Action = DuplicateMemberAction.Trashed, Reason = null },
        TrashOutcome.Skipped => row with { Action = DuplicateMemberAction.TrashSkipped, Reason = result.SkipReason.ToString() },
        _ => row with { Action = DuplicateMemberAction.TrashFailed, Reason = result.Error ?? "Unknown error" },
    };

    // Runs with no cancellation once started: the log already says the files were handed to the trash, and each answer
    // must reach it.
    private async Task<List<DuplicateResolutionMember>> MoveToTrashAsync(
        IOpenLibrary library,
        DuplicateResolutionPlan plan,
        IReadOnlyDictionary<Id<MediaItem>, DuplicateMemberPath> paths,
        HashSet<Id<MediaItem>> unreachable,
        List<DuplicateResolutionMember> rows)
    {
        var updated = new Dictionary<Id<MediaItem>, DuplicateResolutionMember>();
        var toMove = new List<(DuplicateResolutionMember Row, string FullPath)>();
        foreach (var row in rows.Where(row => plan.ToTrash.Contains(row.ItemId)))
        {
            // A file with no full path (Android folders) or on a platform without a trash is skipped, never deleted.
            if (unreachable.Contains(row.ItemId))
            {
                updated[row.ItemId] = row with { Action = DuplicateMemberAction.TrashSkipped, Reason = nameof(TrashSkipReason.NotFound) };
            }
            else if (trash is null || !paths.TryGetValue(row.ItemId, out var path) || path.FullPath is null)
            {
                updated[row.ItemId] = row with { Action = DuplicateMemberAction.TrashSkipped, Reason = nameof(TrashSkipReason.NoTrash) };
            }
            else
            {
                toMove.Add((row, path.FullPath));
            }
        }

        if (toMove.Count > 0)
        {
            try
            {
                var results = await trash!.MoveToTrashAsync([.. toMove.Select(file => file.FullPath)], CancellationToken.None).ConfigureAwait(false);
                for (var index = 0; index < toMove.Count; index++)
                {
                    var row = toMove[index].Row;
                    updated[row.ItemId] = index < results.Count
                        ? ToRow(row, results[index])
                        : row with { Action = DuplicateMemberAction.TrashFailed, Reason = "No answer from the trash" };
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Whatever went wrong, every file gets an answer in the log and none stays "handed to the trash".
                logger.LogError(ex, "Moving {Count} duplicate files to the trash failed", toMove.Count);
                foreach (var (row, _) in toMove)
                {
                    updated.TryAdd(row.ItemId, row with { Action = DuplicateMemberAction.TrashFailed, Reason = ex.Message });
                }
            }
        }

        await library.DuplicateResolutions.UpdateMembersAsync([.. updated.Values], CancellationToken.None).ConfigureAwait(false);
        var trashed = updated.Values.Count(row => row.Action == DuplicateMemberAction.Trashed);
        logger.LogInformation("Moved {Trashed} of {Count} duplicate files to the trash", trashed, updated.Count);
        return [.. rows.Select(row => updated.GetValueOrDefault(row.ItemId) ?? row)];
    }
}

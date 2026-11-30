using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Duplicates.MergeMetadata;
using MediaFileClassifier.UseCases.Exclusions.ExcludeItems;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Duplicates.Resolution.ResolveDuplicateGroup;

/// <summary>
/// Resolves an open duplicate group with a keeper (E12-S04-T03): optionally merges the others' metadata into the keeper,
/// marks the group Resolved and logs what happens to each member, then removes the others from the library if asked.
/// The log entry is written before anything else changes the others, so it names every member even if the app stops
/// half way. The keeper is never removed (<see cref="DuplicateResolutionPlan"/>).
/// </summary>
/// <param name="GroupId">The group.</param>
/// <param name="KeeperId">The member to keep.</param>
/// <param name="Options">What the user chose.</param>
/// <param name="Choices">The value the user picked per conflicting field; none keeps the keeper's values (D594).</param>
public sealed record ResolveDuplicateGroupCommand(
    Id<DuplicateGroup> GroupId,
    Id<MediaItem> KeeperId,
    DuplicateResolutionOptions Options,
    IReadOnlyDictionary<DescriptiveField, FieldValue>? Choices = null) : IRequest<ResolveDuplicateGroupResult>;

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
/// <param name="clock">Gives the time.</param>
/// <param name="logger">Logs what was resolved.</param>
public sealed class ResolveDuplicateGroupCommandHandler(
    ILibrarySession session,
    ISender sender,
    TimeProvider clock,
    ILogger<ResolveDuplicateGroupCommandHandler> logger) : IRequestHandler<ResolveDuplicateGroupCommand, ResolveDuplicateGroupResult>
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

        if (memberIds.Count < 2)
        {
            return ResolveDuplicateGroupResult.NotResolved(ResolveDuplicateGroupStatus.GroupNotOpen);
        }

        var keeper = (await library.Items.GetSummariesByIdsAsync([request.KeeperId], cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (keeper is null || keeper.Status is MediaItemStatus.Missing or MediaItemStatus.Excluded || keeper.IsFolderOffline)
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
            // The group dissolved after it was read; the others stay in the library.
            logger.LogWarning("Duplicate group {Group} disappeared while it was being resolved", group.Id);
            return new ResolveDuplicateGroupResult(ResolveDuplicateGroupStatus.GroupNotOpen, null, [], merge);
        }

        if (plan.ToRemove.Count > 0)
        {
            await sender.Send(new ExcludeItemsCommand(plan.ToRemove), CancellationToken.None).ConfigureAwait(false);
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
}

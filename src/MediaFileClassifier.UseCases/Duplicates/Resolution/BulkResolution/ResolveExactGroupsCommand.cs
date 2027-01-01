using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolveDuplicateGroup;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Duplicates.Resolution.BulkResolution;

/// <summary>
/// Resolves every group of a bulk plan (E12-S04-T05) with its suggested keeper and the same options, one group at a time
/// through <see cref="ResolveDuplicateGroupCommand"/>, so each group gets its own log entry and the same safety rules.
/// No conflict choices are made: conflicting fields keep the keeper's value (D594). A group that changed since the plan
/// was made (resolved elsewhere, dissolved, keeper gone) is skipped.
/// </summary>
/// <param name="Groups">The groups, from <see cref="GetBulkResolutionPlanQuery"/>.</param>
/// <param name="Options">What the user chose for every group.</param>
public sealed record ResolveExactGroupsCommand(IReadOnlyList<BulkResolutionGroup> Groups, DuplicateResolutionOptions Options)
    : IRequest<ResolveExactGroupsResult>;

/// <summary>
/// What <see cref="ResolveExactGroupsCommand"/> did.
/// </summary>
/// <param name="ResolutionIds">The log entries of the resolved groups.</param>
/// <param name="SkippedGroups">Groups that changed since the plan and were left alone.</param>
/// <param name="Members">What happened to each member of the resolved groups.</param>
public sealed record ResolveExactGroupsResult(
    IReadOnlyList<Id<DuplicateResolution>> ResolutionIds,
    int SkippedGroups,
    IReadOnlyList<DuplicateResolutionMember> Members)
{
    /// <summary>Gets how many groups were resolved.</summary>
    public int ResolvedGroups => ResolutionIds.Count;

    /// <summary>
    /// Gets the members whose file was not moved to the trash although the user asked for it.
    /// </summary>
    public IReadOnlyList<DuplicateResolutionMember> Problems =>
        [.. Members.Where(member => member.Action is DuplicateMemberAction.TrashSkipped or DuplicateMemberAction.TrashFailed)];
}

/// <summary>
/// Handles <see cref="ResolveExactGroupsCommand"/>.
/// </summary>
/// <param name="sender">Resolves each group.</param>
/// <param name="logger">Logs the totals.</param>
/// <param name="work">Keeps the hidden app from quitting by itself meanwhile.</param>
public sealed class ResolveExactGroupsCommandHandler(ISender sender, ILogger<ResolveExactGroupsCommandHandler> logger, LibraryWorkRegistry? work = null)
    : IRequestHandler<ResolveExactGroupsCommand, ResolveExactGroupsResult>
{
    /// <summary>
    /// Resolves the groups.
    /// </summary>
    /// <param name="request">The command.</param>
    /// <param name="cancellationToken">Stops before the next group; a group already started completes.</param>
    /// <returns>What was done.</returns>
    public async Task<ResolveExactGroupsResult> Handle(ResolveExactGroupsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Options);

        using var running = work?.Hold();
        List<Id<DuplicateResolution>> resolved = [];
        List<DuplicateResolutionMember> members = [];
        var skipped = 0;
        foreach (var group in request.Groups)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            ResolveDuplicateGroupResult result;
            try
            {
                result = await sender.Send(new ResolveDuplicateGroupCommand(group.GroupId, group.KeeperId, request.Options, ExpectedMembers: group.MemberIds), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // One failing group doesn't discard what the others did: the result keeps them.
                logger.LogWarning(ex, "Resolving duplicate group {GroupId} in bulk failed", group.GroupId);
                skipped++;
                continue;
            }

            if (result is { Status: ResolveDuplicateGroupStatus.Resolved, ResolutionId: { } id })
            {
                resolved.Add(id);
                members.AddRange(result.Members);
            }
            else
            {
                skipped++;
            }
        }

        logger.LogInformation(
            "Resolved {Resolved} exact duplicate groups in bulk, skipped {Skipped}, trash requested: {Trash}",
            resolved.Count,
            skipped,
            request.Options.MoveToTrash);
        return new ResolveExactGroupsResult(resolved, skipped, members);
    }
}

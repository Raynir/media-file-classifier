using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Duplicates.Review;
using MediatR;

namespace MediaFileClassifier.UseCases.Duplicates.Resolution.BulkResolution;

/// <summary>
/// Plans "Resolve all exact groups" (E12-S04-T05): every open Exact group with the keeper the rules suggest, the other
/// members' paths and the space they waste. Groups where no member can be kept are left out. Nothing is written.
/// </summary>
/// <param name="KeeperOrder">The library's keeper rule order, or <see langword="null"/> for the default order.</param>
public sealed record GetBulkResolutionPlanQuery(IReadOnlyList<KeeperRule>? KeeperOrder = null) : IRequest<BulkResolutionPlan>;

/// <summary>
/// One group of the bulk plan.
/// </summary>
/// <param name="GroupId">The group.</param>
/// <param name="KeeperId">The suggested keeper.</param>
/// <param name="OtherPaths">The paths of the other members, which are removed.</param>
/// <param name="WastedBytes">The space the other members take.</param>
/// <param name="MemberIds">Every member the plan showed; the group is skipped if its members differ when it is resolved.</param>
public sealed record BulkResolutionGroup(
    Id<DuplicateGroup> GroupId,
    Id<MediaItem> KeeperId,
    IReadOnlyList<string> OtherPaths,
    long WastedBytes,
    IReadOnlyList<Id<MediaItem>>? MemberIds = null);

/// <summary>
/// The plan of "Resolve all exact groups".
/// </summary>
/// <param name="Groups">The groups to resolve.</param>
/// <param name="SkippedGroups">Open Exact groups left out because no member can be kept.</param>
public sealed record BulkResolutionPlan(IReadOnlyList<BulkResolutionGroup> Groups, int SkippedGroups)
{
    /// <summary>Gets the plan of no library.</summary>
    public static BulkResolutionPlan Empty { get; } = new([], 0);

    /// <summary>Gets how many files are removed from the library: every member but the keepers.</summary>
    public int FileCount => Groups.Sum(group => group.OtherPaths.Count);

    /// <summary>Gets the space the removed files take.</summary>
    public long WastedBytes => Groups.Sum(group => group.WastedBytes);

    /// <summary>Gets the paths of every file to remove, group by group.</summary>
    public IEnumerable<string> Paths => Groups.SelectMany(group => group.OtherPaths);
}

/// <summary>
/// Handles <see cref="GetBulkResolutionPlanQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="sender">Loads each group with its suggested keeper.</param>
public sealed class GetBulkResolutionPlanQueryHandler(ILibrarySession session, ISender sender) : IRequestHandler<GetBulkResolutionPlanQuery, BulkResolutionPlan>
{
    /// <inheritdoc />
    public async Task<BulkResolutionPlan> Handle(GetBulkResolutionPlanQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return BulkResolutionPlan.Empty;
        }

        var summaries = await library.Duplicates.GetSummariesAsync(DuplicateGroupState.Open, cancellationToken).ConfigureAwait(false);
        List<BulkResolutionGroup> groups = [];
        var skipped = 0;
        foreach (var summary in summaries.Where(summary => summary.Type == DuplicateGroupType.Exact))
        {
            // The same keeper the comparison suggests, so bulk and one-by-one resolving agree.
            var detail = await sender.Send(new GetDuplicateGroupQuery(summary.Id, request.KeeperOrder), cancellationToken).ConfigureAwait(false);
            if (detail?.Suggestion is not { } suggestion
                || detail.Members.FirstOrDefault(member => member.ItemId == suggestion.ItemId) is not { IsAvailable: true }
                || detail.Members.Count < 2)
            {
                skipped++;
                continue;
            }

            Id<MediaItem>[] others = [.. detail.Members.Select(member => member.ItemId).Where(id => id != suggestion.ItemId)];
            var paths = await DuplicateMemberPaths.GetAsync(library, others, cancellationToken).ConfigureAwait(false);
            groups.Add(new BulkResolutionGroup(
                summary.Id,
                suggestion.ItemId,
                [.. others.Select(id => paths.TryGetValue(id, out var path) ? path.DisplayPath : string.Empty)],
                detail.Members.Where(member => member.ItemId != suggestion.ItemId).Sum(member => member.SizeBytes),
                [.. detail.Members.Select(member => member.ItemId)]));
        }

        return new BulkResolutionPlan(groups, skipped);
    }
}

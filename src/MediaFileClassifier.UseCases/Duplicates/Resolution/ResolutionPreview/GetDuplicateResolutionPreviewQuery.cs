using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionPreview;

/// <summary>
/// Gets what the resolve dialog shows before a group is resolved (E12-S04-T03): each member's file and whether it can be
/// kept, and the metadata conflicts a merge into the keeper would leave. Nothing is written.
/// </summary>
/// <param name="GroupId">The group.</param>
/// <param name="KeeperId">The member to keep.</param>
public sealed record GetDuplicateResolutionPreviewQuery(Id<DuplicateGroup> GroupId, Id<MediaItem> KeeperId)
    : IRequest<DuplicateResolutionPreview?>;

/// <summary>
/// What resolving a group with a keeper would do.
/// </summary>
/// <param name="GroupId">The group.</param>
/// <param name="KeeperId">The keeper.</param>
/// <param name="Members">The members, the keeper first.</param>
/// <param name="Conflicts">The fields where the others have user values other than the keeper's after a merge.</param>
public sealed record DuplicateResolutionPreview(
    Id<DuplicateGroup> GroupId,
    Id<MediaItem> KeeperId,
    IReadOnlyList<DuplicateResolutionPreviewMember> Members,
    IReadOnlyList<MetadataMergeConflict> Conflicts)
{
    /// <summary>
    /// Gets the keeper.
    /// </summary>
    public DuplicateResolutionPreviewMember Keeper => Members[0];

    /// <summary>
    /// Gets every member but the keeper.
    /// </summary>
    public IReadOnlyList<DuplicateResolutionPreviewMember> Others => [.. Members.Skip(1)];
}

/// <summary>
/// One member in a <see cref="DuplicateResolutionPreview"/>.
/// </summary>
/// <param name="ItemId">The item.</param>
/// <param name="FileName">File name with its extension.</param>
/// <param name="SizeBytes">File size.</param>
/// <param name="DisplayPath">The path shown to the user.</param>
/// <param name="FullPath">The full path, or <see langword="null"/> where folders aren't paths; such a file can't go to the trash.</param>
/// <param name="IsAvailable">Whether the file can be kept: it isn't Missing or Excluded and its folder isn't offline.</param>
/// <param name="HasPairedRaw">Whether a RAW file is hidden behind the file (MFC-675).</param>
public sealed record DuplicateResolutionPreviewMember(
    Id<MediaItem> ItemId,
    string FileName,
    long SizeBytes,
    string DisplayPath,
    string? FullPath,
    bool IsAvailable,
    bool HasPairedRaw = false);

/// <summary>
/// Handles <see cref="GetDuplicateResolutionPreviewQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="clock">Gives the time the merge is tried at.</param>
public sealed class GetDuplicateResolutionPreviewQueryHandler(ILibrarySession session, TimeProvider clock)
    : IRequestHandler<GetDuplicateResolutionPreviewQuery, DuplicateResolutionPreview?>
{
    /// <summary>
    /// Builds the preview.
    /// </summary>
    /// <param name="request">The query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview, or <see langword="null"/> when the group isn't open, the keeper isn't a member, or fewer than
    /// two members are left.</returns>
    public async Task<DuplicateResolutionPreview?> Handle(GetDuplicateResolutionPreviewQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library
            || await library.Duplicates.GetAsync(request.GroupId, cancellationToken).ConfigureAwait(false) is not { State: DuplicateGroupState.Open } group)
        {
            return null;
        }

        var memberIds = (await library.Duplicates.GetMembersAsync(group.Id, cancellationToken).ConfigureAwait(false))
            .Select(member => member.ItemId)
            .ToList();
        if (!memberIds.Contains(request.KeeperId))
        {
            return null;
        }

        // The keeper first, then the others in the group's order.
        Id<MediaItem>[] ids = [request.KeeperId, .. memberIds.Where(id => id != request.KeeperId)];
        var summaries = (await library.Items.GetSummariesByIdsAsync(ids, cancellationToken).ConfigureAwait(false)).ToDictionary(summary => summary.Id);
        var paths = await DuplicateMemberPaths.GetAsync(library, ids, cancellationToken).ConfigureAwait(false);
        var members = new List<DuplicateResolutionPreviewMember>();
        foreach (var id in ids)
        {
            if (!summaries.TryGetValue(id, out var summary) || !paths.TryGetValue(id, out var path))
            {
                continue;
            }

            members.Add(new DuplicateResolutionPreviewMember(
                id,
                summary.FileName,
                summary.SizeBytes,
                path.DisplayPath,
                path.FullPath,
                summary.Status is not (MediaItemStatus.Missing or MediaItemStatus.Excluded) && !summary.IsFolderOffline,
                summary.HasPairedRaw));
        }

        if (members.Count < 2 || members[0].ItemId != request.KeeperId)
        {
            return null;
        }

        // The merge runs on copies loaded for this query and is never saved: it only finds the conflicts.
        // As MergeMetadataCommand does it: a hidden RAW file's metadata is on its picture, and it has nothing of its own to give.
        Id<MediaItem>[] memberItems = [.. members.Select(member => member.ItemId)];
        var mains = await library.Pairs.GetMainItemsAsync(memberItems, cancellationToken).ConfigureAwait(false);
        var target = mains.GetValueOrDefault(request.KeeperId, request.KeeperId);
        var metadata = await library.Metadata.GetManyAsync([.. memberItems.Append(target).Distinct()], cancellationToken).ConfigureAwait(false);
        IReadOnlyList<MetadataMergeConflict> conflicts = [];
        if (metadata.TryGetValue(target, out var keeper))
        {
            var others = memberItems.Skip(1).Where(id => id != target && !mains.ContainsKey(id) && metadata.ContainsKey(id)).Select(id => metadata[id]).ToList();
            if (others.Count > 0)
            {
                conflicts = MetadataMerge.Apply(keeper, others, clock.GetUtcNow()).Conflicts;
            }
        }

        return new DuplicateResolutionPreview(group.Id, request.KeeperId, members, conflicts);
    }
}

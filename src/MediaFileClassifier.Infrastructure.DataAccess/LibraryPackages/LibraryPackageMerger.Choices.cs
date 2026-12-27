using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <content>
/// The user's choices about conflicts (D935).
/// </content>
internal sealed partial class LibraryPackageMerger
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Id<MediaItem>>> TakeIncomingAsync(
        IReadOnlyList<PackageMergeConflict> conflicts,
        MetadataOperation operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        ArgumentNullException.ThrowIfNull(operation);
        if (conflicts.Count == 0)
        {
            return [];
        }

        var changed = await writer.ExecuteAsync(
            async (db, token) =>
            {
                var now = timeProvider.GetUtcNow();
                var written = new List<Id<MediaItem>>();
                // Of two choices about the same value, the one changed last wins.
                foreach (var group in conflicts.OrderBy(conflict => conflict.IncomingChangedAt).GroupBy(conflict => conflict.TargetItemId))
                {
                    var target = group.Key;
                    var item = await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(entity => entity.Id == target, token).ConfigureAwait(false);
                    if (item is null || item.Status == MediaItemStatus.Excluded)
                    {
                        continue;
                    }

                    if (group.Any(conflict => conflict.Kind is PackageConflictKind.UserValue or PackageConflictKind.Tag or PackageConflictKind.CustomField))
                    {
                        var metadata = await ItemMetadataRepository.LoadExistingAsync(db, target, token).ConfigureAwait(false);
                        var before = MetadataSnapshot.Of(metadata, operation.KeepsTagLayers);
                        foreach (var conflict in group)
                        {
                            if (conflict is { Kind: PackageConflictKind.UserValue, Field: { } field, Incoming: { } value })
                            {
                                metadata.EditValue(field, value, now);
                            }
                            else if (conflict is { Kind: PackageConflictKind.CustomField, CustomFieldId: { } customField }
                                && CustomFieldValue.FromLogValue(conflict.Incoming) is { } customValue)
                            {
                                metadata.SetCustomValue(customField, customValue, now);
                            }
                            else if (conflict is { Kind: PackageConflictKind.Tag, Tag: { } tag })
                            {
                                if (conflict.IncomingFlag == true)
                                {
                                    metadata.AddTag(tag, now, conflict.IncomingOtherForm, conflict.IncomingIsOtherFormDerived);
                                }
                                else
                                {
                                    metadata.RejectTag(tag, now);
                                }
                            }
                        }

                        await ItemMetadataRepository.ReplaceAsync(db, metadata, before, operation, now, token).ConfigureAwait(false);
                    }

                    foreach (var conflict in group)
                    {
                        if (conflict is { Kind: PackageConflictKind.Favorite, IncomingFlag: { } favorite })
                        {
                            item.SetFavorite(favorite, now);
                        }
                        else if (conflict.Kind == PackageConflictKind.ReviewStatus)
                        {
                            if (conflict.IncomingFlag == true)
                            {
                                // Reviewed before outcomes were stored counts as accepted.
                                item.MarkReviewed(conflict.IncomingOutcome ?? ReviewOutcome.Accepted, now);
                            }
                            else
                            {
                                item.MarkUnreviewed(now);
                            }
                        }
                    }

                    await db.MediaItems.Where(entity => entity.Id == target).ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(entity => entity.IsFavorite, item.IsFavorite)
                            .SetProperty(entity => entity.FavoriteChangedAt, item.FavoriteChangedAt)
                            .SetProperty(entity => entity.ReviewStatus, item.ReviewStatus)
                            .SetProperty(entity => entity.ReviewOutcome, item.ReviewOutcome)
                            .SetProperty(entity => entity.ReviewStatusChangedAt, item.ReviewStatusChangedAt),
                        token).ConfigureAwait(false);
                    written.Add(target);
                }

                return written;
            },
            cancellationToken).ConfigureAwait(false);
        if (changed.Count > 0)
        {
            await AnnounceAsync(new PackageMergeCommit()).ConfigureAwait(false);
        }

        return changed;
    }
}

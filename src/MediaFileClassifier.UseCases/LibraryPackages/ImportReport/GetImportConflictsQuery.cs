using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediatR;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportReport;

/// <summary>
/// Reads the report's conflicts with what the library holds now for each (E07-S09-T04): the report stores only the
/// package's value, so "Yours" follows later edits.
/// </summary>
public sealed record GetImportConflictsQuery : IRequest<IReadOnlyList<ImportConflictEntry>>;

/// <summary>
/// One conflict and the library's current side of it.
/// </summary>
/// <param name="Conflict">The stored conflict, with the package's value.</param>
/// <param name="Item">The library item, or <see langword="null"/> when it is gone or was removed from the library.</param>
/// <param name="CurrentValue">A field conflict's current value; <see langword="null"/> when the field is empty now.</param>
/// <param name="CurrentFlag">Whether the item has the tag, is a favourite, or is reviewed, for those kinds.</param>
/// <param name="CurrentOutcome">A review conflict's current outcome.</param>
/// <param name="CurrentChangedAt">When the library's side last changed, when known.</param>
public sealed record ImportConflictEntry(
    PackageImportConflict Conflict,
    MediaItem? Item,
    FieldValue? CurrentValue = null,
    bool? CurrentFlag = null,
    ReviewOutcome? CurrentOutcome = null,
    DateTimeOffset? CurrentChangedAt = null);

/// <summary>
/// Handles <see cref="GetImportConflictsQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetImportConflictsQueryHandler(ILibrarySession session)
    : IRequestHandler<GetImportConflictsQuery, IReadOnlyList<ImportConflictEntry>>
{
    private const int PageSize = 500;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ImportConflictEntry>> Handle(GetImportConflictsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return [];
        }

        var conflicts = await library.ImportReport.GetConflictsAsync(cancellationToken).ConfigureAwait(false);
        var items = new Dictionary<Id<MediaItem>, MediaItem>();
        var metadata = new Dictionary<Id<MediaItem>, ItemMetadata>();
        foreach (var ids in conflicts.Select(conflict => conflict.ItemId).Distinct().Chunk(PageSize))
        {
            foreach (var item in await library.Items.GetByIdsAsync(ids, cancellationToken).ConfigureAwait(false))
            {
                if (item.Status != MediaItemStatus.Excluded)
                {
                    items[item.Id] = item;
                }
            }

            foreach (var (id, value) in await library.Metadata.GetManyAsync(ids, cancellationToken).ConfigureAwait(false))
            {
                metadata[id] = value;
            }
        }

        return [.. conflicts.Select(conflict => Describe(conflict, items.GetValueOrDefault(conflict.ItemId), metadata.GetValueOrDefault(conflict.ItemId)))];
    }

    private static ImportConflictEntry Describe(PackageImportConflict conflict, MediaItem? item, ItemMetadata? metadata)
    {
        if (item is null)
        {
            return new(conflict, null);
        }

        return conflict.Kind switch
        {
            PackageConflictKind.UserValue when conflict.Field is { } field =>
                new(conflict, item, CurrentValue: metadata?.GetEffectiveValue(field)?.Value, CurrentChangedAt: metadata?.GetUserValue(field)?.UpdatedAt),
            PackageConflictKind.Tag when conflict.Tag is { } tag =>
                new(conflict, item, CurrentFlag: metadata?.GetEffectiveTags().Any(current => current.Tag == tag) == true),
            PackageConflictKind.Favorite => new(conflict, item, CurrentFlag: item.IsFavorite, CurrentChangedAt: item.FavoriteChangedAt),
            PackageConflictKind.ReviewStatus =>
                new(conflict, item, CurrentFlag: item.ReviewStatus == ReviewStatus.Reviewed, CurrentOutcome: item.ReviewOutcome, CurrentChangedAt: item.ReviewStatusChangedAt),
            _ => new(conflict, item),
        };
    }
}

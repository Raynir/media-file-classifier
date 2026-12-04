using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.GetReviewTiles;

/// <summary>
/// One tag of a review tile.
/// </summary>
/// <param name="Value">The tag.</param>
/// <param name="IsAi">Whether it is an AI value not confirmed by the user (shown with the provenance tone).</param>
public sealed record ReviewTileTag(string Value, bool IsAi);

/// <summary>
/// What a tile of the review grid shows for an item (E08-S04-T01, D633).
/// </summary>
/// <param name="Summary">The item, for the thumbnail, the badges and availability.</param>
/// <param name="Title">The effective title, or <see langword="null"/> when there is none.</param>
/// <param name="TitleIsAi">Whether the title is an unconfirmed AI value.</param>
/// <param name="Description">The effective description, or <see langword="null"/>.</param>
/// <param name="Tags">The effective tags, in order.</param>
/// <param name="Model">The model of the AI values, or <see langword="null"/> when none are AI.</param>
public sealed record ReviewTileData(
    MediaItemSummary Summary,
    string? Title,
    bool TitleIsAi,
    string? Description,
    IReadOnlyList<ReviewTileTag> Tags,
    string? Model);

/// <summary>
/// Reads what the tiles of one review page show, for the items in the given order.
/// </summary>
/// <param name="ItemIds">The items of the page. One that no longer exists is left out.</param>
public sealed record GetReviewTilesQuery(IReadOnlyList<Id<MediaItem>> ItemIds) : IRequest<IReadOnlyList<ReviewTileData>>;

/// <summary>
/// Handles <see cref="GetReviewTilesQuery"/> with one query per table.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetReviewTilesQueryHandler(ILibrarySession session) : IRequestHandler<GetReviewTilesQuery, IReadOnlyList<ReviewTileData>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewTileData>> Handle(GetReviewTilesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library || request.ItemIds.Count == 0)
        {
            return [];
        }

        var summaries = (await library.Items.GetSummariesByIdsAsync(request.ItemIds, cancellationToken).ConfigureAwait(false))
            .ToDictionary(summary => summary.Id);
        var metadata = await library.Metadata.GetManyAsync(request.ItemIds, cancellationToken).ConfigureAwait(false);
        var models = (await library.Models.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(model => model.Id);
        var tiles = new List<ReviewTileData>(request.ItemIds.Count);
        foreach (var id in request.ItemIds)
        {
            if (!summaries.TryGetValue(id, out var summary))
            {
                continue;
            }

            var item = metadata.GetValueOrDefault(id);
            var title = item?.GetEffectiveValue(DescriptiveField.Title);
            var description = item?.GetEffectiveValue(DescriptiveField.Description);
            var tags = item?.GetEffectiveTags() ?? [];
            var modelId = title?.Source == MetadataSource.AI ? title.ModelId : tags.FirstOrDefault(tag => tag.Source == MetadataSource.AI)?.ModelId;
            tiles.Add(new ReviewTileData(
                summary,
                title?.Value.Text,
                title?.Source == MetadataSource.AI,
                description?.Value.Text,
                [.. tags.Select(tag => new ReviewTileTag(tag.Tag.Value, tag.Source == MetadataSource.AI))],
                modelId is { } known && models.TryGetValue(known, out var model) ? model.ModelName : null));
        }

        return tiles;
    }
}

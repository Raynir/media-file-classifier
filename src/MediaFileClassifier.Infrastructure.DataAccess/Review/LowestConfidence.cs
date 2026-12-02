using System.Globalization;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Review;

/// <summary>
/// The stored lowest AI confidence of an item (<c>media_item.lowest_confidence</c>, library schema 24), which orders the
/// review queue by confidence with an index instead of reading every queued item (E08-S05-T03, D620).
/// </summary>
/// <remarks>
/// The value is the lowest confidence among the item's AI field values and AI tags from active, completed, unrejected
/// runs, the runs that make up its AI results, leaving out a field value the user has set and a tag the user has
/// rejected (they don't show as AI values, D638). It is rewritten whenever the item's metadata is written
/// (<see cref="RefreshAsync"/>), and <see cref="NoConfidence"/> stands for "no scored value". Whole-item writes leave
/// the column alone, like the review columns (D621).
/// </remarks>
internal static class LowestConfidence
{
    /// <summary>
    /// Name of the shadow property.
    /// </summary>
    public const string Property = "LowestConfidence";

    /// <summary>
    /// The stored value of an item with no scored AI value: above every confidence, so such items sort last.
    /// </summary>
    public const double NoConfidence = 2;

    private static readonly string Completed = ((int)AnalysisRunStatus.Completed).ToString(CultureInfo.InvariantCulture);
    private static readonly string Ai = ((int)MetadataSource.AI).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Stores the lowest confidence of an item from its current rows. Call it after the item's AI rows are written, in
    /// the same transaction.
    /// </summary>
    /// <param name="db">The context.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the value is stored.</returns>
    public static Task RefreshAsync(LibraryDbContext db, Id<MediaItem> itemId, CancellationToken cancellationToken)
    {
        // The item ID is a GUID text, so it is a parameter like every other value.
#pragma warning disable EF1002 // Risk of vulnerability to SQL injection: the text holds only constants, every value is a parameter.
        return db.Database.ExecuteSqlRawAsync(
            $"""
            UPDATE "media_item" SET "lowest_confidence" = coalesce((SELECT min(c) FROM (
                SELECT v."confidence" AS c FROM "ai_field_value" v JOIN "analysis_run" r ON r."id" = v."run_id"
                    WHERE v."item_id" = $id AND v."confidence" IS NOT NULL
                        AND NOT EXISTS (SELECT 1 FROM "user_field_value" u WHERE u."item_id" = v."item_id" AND u."field" = v."field")
                        AND r."is_active" = 1 AND r."status" = {Completed} AND r."rejected_at" IS NULL
                UNION ALL
                SELECT t."confidence" FROM "tag_assignment" t JOIN "analysis_run" r ON r."id" = t."run_id"
                    WHERE t."item_id" = $id AND t."source" = {Ai} AND t."confidence" IS NOT NULL
                        AND NOT EXISTS (SELECT 1 FROM "tag_rejection" x WHERE x."item_id" = t."item_id" AND x."tag_key" = t."tag_key")
                        AND r."is_active" = 1 AND r."status" = {Completed} AND r."rejected_at" IS NULL)), {NoConfidence.ToString(CultureInfo.InvariantCulture)})
            WHERE "id" = $id
            """,
            [new SqliteParameter("$id", itemId.Value.ToString())],
            cancellationToken);
#pragma warning restore EF1002
    }

    /// <summary>
    /// Resets the stored value of items whose AI results were removed.
    /// </summary>
    /// <param name="db">The context.</param>
    /// <param name="itemIds">The items.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the values are reset.</returns>
    public static Task ResetAsync(LibraryDbContext db, IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken) =>
        db.MediaItems
            .Where(item => itemIds.Contains(item.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => EF.Property<double>(item, Property), NoConfidence), cancellationToken);
}

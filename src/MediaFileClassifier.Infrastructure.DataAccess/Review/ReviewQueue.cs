using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Review;

/// <summary>
/// Reads the review queue with keyset SQL on <c>ix_media_item_review_queue</c> (review_status, status, imported_at, id):
/// the index gives the queue order, so the next item is the first index entry that passes the AI-results and scope checks.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every value is a parameter; the text holds only code-built SQL and numbers.")]
internal sealed class ReviewQueue(LibraryConnectionFactory connections) : IReviewQueue
{
    private const int MaxLimit = 1000;

    // Each number is formatted by the code itself; every value from outside is a parameter.
    private static readonly string Indexed = ((int)MediaItemStatus.Indexed).ToString(CultureInfo.InvariantCulture);
    private static readonly string Unreviewed = ((int)ReviewStatus.Unreviewed).ToString(CultureInfo.InvariantCulture);
    private static readonly string Reviewed = ((int)ReviewStatus.Reviewed).ToString(CultureInfo.InvariantCulture);
    private static readonly string Completed = ((int)AnalysisRunStatus.Completed).ToString(CultureInfo.InvariantCulture);
    private static readonly string Ai = ((int)MetadataSource.AI).ToString(CultureInfo.InvariantCulture);

    // The item has AI results to review: an active, completed run that isn't rejected (AnalysisRun.ProvidesAiLayer).
    private static readonly string HasAiResults = $"""
        EXISTS (SELECT 1 FROM "analysis_run" r WHERE r."item_id" = m."id" AND r."is_active" = 1
            AND r."status" = {Completed} AND r."rejected_at" IS NULL)
        """;

    /// <inheritdoc />
    public async Task<ReviewQueuePosition?> GetNextAsync(
        ReviewQueueScope scope,
        ReviewQueueOrder order = ReviewQueueOrder.NewestImportFirst,
        ReviewQueuePosition? after = null,
        CancellationToken cancellationToken = default) =>
        (await GetPageAsync(scope, order, after, 1, cancellationToken).ConfigureAwait(false)) is [var next] ? next : null;

    /// <inheritdoc />
    public Task<IReadOnlyList<ReviewQueuePosition>> GetPageAsync(
        ReviewQueueScope scope,
        ReviewQueueOrder order,
        ReviewQueuePosition? after,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxLimit);
        var newestFirst = order switch
        {
            ReviewQueueOrder.NewestImportFirst => true,
            ReviewQueueOrder.OldestImportFirst => false,
            ReviewQueueOrder.LowestConfidenceFirst => true,
            _ => throw new ArgumentOutOfRangeException(nameof(order), order, "Unknown review queue order."),
        };

        return connections.ReadAsync<IReadOnlyList<ReviewQueuePosition>>(
            async (db, token) =>
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                if (order == ReviewQueueOrder.LowestConfidenceFirst)
                {
                    command.CommandText = BuildConfidencePageSql(command, scope, after, limit);
                    return await ReadPositionsAsync(command, token).ConfigureAwait(false);
                }

                var sql = new StringBuilder($"""
                    SELECT m."id", m."imported_at" FROM "media_item" m
                    WHERE m."review_status" = {Unreviewed} AND m."status" = {Indexed} AND {HasAiResults}
                    """);
                AppendScope(sql, command, scope);
                if (after is not null)
                {
                    // Row-value comparison keeps the keyset on the index: (imported_at, id) after the cursor.
                    var comparison = newestFirst ? "<" : ">";
                    sql.Append(CultureInfo.InvariantCulture, $"""

                        AND (m."imported_at", m."id") {comparison} ({AddParameter(command, after.ImportedAt.ToUnixTimeMilliseconds())}, {AddParameter(command, after.ItemId.Value.ToString())})
                        """);
                }

                var direction = newestFirst ? "DESC" : "ASC";
                sql.Append(CultureInfo.InvariantCulture, $"""

                    ORDER BY m."imported_at" {direction}, m."id" {direction}
                    LIMIT {limit}
                    """);
                command.CommandText = sql.ToString();
                return await ReadPositionsAsync(command, token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> HasConfidenceAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync(
            async (db, token) =>
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = $"""
                    SELECT EXISTS (SELECT 1 FROM "ai_field_value" WHERE "confidence" IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM "tag_assignment" WHERE "source" = {Ai} AND "confidence" IS NOT NULL)
                    """;
                return Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture) != 0;
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<ReviewProgress> GetProgressAsync(ReviewQueueScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);

        return connections.ReadAsync(
            async (db, token) =>
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                var sql = new StringBuilder($"""
                    SELECT
                        count(*) FILTER (WHERE m."review_status" = {Reviewed}),
                        count(*) FILTER (WHERE m."review_status" = {Unreviewed} AND {HasAiResults})
                    FROM "media_item" m
                    WHERE m."status" = {Indexed}
                    """);
                AppendScope(sql, command, scope);
                command.CommandText = sql.ToString();

                await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
                await reader.ReadAsync(token).ConfigureAwait(false);
                return new ReviewProgress(reader.GetInt32(0), reader.GetInt32(1));
            },
            cancellationToken);
    }

    // The lowest confidence among the item's AI field values and AI tags from active, completed, unrejected runs
    // (the runs HasAiResults looks at), or NULL when none of them has a score.
    private static string LowestConfidenceOf(string itemId) => $"""
        (SELECT min(c) FROM (
            SELECT v."confidence" AS c FROM "ai_field_value" v JOIN "analysis_run" r ON r."id" = v."run_id"
                WHERE v."item_id" = {itemId} AND v."confidence" IS NOT NULL
                    AND r."is_active" = 1 AND r."status" = {Completed} AND r."rejected_at" IS NULL
            UNION ALL
            SELECT t."confidence" FROM "tag_assignment" t JOIN "analysis_run" r ON r."id" = t."run_id"
                WHERE t."item_id" = {itemId} AND t."source" = {Ai} AND t."confidence" IS NOT NULL
                    AND r."is_active" = 1 AND r."status" = {Completed} AND r."rejected_at" IS NULL))
        """;

    // Order: scored items by confidence ascending, then unscored ones; ties by newest import, then larger ID. The cursor's
    // confidence is looked up by its item ID, so a position needs no score of its own. Nothing indexes the computed
    // score, so this reads the whole queue of the scope (see ReviewQueueBenchmarkTests).
    private static string BuildConfidencePageSql(DbCommand command, ReviewQueueScope scope, ReviewQueuePosition? after, int limit)
    {
        var inner = new StringBuilder($"""
            SELECT m."id" AS id, m."imported_at" AS imported_at, {LowestConfidenceOf("m.\"id\"")} AS c FROM "media_item" m
            WHERE m."review_status" = {Unreviewed} AND m."status" = {Indexed} AND {HasAiResults}
            """);
        AppendScope(inner, command, scope);

        var sql = new StringBuilder($"""
            WITH q AS MATERIALIZED ({inner})
            SELECT q.id, q.imported_at FROM q
            """);
        if (after is not null)
        {
            var afterId = AddParameter(command, after.ItemId.Value.ToString());
            var afterAt = AddParameter(command, after.ImportedAt.ToUnixTimeMilliseconds());
            var afterScore = LowestConfidenceOf(afterId);
            sql.Append(CultureInfo.InvariantCulture, $"""

                WHERE (q.c IS NULL) > ({afterScore} IS NULL)
                    OR ((q.c IS NULL) = ({afterScore} IS NULL) AND (q.c > {afterScore}
                        OR (q.c IS {afterScore} AND (q.imported_at < {afterAt} OR (q.imported_at = {afterAt} AND q.id < {afterId})))))
                """);
        }

        sql.Append(CultureInfo.InvariantCulture, $"""

            ORDER BY q.c IS NULL, q.c, q.imported_at DESC, q.id DESC
            LIMIT {limit}
            """);
        return sql.ToString();
    }

    private static async Task<IReadOnlyList<ReviewQueuePosition>> ReadPositionsAsync(DbCommand command, CancellationToken token)
    {
        var positions = new List<ReviewQueuePosition>();
        await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            positions.Add(new ReviewQueuePosition(
                new Id<MediaItem>(Guid.Parse(reader.GetString(0))),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1))));
        }

        return positions;
    }

    private static void AppendScope(StringBuilder sql, DbCommand command, ReviewQueueScope scope)
    {
        switch (scope)
        {
            case ReviewQueueScope.LibraryScope:
                break;

            case ReviewQueueScope.WithSuggestionsScope:
                sql.Append("""

                    AND (EXISTS (SELECT 1 FROM "tag_suggestion" s WHERE s."item_id" = m."id")
                        OR EXISTS (SELECT 1 FROM "user_field_value" u WHERE u."item_id" = m."id" AND u."suggestion_run_id" IS NOT NULL))
                    """);
                break;

            case ReviewQueueScope.FolderScope folder:
                sql.Append(CultureInfo.InvariantCulture, $"""

                    AND m."folder_id" = {AddParameter(command, folder.FolderId.Value.ToString())}
                    """);
                if (SqlLike.SubfolderPattern(folder.Subfolder) is { } pattern)
                {
                    sql.Append(CultureInfo.InvariantCulture, $"""

                        AND {LibraryConnectionFactory.FoldCase}(m."path") LIKE {AddParameter(command, pattern)} ESCAPE '{SqlLike.EscapeCharacter}'
                        """);
                }

                break;

            case ReviewQueueScope.ItemsScope items:
                // One JSON parameter, so any number of items fits (SQLite caps the parameter count).
                var json = JsonSerializer.Serialize(items.ItemIds.Select(id => id.Value.ToString()).ToArray(), DataAccessJsonContext.Default.StringArray);
                sql.Append(CultureInfo.InvariantCulture, $"""

                    AND m."id" IN (SELECT "value" FROM json_each({AddParameter(command, json)}))
                    """);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown review queue scope.");
        }
    }

    private static string AddParameter(DbCommand command, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$p" + command.Parameters.Count.ToString(CultureInfo.InvariantCulture);
        parameter.Value = value;
        command.Parameters.Add(parameter);
        return parameter.ParameterName;
    }
}

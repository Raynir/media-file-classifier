using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Review;

/// <summary>
/// Reads the review queue with keyset SQL on <c>ix_media_item_review_queue</c> (review_status, status, imported_at, id), or
/// <c>ix_media_item_review_confidence</c> (…, lowest_confidence, …) for the confidence order:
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
    private static readonly string NoConfidence = LowestConfidence.NoConfidence.ToString(CultureInfo.InvariantCulture);

    // A RAW file hidden behind its picture is reviewed with the picture (E03-S08-T06).
    private static readonly string Shown = HiddenItems.IsShown("m");

    // The item has AI results to review: an active, completed run that isn't rejected (AnalysisRun.ProvidesAiLayer).
    private static readonly string HasAiResults = $"""
        EXISTS (SELECT 1 FROM "analysis_run" r WHERE r."item_id" = m."id" AND r."is_active" = 1
            AND r."status" = {Completed} AND r."rejected_at" IS NULL)
        """;

    // E08-S06 (DNEW-5): the New suggestions scope holds indexed items with a pending suggestion (a flagged user field
    // value or a tag suggestion) or a staged run, whether or not they are reviewed.
    // Both start from the few items with suggestions rather than check every item: ix_analysis_run_staged holds only
    // staged runs (about 1.4 ms instead of 160 ms for 200,000 items with 150 suggestions).
    private static readonly string HasStagedRun = """
        m."id" IN (SELECT r."item_id" FROM "analysis_run" r WHERE r."is_staged" = 1)
        """;

    private static readonly string HasSuggestions = """
        m."id" IN (
            SELECT s."item_id" FROM "tag_suggestion" s
            UNION SELECT u."item_id" FROM "user_field_value" u WHERE u."suggestion_run_id" IS NOT NULL
            UNION SELECT r."item_id" FROM "analysis_run" r WHERE r."is_staged" = 1)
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
                    WHERE {QueueCondition(scope)}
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
                    SELECT EXISTS (SELECT 1 FROM "media_item" m
                        WHERE m."review_status" = {Unreviewed} AND m."status" = {Indexed} AND m."lowest_confidence" < {NoConfidence} AND {Shown})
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
                // The suggestions scope has no reviewed part: what's left is all there is.
                var sql = new StringBuilder(scope is ReviewQueueScope.WithSuggestionsScope
                    ? $"""
                        SELECT 0, count(*) FROM "media_item" m
                        WHERE {QueueCondition(scope)}
                        """
                    : $"""
                        SELECT
                            count(*) FILTER (WHERE m."review_status" = {Reviewed}),
                            count(*) FILTER (WHERE m."review_status" = {Unreviewed} AND {HasAiResults})
                        FROM "media_item" m
                        WHERE m."status" = {Indexed} AND {Shown}
                        """);
                AppendScope(sql, command, scope);
                command.CommandText = sql.ToString();

                await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
                await reader.ReadAsync(token).ConfigureAwait(false);
                return new ReviewProgress(reader.GetInt32(0), reader.GetInt32(1));
            },
            cancellationToken);
    }

    // Which items are queued: unreviewed items with AI results, or for the suggestions scope, items with suggestions
    // (only those with a staged run, for the staged part).
    private static string QueueCondition(ReviewQueueScope scope) => scope switch
    {
        ReviewQueueScope.WithSuggestionsScope { StagedOnly: true } => $"""m."status" = {Indexed} AND {Shown} AND {HasStagedRun}""",
        ReviewQueueScope.WithSuggestionsScope => $"""m."status" = {Indexed} AND {Shown} AND {HasSuggestions}""",
        _ => $"""m."review_status" = {Unreviewed} AND m."status" = {Indexed} AND {Shown} AND {HasAiResults}""",
    };

    // Order: scored items by confidence ascending, then unscored ones (stored as LowestConfidence.NoConfidence); ties by
    // newest import, then larger ID. The cursor's score is read from its item by ID, so a position needs no score of its
    // own; a position without one is looked up, and an item deleted since reads as unscored. ix_media_item_review_confidence gives this order.
    private static string BuildConfidencePageSql(DbCommand command, ReviewQueueScope scope, ReviewQueuePosition? after, int limit)
    {
        var sql = new StringBuilder($"""
            SELECT m."id", m."imported_at", m."lowest_confidence" FROM "media_item" m
            WHERE {QueueCondition(scope)}
            """);
        AppendScope(sql, command, scope);
        if (after is not null)
        {
            var afterId = AddParameter(command, after.ItemId.Value.ToString());
            var afterAt = AddParameter(command, after.ImportedAt.ToUnixTimeMilliseconds());
            var afterScore = after.Confidence is { } score
                ? AddParameter(command, score)
                : $"""coalesce((SELECT a."lowest_confidence" FROM "media_item" a WHERE a."id" = {afterId}), {NoConfidence})""";
            sql.Append(CultureInfo.InvariantCulture, $"""

                AND m."lowest_confidence" >= {afterScore}
                AND (m."lowest_confidence" > {afterScore}
                    OR (m."lowest_confidence" = {afterScore}
                        AND (m."imported_at" < {afterAt} OR (m."imported_at" = {afterAt} AND m."id" < {afterId}))))
                """);
        }

        sql.Append(CultureInfo.InvariantCulture, $"""

            ORDER BY m."lowest_confidence", m."imported_at" DESC, m."id" DESC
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
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                reader.FieldCount > 2 ? reader.GetDouble(2) : null));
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
                // QueueCondition is the whole scope.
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

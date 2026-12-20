using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search;

/// <summary>
/// Stores video transcripts and keeps the <c>transcript_segment_text</c> keyword index of their segments (E06-S09-T04,
/// DNEW-9): each segment's text, folded like <c>search_text</c>, and the Russian stems of its words, under the
/// segment's <c>id</c> as rowid. Rows are written here, in the caller's transaction; the <c>transcript_segment_delete</c>
/// trigger removes them with their segment, also when the item is deleted.
/// </summary>
internal static class TranscriptSegmentIndex
{
    /// <summary>
    /// The BM25 weights of the text and stems columns: a match of the word itself ranks before a match of its stem only.
    /// </summary>
    private const string Weights = "1.0, 0.25";

    /// <summary>
    /// Replaces an item's transcript and segments and indexes the segments, in the caller's transaction.
    /// </summary>
    /// <param name="db">The writer's context.</param>
    /// <param name="transcript">The new transcript.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the rows are written.</returns>
    public static async Task ReplaceAsync(LibraryDbContext db, ItemTranscript transcript, CancellationToken cancellationToken)
    {
        var itemId = transcript.Transcript.ItemId;

        // The segments' index rows go with them, through the trigger.
        await db.TranscriptSegments.Where(segment => segment.ItemId == itemId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.Transcripts.Where(existing => existing.ItemId == itemId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        db.Transcripts.Add(transcript.Transcript);
        db.TranscriptSegments.AddRange(transcript.Segments);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        db.ChangeTracker.Clear();
        await IndexAsync(db, [itemId.ToString()], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the index rows of the items' segments, replacing what is there: the write path's fill, and a rebuild's.
    /// </summary>
    /// <param name="db">The writer's context.</param>
    /// <param name="itemIds">The items, as stored text.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the rows are written.</returns>
    public static async Task IndexAsync(LibraryDbContext db, IReadOnlyCollection<string> itemIds, CancellationToken cancellationToken)
    {
        var items = JsonSerializer.Serialize(itemIds);
        await db.Database.ExecuteSqlRawAsync(
            """
            DELETE FROM "transcript_segment_text"
            WHERE "rowid" IN (SELECT "id" FROM "transcript_segment" WHERE "item_id" IN (SELECT "value" FROM json_each({0})))
            """,
            [items],
            cancellationToken).ConfigureAwait(false);

        var segments = new List<(long Id, string Text)>();
        await using (var command = CreateCommand(
            db,
            """SELECT "id", "text" FROM "transcript_segment" WHERE "item_id" IN (SELECT "value" FROM json_each($items)) ORDER BY "id" """,
            [new SqliteParameter("$items", items)]))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                segments.Add((reader.GetInt64(0), reader.GetString(1)));
            }
        }

        if (segments.Count == 0)
        {
            return;
        }

        await using var insert = CreateCommand(
            db,
            """INSERT INTO "transcript_segment_text" ("rowid", "text", "stems") VALUES ($id, $text, $stems)""",
            [new SqliteParameter("$id", 0L), new SqliteParameter("$text", string.Empty), new SqliteParameter("$stems", DBNull.Value)]);
        foreach (var (id, text) in segments)
        {
            insert.Parameters["$id"].Value = id;
            insert.Parameters["$text"].Value = SearchSql.Fold(text);
            insert.Parameters["$stems"].Value = (object?)RussianStems.Of(text) ?? DBNull.Value;
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Finds each item's segment that best matches the search words, by BM25 over the words the search matched with:
    /// word prefixes and, for Russian words, their stems (<see cref="SearchSql.MatchTerm"/>), any of them.
    /// </summary>
    /// <param name="db">A reading context.</param>
    /// <param name="itemIds">The items.</param>
    /// <param name="terms">The search words.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The best segment of every item that has a matching one.</returns>
    public static async Task<IReadOnlyDictionary<Id<MediaItem>, TranscriptSegmentMatch>> FindBestAsync(
        LibraryDbContext db,
        IReadOnlyCollection<Id<MediaItem>> itemIds,
        IReadOnlyList<string> terms,
        CancellationToken cancellationToken)
    {
        var matches = new Dictionary<Id<MediaItem>, TranscriptSegmentMatch>();
        var searchable = terms.Where(SearchSql.IsSearchable).Distinct(StringComparer.Ordinal).ToList();
        if (itemIds.Count == 0 || searchable.Count == 0)
        {
            return matches;
        }

        // Each item's segments have consecutive IDs, since they're inserted together by the one writer; so one MATCH
        // pinned to that rowid range reads just the item's rows, instead of the terms' whole doclists.
        var ranges = new List<(Id<MediaItem> Item, long First, long Last)>();
        await using (var command = CreateCommand(
            db,
            """
            SELECT "item_id", min("id"), max("id") FROM "transcript_segment"
            WHERE "item_id" IN (SELECT "value" FROM json_each($items))
            GROUP BY "item_id"
            """,
            [new SqliteParameter("$items", JsonSerializer.Serialize(itemIds.Select(id => id.ToString()).Distinct(StringComparer.Ordinal)))]))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ranges.Add((Id<MediaItem>.Parse(reader.GetString(0)), reader.GetInt64(1), reader.GetInt64(2)));
            }
        }

        var match = string.Join(" OR ", searchable.Select(SearchSql.MatchTerm));
        await using var best = CreateCommand(
            db,
            $"""
            SELECT s."segment_index", s."start", s."end"
            FROM "transcript_segment_text" f
            JOIN "transcript_segment" s ON s."id" = f."rowid"
            WHERE "transcript_segment_text" MATCH $match AND f."rowid" BETWEEN $first AND $last AND s."item_id" = $item
            ORDER BY bm25("transcript_segment_text", {Weights}), s."segment_index"
            LIMIT 1
            """,
            [new SqliteParameter("$match", match), new SqliteParameter("$first", 0L), new SqliteParameter("$last", 0L), new SqliteParameter("$item", string.Empty)]);
        foreach (var (item, first, last) in ranges)
        {
            best.Parameters["$first"].Value = first;
            best.Parameters["$last"].Value = last;
            best.Parameters["$item"].Value = item.ToString();
            await using var reader = await best.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                matches[item] = new TranscriptSegmentMatch(
                    reader.GetInt32(0),
                    TimeSpan.FromMilliseconds(reader.GetInt64(1)),
                    TimeSpan.FromMilliseconds(reader.GetInt64(2)));
            }
        }

        return matches;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every value is a parameter; the text holds only code-built SQL.")]
    private static DbCommand CreateCommand(LibraryDbContext db, string text, IReadOnlyList<SqliteParameter> parameters)
    {
        var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = text;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.Parameters.AddRange(parameters.ToArray());
        return command;
    }
}

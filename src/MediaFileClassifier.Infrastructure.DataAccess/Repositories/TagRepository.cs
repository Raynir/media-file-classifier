using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using MediaFileClassifier.Infrastructure.DataAccess.Search;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Counts tags from <c>tag_assignment</c>.
/// </summary>
/// <param name="connections">Library connections.</param>
internal sealed class TagRepository(LibraryConnectionFactory connections) : ITagRepository
{
    // Below this many items one read is as quick as several.
    private const int ItemsPerPart = 5_000;

    // More parts gain nothing: the reads share the database's pages.
    private const int MaxParts = 4;

    /// <summary>
    /// The condition for an assignment <c>a</c> of an item <c>m</c> that shows its tag in lists and filters.
    /// </summary>
    internal static readonly string ShownSql =
        $"""m."status" <> {(int)MediaItemStatus.Excluded} AND {HiddenItems.IsShown("m")} AND {EffectiveTagSql.Condition("a")}""";

    private static readonly string CountsSql = $"""
        count(DISTINCT m."rowid") AS "Items",
        count(DISTINCT CASE WHEN a."source" = {(int)MetadataSource.AI} THEN m."rowid" END) AS "FromAi",
        count(DISTINCT CASE WHEN a."source" = {(int)MetadataSource.User} THEN m."rowid" END) AS "FromUser",
        count(DISTINCT CASE WHEN a."source" = {(int)MetadataSource.Technical} THEN m."rowid" END) AS "FromFile"
        """;

    // Goes from the items to their tags. By tag key, each of a million assignments would be looked up on a page of its own.
    private static readonly string OverviewSql = $"""
        SELECT a."tag_key" AS "Key", min(a."tag") AS "Tag",
            max(CASE WHEN a."is_other_form_derived" = 0 THEN a."other_form" END) AS "WrittenForm", max(a."other_form") AS "AnyForm",
            {CountsSql}
        FROM "media_item" m
        CROSS JOIN "tag_assignment" a ON a."item_id" = m."id"
        WHERE m."id" >= $from AND ($to IS NULL OR m."id" < $to) AND {ShownSql}
        GROUP BY a."tag_key"
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<TagUsage>> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var parts = await SplitAsync(cancellationToken).ConfigureAwait(false);
        var rows = await Task.WhenAll(parts.Select(part => connections.ReadAsync(
            (db, token) => db.Database.SqlQueryRaw<OverviewRow>(
                OverviewSql, new SqliteParameter("$from", part.From), new SqliteParameter("$to", (object?)part.To ?? DBNull.Value)).ToListAsync(token),
            cancellationToken))).ConfigureAwait(false);

        // The parts have no item in common, so their counts add up.
        var tags = new Dictionary<string, OverviewRow>(StringComparer.Ordinal);
        foreach (var row in rows.SelectMany(part => part))
        {
            tags[row.Key] = tags.TryGetValue(row.Key, out var other) ? row.Add(other) : row;
        }

        return
        [
            .. tags.Values.OrderByDescending(row => row.Items).ThenBy(row => row.Key, StringComparer.Ordinal)
                .Select(row => new TagUsage(TagName.From(row.Tag), row.WrittenForm ?? row.AnyForm, new TagCounts(row.Items, row.FromAi, row.FromUser, row.FromFile))),
        ];
    }

    /// <inheritdoc />
    public Task<TagCounts> CountItemsAsync(IReadOnlyCollection<TagName> tags, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (tags.Count == 0)
        {
            return Task.FromResult(TagCounts.None);
        }

        var keys = tags.Select(TagKeyGenerator.KeyOf).Distinct().Select((key, index) => new SqliteParameter($"$tag{index}", key)).ToArray();
        var sql = $"""
            SELECT {CountsSql}
            FROM "tag_assignment" a
            JOIN "media_item" m ON m."id" = a."item_id"
            WHERE a."tag_key" IN ({string.Join(", ", keys.Select(key => key.ParameterName))}) AND {ShownSql}
            """;
        return connections.ReadAsync(
            async (db, token) => (await db.Database.SqlQueryRaw<TagCounts>(sql, [.. keys]).ToListAsync(token).ConfigureAwait(false)).Single(),
            cancellationToken);
    }

    // Ranges of item IDs with about as many items each, one per read.
    private Task<List<(string From, string? To)>> SplitAsync(CancellationToken cancellationToken) =>
        connections.ReadAsync(
            async (db, token) =>
            {
                var count = await db.MediaItems.CountAsync(token).ConfigureAwait(false);
                var parts = Math.Clamp(count / ItemsPerPart, 1, Math.Min(MaxParts, Math.Max(1, Environment.ProcessorCount / 2)));
                List<string> starts = [string.Empty];
                for (var part = 1; part < parts; part++)
                {
                    var offset = (int)((long)count * part / parts);
                    starts.Add((await db.Database.SqlQuery<string>($"""SELECT "id" AS "Value" FROM "media_item" ORDER BY "id" LIMIT 1 OFFSET {offset}""")
                        .ToListAsync(token).ConfigureAwait(false))[0]);
                }

                return starts.Select((from, index) => (from, index + 1 < starts.Count ? starts[index + 1] : null)).ToList();
            },
            cancellationToken);

    private sealed record OverviewRow(string Key, string Tag, string? WrittenForm, string? AnyForm, int Items, int FromAi, int FromUser, int FromFile)
    {
        public OverviewRow Add(OverviewRow other) => new(
            Key,
            string.CompareOrdinal(Tag, other.Tag) <= 0 ? Tag : other.Tag,
            string.CompareOrdinal(WrittenForm, other.WrittenForm) >= 0 ? WrittenForm : other.WrittenForm,
            string.CompareOrdinal(AnyForm, other.AnyForm) >= 0 ? AnyForm : other.AnyForm,
            Items + other.Items,
            FromAi + other.FromAi,
            FromUser + other.FromUser,
            FromFile + other.FromFile);
    }
}

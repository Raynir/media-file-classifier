using System.Globalization;
using System.Text;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search;

/// <summary>
/// Translates filters, orders and keyword terms into SQL (E01-S04-T05). Queries start from <c>search_document</c> as
/// <c>d</c>, and join <c>media_item</c> as <c>m</c>, <c>technical_metadata</c> as <c>t</c> and <c>search_sort</c> as
/// <c>s</c> only when <see cref="NeedsMediaItem"/>, <see cref="NeedsTechnicalMetadata"/> and <see cref="NeedsSortKeys"/>
/// say so. Every value is a parameter; only numbers the code formats itself go into the text.
/// </summary>
internal sealed class SearchSql : IFilterSql
{
    // The item date: date taken, converted to UTC with its offset when known, else the file modification time. Dates
    // taken are wall-clock milliseconds and offsets milliseconds (D071).
    private const string ItemDate = """coalesce(t."date_taken" - coalesce(t."date_taken_offset", 0), m."file_modified_at")""";

    // The text index's columns by field; the stems column is the keyword search's own.
    private static readonly (SearchFields Field, string Column)[] TextColumns =
    [
        (SearchFields.Title, "title"),
        (SearchFields.Description, "description"),
        (SearchFields.Tags, "tags"),
        (SearchFields.OcrText, "ocr_text"),
        (SearchFields.Transcript, "transcript"),
        (SearchFields.Other, "other"),
        (SearchFields.FileName, "file_name"),
    ];

    private readonly List<SqliteParameter> parameters = [];
    private string? orderJoin;

    /// <summary>
    /// Gets the parameters added so far.
    /// </summary>
    public IReadOnlyList<SqliteParameter> Parameters => parameters;

    /// <summary>
    /// Gets whether the SQL built so far reads <c>m</c>, so the query must join <c>media_item</c>.
    /// </summary>
    public bool NeedsMediaItem { get; private set; }

    /// <summary>
    /// Gets whether the SQL built so far reads <c>t</c>, so the query must join <c>technical_metadata</c>.
    /// </summary>
    public bool NeedsTechnicalMetadata { get; private set; }

    /// <summary>
    /// Gets whether the SQL built so far reads <c>s</c>, so the query must join <c>search_sort</c>.
    /// </summary>
    public bool NeedsSortKeys { get; private set; }

    /// <summary>
    /// Gets the joins of <c>search_sort</c>, <c>media_item</c> and <c>technical_metadata</c> to <c>d</c>, each only if
    /// it's needed. <c>search_sort</c> is an inner join, so SQLite can read a page of a sort key's index first.
    /// </summary>
    public string Joins =>
        (NeedsSortKeys ? """JOIN "search_sort" s ON s."doc_id" = d."doc_id" """ : string.Empty)
        + (NeedsMediaItem ? """JOIN "media_item" m ON m."id" = d."item_id" """ : string.Empty)
        + (NeedsTechnicalMetadata ? """LEFT JOIN "technical_metadata" t ON t."item_id" = d."item_id" """ : string.Empty)
        + (orderJoin ?? string.Empty);

    /// <inheritdoc />
    public bool HasSeveralCustomFields { get; private set; }

    /// <inheritdoc />
    public string ItemId => "d.\"item_id\"";

    /// <inheritdoc />
    public string DocumentId => "d.\"doc_id\"";

    /// <inheritdoc />
    string IFilterSql.ItemDate
    {
        get
        {
            NeedsTechnicalMetadata = true;
            NeedsMediaItem = true;
            return ItemDate;
        }
    }

    /// <summary>
    /// Quotes a term as an FTS5 string, so its characters are never read as query syntax.
    /// </summary>
    /// <param name="term">The term.</param>
    /// <returns>The FTS5 string.</returns>
    public static string QuoteFts(string term) => "\"" + Fold(term).Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>
    /// Makes the FTS5 expression of a query word: a prefix of any word, or for a Russian word also its exact Snowball
    /// stem in the <c>stems</c> column (D349, E06-S04-T10), so another form of the word matches ("собаки" finds "собакой").
    /// </summary>
    /// <param name="term">The term.</param>
    /// <returns>The FTS5 expression.</returns>
    public static string MatchTerm(string term)
    {
        var prefix = QuoteFts(term) + "*";
        return RussianStems.OfTerm(term) is { } stems ? $"({prefix} OR {SearchSchema.StemsColumn} : {QuoteFts(stems)})" : prefix;
    }

    /// <summary>
    /// Folds what the tokenizers don't: <c>unicode61</c> removes Latin diacritics only, so Russian <c>ё</c> becomes
    /// <c>е</c> here, as people often type it (D029). Indexed text and query terms are both folded; the triggers do the
    /// same to paths in SQL.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The folded text.</returns>
    public static string Fold(string text) => text.Replace('ё', 'е').Replace('Ё', 'Е');

    /// <summary>
    /// Checks whether a term has a letter or digit, so the tokenizer produces a token from it. Others would make an
    /// empty FTS5 phrase.
    /// </summary>
    /// <param name="term">The term.</param>
    /// <returns><c>true</c> if the term can match.</returns>
    public static bool IsSearchable(string term) => term.Any(char.IsLetterOrDigit);

    /// <summary>
    /// Checks whether a term is long enough for the trigram index: three characters or more.
    /// </summary>
    /// <param name="term">The term.</param>
    /// <returns><c>true</c> if the term can match a path substring.</returns>
    public static bool IsSubstringSearchable(string term) => term.EnumerateRunes().Count() >= 3;

    /// <summary>
    /// Adds a parameter.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>Its name.</returns>
    public string Add(object? value)
    {
        var name = "$p" + parameters.Count.ToString(CultureInfo.InvariantCulture);
        parameters.Add(new SqliteParameter(name, value ?? DBNull.Value));
        return name;
    }

    /// <inheritdoc />
    public string MediaItem(string column)
    {
        NeedsMediaItem = true;
        return "m." + Column(column);
    }

    /// <inheritdoc />
    public string TechnicalMetadata(string column)
    {
        NeedsTechnicalMetadata = true;
        return "t." + Column(column);
    }

    /// <inheritdoc />
    public string Parameter(object? value) => Add(value);

    /// <inheritdoc />
    public string Like(string expression, string pattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        return $"{expression} LIKE {Add(pattern)} ESCAPE '{SqlLike.EscapeCharacter}'";
    }

    /// <inheritdoc />
    public string EscapeLike(string text) => SqlLike.Escape(text);

    /// <summary>
    /// Builds the condition of a filter. Excluded items never pass (D048, D024), nor items hidden behind the main item
    /// of their pair (E03-S08-T06); <c>search_document</c> mirrors both in one flag, so that check needs no join.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <returns>The condition, for a <c>WHERE</c> clause.</returns>
    public string Where(SearchFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var conditions = new List<string> { """d."excluded" = 0""" };

        if (filter.MediaTypes is { } types)
        {
            conditions.Add($"""m."media_type" IN ({Numbers(types.Select(type => (int)type))})""");
        }

        if (filter.Formats is { } formats)
        {
            var patterns = formats
                .Select(format => format.Trim().TrimStart('.'))
                .Where(format => format.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(format => $"""m."path" LIKE {Add("%." + SqlLike.Escape(format))} ESCAPE '{SqlLike.EscapeCharacter}'""")
                .ToList();

            // LIKE ignores case for ASCII, which covers file extensions.
            conditions.Add(patterns.Count == 0 ? "0" : "(" + string.Join(" OR ", patterns) + ")");
        }

        if (filter.DateFrom is { } from)
        {
            NeedsTechnicalMetadata = true;
            conditions.Add($"{ItemDate} >= {Add(from.ToUnixTimeMilliseconds())}");
        }

        if (filter.DateTo is { } to)
        {
            NeedsTechnicalMetadata = true;
            conditions.Add($"{ItemDate} < {Add(to.ToUnixTimeMilliseconds())}");
        }

        if (filter.MinPixels is { } minPixels)
        {
            NeedsTechnicalMetadata = true;
            conditions.Add($"""t."width" * t."height" >= {Add(minPixels)}""");
        }

        if (filter.MaxPixels is { } maxPixels)
        {
            NeedsTechnicalMetadata = true;
            conditions.Add($"""t."width" * t."height" <= {Add(maxPixels)}""");
        }

        if (filter.IsFavorite is { } favorite)
        {
            conditions.Add($"""m."is_favorite" = {(favorite ? 1 : 0)}""");
        }

        if (filter.Statuses is { } statuses)
        {
            conditions.Add($"""m."status" IN ({Numbers(statuses.Select(status => (int)status))})""");
        }

        if (filter.ReviewStatus is { } review)
        {
            conditions.Add($"""m."review_status" = {(int)review}""");
        }

        if (filter.CollectionId is { } collection)
        {
            // With sub-collections (E11-S04), a recursive CTE collects the collection and its descendants; UNION ends even
            // on a loop in a damaged database.
            conditions.Add(
                filter.IncludeSubCollections
                    ? $"""
                      EXISTS (SELECT 1 FROM "collection_membership" c WHERE c."item_id" = m."id" AND c."collection_id" IN (
                          WITH RECURSIVE "subtree"("id") AS (
                              SELECT {Add(collection.ToString())}
                              UNION
                              SELECT k."id" FROM "collection" k JOIN "subtree" s ON k."parent_id" = s."id")
                          SELECT "id" FROM "subtree"))
                      """
                    : $"""EXISTS (SELECT 1 FROM "collection_membership" c WHERE c."item_id" = m."id" AND c."collection_id" = {Add(collection.ToString())})""");
        }

        foreach (var tag in filter.UserTags ?? [])
        {
            // tag_key is the tag in upper case (D071), so this ignores case in every alphabet.
            conditions.Add(
                $"""EXISTS (SELECT 1 FROM "tag_assignment" a WHERE a."item_id" = m."id" AND a."source" = {(int)MetadataSource.User} AND a."tag_key" = {Add(tag.Value.ToUpperInvariant())})""");
        }

        if (filter.FolderId is { } folder)
        {
            conditions.Add($"""m."folder_id" = {Add(folder.ToString())}""");
        }

        if (SqlLike.SubfolderPattern(filter.Subfolder) is { } pattern)
        {
            conditions.Add($"""{LibraryConnectionFactory.FoldCase}(m."path") LIKE {Add(pattern)} ESCAPE '{SqlLike.EscapeCharacter}'""");
        }

        if (filter.ImportedSince is { } since)
        {
            conditions.Add($"""m."imported_at" >= {Add(since.ToUnixTimeMilliseconds())}""");
        }

        HasSeveralCustomFields = filter.Conditions?.Count(condition => condition.Definition is ICustomFieldFilter) > 1;

        // Registered filters (E10-S01) build their own conditions through IFilterSql, which joins what they read.
        foreach (var condition in filter.Conditions ?? [])
        {
            if (condition.ToSql(this) is { Length: > 0 } sql)
            {
                conditions.Add("(" + sql + ")");
            }
        }

        // Query operators (E09-S10): phrases, excluded words and words in some fields only, matched in the text index.
        foreach (var match in filter.TextMatches ?? [])
        {
            if (IsSearchable(match.Text))
            {
                conditions.Add($"""d."doc_id" {(match.Exclude ? "NOT IN" : "IN")} (SELECT "rowid" FROM "search_text" WHERE "search_text" MATCH {Add(TextMatchExpression(match))})""");
            }
        }

        NeedsMediaItem |= conditions.Any(ReadsMediaItem);
        return string.Join(" AND ", conditions);
    }

    /// <summary>
    /// Builds the FTS expression of a <see cref="TextMatch"/>: the text as one quoted phrase, limited to the columns of its
    /// fields, and never the stems column.
    /// </summary>
    /// <param name="match">The condition.</param>
    /// <returns>The expression, for <c>MATCH</c>.</returns>
    public static string TextMatchExpression(TextMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        var columns = TextColumns
            .Where(pair => match.Fields == SearchFields.None || match.Fields.HasFlag(pair.Field))
            .Select(pair => $"\"{pair.Column}\"");
        return $"{{{string.Join(' ', columns)}}} : {QuoteFts(match.Text)}{(match.Prefix ? "*" : string.Empty)}";
    }

    /// <summary>
    /// Builds an <c>ORDER BY</c> list (E10-S04-T01). The sort keys come from <c>search_sort</c>, whose indexes give a
    /// page without sorting every item: the natural name key (<see cref="NaturalSortKey"/>), the item date, the size and
    /// the import time. Every order ends with the document ID in the direction of the key before it, so the order is
    /// total and pages never overlap or skip.
    /// </summary>
    /// <param name="sort">The order.</param>
    /// <param name="reverse">Whether to reverse it.</param>
    /// <param name="relevance">The relevance expression, best first when ascending, or <c>null</c> to order
    /// <see cref="SortMode.Relevance"/> by newest import.</param>
    /// <param name="collection">The collection whose manual order <see cref="SortMode.Manual"/> follows.</param>
    /// <param name="field">The field <see cref="SortMode.CustomField"/> sorts by. Without one, or once it is deleted or a
    /// Text field, no item has a value.</param>
    /// <returns>The list, without the keywords.</returns>
    public string OrderBy(SortMode sort, bool reverse, string? relevance = null, Id<Collection>? collection = null, Id<CustomField>? field = null)
    {
        if (sort == SortMode.Manual && collection is { } manual)
        {
            // The collection's own order (E11-S03): items held only by a sub-collection have no position here and follow,
            // newest import first. Equal positions break by item, as the repository reads them.
            NeedsSortKeys = true;
            orderJoin = $"""LEFT JOIN "collection_membership" o ON o."collection_id" = {Add(manual.ToString())} AND o."item_id" = d."item_id" """;
            return """o."position" IS NULL, o."position", s."imported_at" DESC, d."item_id" """;
        }

        if (sort == SortMode.CustomField)
        {
            // Only one of the two keys is ever filled. The value is read per item by its primary key and the matching rows
            // are sorted, since an index can't also give the items without a value, which come last in both directions.
            var id = Add(field?.ToString());
            orderJoin = $"""
                LEFT JOIN "custom_field" cf ON cf."id" = {id} AND cf."deleted_at" IS NULL AND cf."type" <> {(int)CustomFieldType.Text}
                LEFT JOIN "custom_value" cv ON cv."item_id" = d."item_id" AND cv."field_id" = cf."id"
                LEFT JOIN "custom_field_choice" cc ON cc."id" = cv."choice_id" AND cc."deleted_at" IS NULL
                """;
            var direction = reverse ? "ASC" : "DESC";
            return $"""coalesce(cv."number", cc."position") IS NULL, coalesce(cv."number", cc."position") {direction}, d."doc_id" {direction}""";
        }

        (string Expression, bool Ascending)[] keys = sort switch
        {
            SortMode.Name => [("""s."name_key" """, true)],
            SortMode.Date => [("""s."item_date" """, false)],
            SortMode.Size => [("""s."size_bytes" """, false)],
            _ when sort == SortMode.Relevance && relevance is not null => [($"{relevance} IS NULL", true), (relevance, true)],
            _ => [("""s."imported_at" """, false)],
        };

        var bySortKey = sort != SortMode.Relevance || relevance is null;
        NeedsSortKeys |= bySortKey;

        // The same document ID through s when a sort key orders: an ORDER BY of one table's columns lets SQLite read a
        // page off the sort key's index (which holds the ID) instead of sorting every row.
        var documentId = bySortKey ? """s."doc_id" """ : """d."doc_id" """;
        var builder = new StringBuilder();
        foreach (var (expression, ascending) in keys.Append((documentId, keys[^1].Ascending)))
        {
            if (builder.Length > 0)
            {
                builder.Append(", ");
            }

            builder.Append(expression.Trim()).Append(ascending != reverse ? " ASC" : " DESC");
        }

        return builder.ToString();
    }

    // Every column of media_item is written as m."column", and no other alias ends in m.
    private static bool ReadsMediaItem(string sql) => sql.Contains("m.\"", StringComparison.Ordinal);

    // Column names go into the SQL text, so only plain identifiers pass.
    private static string Column(string column) =>
        column is { Length: > 0 } && column.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_')
            ? "\"" + column + "\""
            : throw new ArgumentException($"'{column}' isn't a column name.", nameof(column));

    private static string Numbers(IEnumerable<int> values)
    {
        var list = values.Distinct().ToList();
        return list.Count == 0 ? "NULL" : string.Join(", ", list.Select(value => value.ToString(CultureInfo.InvariantCulture)));
    }
}

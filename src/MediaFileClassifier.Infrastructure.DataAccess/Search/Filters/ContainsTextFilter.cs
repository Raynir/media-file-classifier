using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// The items whose effective text in the picture (OCR, as the user left it) isn't empty; not the transcript (D1195).
/// </summary>
internal sealed class ContainsTextFilter : FilterDefinition<BooleanValue>, IYesNoFacet, IFilterNoNote
{
    /// <summary>The filter ID.</summary>
    public const string FilterId = "has-text";

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_HasText";

    /// <inheritdoc />
    public override int Order => 710;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Content;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.Boolean;

    /// <inheritdoc />
    public string NoNoteKey => "Filter_IncludesNotAnalyzed";

    /// <inheritdoc />
    protected override string? ToSql(BooleanValue value, IFilterSql sql)
    {
        var has = $"""EXISTS (SELECT 1 FROM "search_text" x WHERE x."rowid" = {sql.DocumentId} AND x."ocr_text" <> '')""";
        return value.Value ? has : $"NOT {has}";
    }
}

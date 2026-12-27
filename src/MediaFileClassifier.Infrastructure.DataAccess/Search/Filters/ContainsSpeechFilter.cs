using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// "Contains speech" (E06-S09-T06, D892): the items with a stored speech transcript. "No" is every other item,
/// those not analyzed yet included (D1195). The lookup uses the transcript table's primary key.
/// </summary>
internal sealed class ContainsSpeechFilter : FilterDefinition<BooleanValue>, IYesNoFacet, IFilterNoNote
{
    /// <summary>The filter ID.</summary>
    public const string FilterId = "has-speech";

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_HasSpeech";

    /// <inheritdoc />
    public override int Order => 720;

    /// <inheritdoc />
    public override FilterGroup Group => FilterGroup.Content;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.Boolean;

    /// <inheritdoc />
    public string NoNoteKey => "Filter_IncludesNotAnalyzed";

    /// <inheritdoc />
    protected override string? ToSql(BooleanValue value, IFilterSql sql)
    {
        var has = $"""EXISTS (SELECT 1 FROM "transcript" t WHERE t."item_id" = {sql.ItemId} AND t."kind" = 0)""";
        return value.Value ? has : $"NOT {has}";
    }
}

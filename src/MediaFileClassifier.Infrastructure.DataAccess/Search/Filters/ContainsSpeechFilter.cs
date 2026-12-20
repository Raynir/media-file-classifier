using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

/// <summary>
/// "Contains speech" (E06-S09-T06, D892): the items with a stored speech transcript. Items whose transcription found
/// no speech or no audio track are not included. The value off filters nothing, so the filter is a plain on/off
/// checkbox in the filter panel. The lookup uses the transcript table's primary key.
/// </summary>
internal sealed class ContainsSpeechFilter : FilterDefinition<BooleanValue>
{
    /// <summary>The filter ID.</summary>
    public const string FilterId = "has-speech";

    /// <inheritdoc />
    public override string Id => FilterId;

    /// <inheritdoc />
    public override string DisplayNameKey => "Filter_HasSpeech";

    /// <inheritdoc />
    public override int Order => 545;

    /// <inheritdoc />
    public override FilterValueKind Kind => FilterValueKind.Boolean;

    /// <inheritdoc />
    protected override string? ToSql(BooleanValue value, IFilterSql sql) =>
        value.Value
            ? $"""EXISTS (SELECT 1 FROM "transcript" t WHERE t."item_id" = {sql.ItemId} AND t."kind" = 0)"""
            : null;
}

using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;

/// <summary>
/// Stores the names of a logged operation as a JSON object.
/// </summary>
internal sealed class OperationDetailConverter()
    : ValueConverter<MetadataOperationDetail?, string?>(detail => ToJson(detail), json => FromJson(json))
{
    /// <summary>
    /// Writes a detail.
    /// </summary>
    /// <param name="detail">The detail.</param>
    /// <returns>The JSON.</returns>
    public static string? ToJson(MetadataOperationDetail? detail) =>
        detail is null ? null : JsonSerializer.Serialize(detail, MetadataLogJsonContext.Default.MetadataOperationDetail);

    private static MetadataOperationDetail? FromJson(string? json) =>
        json is null ? null : JsonSerializer.Deserialize(json, MetadataLogJsonContext.Default.MetadataOperationDetail);
}

/// <summary>
/// Stores every row of a tag before a library-wide operation as JSON. The item isn't in it, since the change has it.
/// </summary>
internal sealed class TagLayersConverter()
    : ValueConverter<TagLayers?, string?>(layers => ToJson(layers), json => FromJson(json))
{
    private static string? ToJson(TagLayers? layers)
    {
        if (layers is null)
        {
            return null;
        }

        var itemId = layers.Assignments.Select(tag => tag.Assignment.ItemId).Append(layers.Rejection?.ItemId ?? default).Append(layers.Suggestion?.ItemId ?? default)
            .First(id => id != default);
        return JsonSerializer.Serialize(
            new TagLayersJson(
                itemId.ToString(),
                [.. layers.Assignments.Select(ToJson)],
                layers.Rejection is { } rejection ? new RejectionJson(rejection.Tag.Value, ToJson(rejection.RejectedFrom), Time(rejection.RejectedAt)) : null,
                layers.Suggestion is { } suggestion ? new SuggestionJson(suggestion.Tag.Value, suggestion.RunId.ToString(), (int)suggestion.Kind) : null),
            MetadataLogJsonContext.Default.TagLayersJson);
    }

    private static TagLayers? FromJson(string? json)
    {
        if (json is null || JsonSerializer.Deserialize(json, MetadataLogJsonContext.Default.TagLayersJson) is not { } stored)
        {
            return null;
        }

        var itemId = Id<MediaItem>.Parse(stored.Item);
        return new TagLayers(
            [.. (stored.Tags ?? []).Select(tag => new LayeredTag(
                new TagAssignment(
                    itemId,
                    TagName.From(tag.Tag),
                    (MetadataSource)tag.Source,
                    tag.Run is null ? null : Id<AnalysisRun>.Parse(tag.Run),
                    tag.Model is null ? null : Id<ModelRegistration>.Parse(tag.Model),
                    tag.Confidence,
                    (UserValueOrigin?)tag.Origin,
                    FromJson(tag.From),
                    Time(tag.At),
                    tag.Form,
                    tag.Derived),
                tag.Analyzer,
                tag.Active))],
            stored.Rejection is { } rejection ? new TagRejection(itemId, TagName.From(rejection.Tag), FromJson(rejection.From), Time(rejection.At)) : null,
            stored.Suggestion is { } suggestion
                ? new TagSuggestion(itemId, TagName.From(suggestion.Tag), Id<AnalysisRun>.Parse(suggestion.Run), (TagSuggestionKind)suggestion.Kind)
                : null);
    }

    private static LayeredTagJson ToJson(LayeredTag tag) => new(
        tag.Assignment.Tag.Value,
        (int)tag.Assignment.Source,
        Time(tag.Assignment.CreatedAt),
        tag.Assignment.RunId?.ToString(),
        tag.Analyzer,
        tag.IsOfActiveRun,
        tag.Assignment.ModelId?.ToString(),
        tag.Assignment.Confidence,
        (int?)tag.Assignment.Origin,
        ToJson(tag.Assignment.AcceptedFrom),
        tag.Assignment.OtherForm,
        tag.Assignment.IsOtherFormDerived);

    private static RunJson? ToJson(RunReference? run) =>
        run is null ? null : new RunJson(run.RunId.ToString(), run.Analyzer, run.ModelId.ToString(), run.PromptVersion, Time(run.RunAt));

    private static RunReference? FromJson(RunJson? run) =>
        run is null ? null : new RunReference(Id<AnalysisRun>.Parse(run.Run), run.Analyzer, Id<ModelRegistration>.Parse(run.Model), run.Prompt, Time(run.At));

    private static long Time(DateTimeOffset time) => time.ToUnixTimeMilliseconds();

    private static DateTimeOffset Time(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
}

/// <summary>
/// The stored form of <see cref="TagLayers"/>.
/// </summary>
internal sealed record TagLayersJson(string Item, LayeredTagJson[]? Tags, RejectionJson? Rejection, SuggestionJson? Suggestion);

/// <summary>
/// The stored form of <see cref="LayeredTag"/>.
/// </summary>
internal sealed record LayeredTagJson(
    string Tag, int Source, long At, string? Run, string? Analyzer, bool Active, string? Model, double? Confidence, int? Origin, RunJson? From, string? Form, bool Derived);

/// <summary>
/// The stored form of <see cref="TagRejection"/>.
/// </summary>
internal sealed record RejectionJson(string Tag, RunJson? From, long At);

/// <summary>
/// The stored form of <see cref="TagSuggestion"/>.
/// </summary>
internal sealed record SuggestionJson(string Tag, string Run, int Kind);

/// <summary>
/// The stored form of <see cref="RunReference"/>.
/// </summary>
internal sealed record RunJson(string Run, string Analyzer, string Model, string? Prompt, long At);

/// <summary>
/// Source-generated JSON of the edit history. Defaults are left out, since a tag operation writes many rows.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(MetadataOperationDetail))]
[JsonSerializable(typeof(TagLayersJson))]
internal sealed partial class MetadataLogJsonContext : JsonSerializerContext;

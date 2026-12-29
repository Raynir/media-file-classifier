using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Tags;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;

/// <summary>
/// Stores the names of a tag operation as a JSON array.
/// </summary>
internal sealed class TagNamesConverter()
    : ValueConverter<IReadOnlyList<TagName>, string>(names => ToJson(names), json => FromJson(json))
{
    private static string ToJson(IReadOnlyList<TagName> names) =>
        JsonSerializer.Serialize(names.Select(name => name.Value).ToArray(), TagJsonContext.Default.StringArray);

    private static IReadOnlyList<TagName> FromJson(string json) =>
        [.. (JsonSerializer.Deserialize(json, TagJsonContext.Default.StringArray) ?? []).Select(TagName.From)];
}

/// <summary>
/// Compares the names of a tag operation by reference: a stored operation is replaced, never changed.
/// </summary>
internal sealed class TagNamesComparer()
    : ValueComparer<IReadOnlyList<TagName>>((first, second) => ReferenceEquals(first, second), names => names.Count);

/// <summary>
/// Stores what a tag operation did to the rules as JSON.
/// </summary>
internal sealed class TagRuleChangesConverter()
    : ValueConverter<IReadOnlyList<TagRuleChange>, string>(changes => ToJson(changes), json => FromJson(json))
{
    private static string ToJson(IReadOnlyList<TagRuleChange> changes) =>
        JsonSerializer.Serialize(
            changes.Select(change => new TagRuleChangeJson(change.Source.Value, ToJson(change.Before), ToJson(change.After))).ToArray(),
            TagJsonContext.Default.TagRuleChangeJsonArray);

    private static IReadOnlyList<TagRuleChange> FromJson(string json) =>
        [
            .. (JsonSerializer.Deserialize(json, TagJsonContext.Default.TagRuleChangeJsonArray) ?? [])
                .Select(change => new TagRuleChange(TagName.From(change.Name), FromJson(change.Before), FromJson(change.After))),
        ];

    private static TagRuleJson? ToJson(TagRule? rule) =>
        rule is null ? null : new TagRuleJson(rule.Source.Value, rule.Target?.Value, rule.OtherForm, rule.CreatedAt.ToUnixTimeMilliseconds());

    private static TagRule? FromJson(TagRuleJson? rule) =>
        rule is null
            ? null
            : new TagRule(TagName.From(rule.Source), rule.Target is null ? null : TagName.From(rule.Target), DateTimeOffset.FromUnixTimeMilliseconds(rule.At))
            {
                OtherForm = rule.Form,
            };
}

/// <summary>
/// Compares rule changes by reference: a stored operation is replaced, never changed.
/// </summary>
internal sealed class TagRuleChangesComparer()
    : ValueComparer<IReadOnlyList<TagRuleChange>>((first, second) => ReferenceEquals(first, second), changes => changes.Count);

/// <summary>
/// The stored form of <see cref="TagRuleChange"/>.
/// </summary>
internal sealed record TagRuleChangeJson(string Name, TagRuleJson? Before, TagRuleJson? After);

/// <summary>
/// The stored form of <see cref="TagRule"/>.
/// </summary>
internal sealed record TagRuleJson(string Source, string? Target, string? Form, long At);

/// <summary>
/// Source-generated JSON of the tag operations.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(TagRuleChangeJson[]))]
internal sealed partial class TagJsonContext : JsonSerializerContext;

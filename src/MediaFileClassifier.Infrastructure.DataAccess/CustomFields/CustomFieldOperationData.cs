using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Infrastructure.DataAccess.CustomFields;

/// <summary>
/// What the undo of a custom field operation needs, stored in <see cref="MetadataOperationDetail.Data"/>.
/// </summary>
/// <param name="Field">The field's ID.</param>
/// <param name="From">The type before a type change.</param>
/// <param name="To">The type after it.</param>
/// <param name="Unit">The unit before it.</param>
/// <param name="Choice">The deleted choice's ID.</param>
internal sealed record CustomFieldOperationData(Guid Field, CustomFieldType? From = null, CustomFieldType? To = null, string? Unit = null, Guid? Choice = null)
{
    public static CustomFieldOperationData? Parse(string? json)
    {
        try
        {
            return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize(json, CustomFieldOperationJsonContext.Default.CustomFieldOperationData);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, CustomFieldOperationJsonContext.Default.CustomFieldOperationData);
}

/// <summary>
/// Source-generated JSON serialization (no reflection, D004).
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CustomFieldOperationData))]
internal sealed partial class CustomFieldOperationJsonContext : JsonSerializerContext;

using System.Text.Json;
using System.Text.Json.Nodes;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

/// <summary>
/// The filter of a custom field (E07-S06). It comes and goes with the open library and its fields, unlike the other
/// filters, which are fixed when the app starts.
/// </summary>
public interface ICustomFieldFilter : IFilterDefinition
{
    /// <summary>
    /// The value of a list filter that finds the items without a value of the field.
    /// </summary>
    const string NoValue = "none";

    /// <summary>
    /// Gets the field, as it was when the filter was made.
    /// </summary>
    CustomFieldDefinition Field { get; }

    /// <summary>
    /// Takes out of a value what the field no longer has, such as a deleted choice.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>What is left, the same value when nothing is gone, or <see langword="null"/> when nothing is left.</returns>
    FilterValue? Prune(FilterValue value);
}

/// <summary>
/// Makes the filters of custom fields.
/// </summary>
public interface ICustomFieldFilterFactory
{
    /// <summary>
    /// Makes the filter that matches a field's type.
    /// </summary>
    /// <param name="definition">The field.</param>
    /// <param name="index">Its place among the library's fields, from 0.</param>
    /// <returns>The filter.</returns>
    ICustomFieldFilter Create(CustomFieldDefinition definition, int index);
}

/// <summary>
/// The IDs of the filters of custom fields: <c>custom-field/{type}/{field ID}</c>. The type is part of it, so a stored
/// filter of a field whose type changed is one that no longer exists, and comes back when the change is undone.
/// </summary>
public static class CustomFieldFilterId
{
    private const string Prefix = "custom-field/";

    /// <summary>
    /// Makes the ID of a field's filter.
    /// </summary>
    /// <param name="fieldId">The field.</param>
    /// <param name="type">Its type.</param>
    /// <returns>The filter's ID.</returns>
    public static string Of(Id<CustomField> fieldId, CustomFieldType type) => $"{Prefix}{Name(type)}/{fieldId.Value}";

    /// <summary>
    /// Tells whether an ID is one of a custom field's filter, whether or not the field exists.
    /// </summary>
    /// <param name="filterId">The filter's ID.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsCustomField(string? filterId) => filterId?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>
    /// Reads the field from a filter's ID.
    /// </summary>
    /// <param name="filterId">The filter's ID.</param>
    /// <param name="fieldId">The field.</param>
    /// <param name="type">The type it had.</param>
    /// <returns>Whether it is the ID of a custom field's filter.</returns>
    public static bool TryParse(string? filterId, out Id<CustomField> fieldId, out CustomFieldType type)
    {
        fieldId = default;
        type = default;
        if (!IsCustomField(filterId) || filterId![Prefix.Length..].Split('/') is not [var name, var id] || !Guid.TryParse(id, out var guid))
        {
            return false;
        }

        foreach (var candidate in Enum.GetValues<CustomFieldType>())
        {
            if (Name(candidate) == name)
            {
                fieldId = new Id<CustomField>(guid);
                type = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads which fields stored filters use, whether or not they exist.
    /// </summary>
    /// <param name="filtersJson">The filters as they are stored, or <see langword="null"/> for none.</param>
    /// <returns>The fields; none when the filters can't be read.</returns>
    public static IReadOnlyCollection<Id<CustomField>> FieldsOf(string? filtersJson)
    {
        var fields = new HashSet<Id<CustomField>>();
        if (string.IsNullOrWhiteSpace(filtersJson))
        {
            return fields;
        }

        try
        {
            foreach (var filter in JsonNode.Parse(filtersJson)?["filters"] as JsonArray ?? [])
            {
                if (filter is JsonObject entry && entry["id"] is JsonValue id && id.TryGetValue<string>(out var text) && TryParse(text, out var field, out _))
                {
                    fields.Add(field);
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            // The app shows no filters for it either.
            fields.Clear();
        }

        return fields;
    }

    private static string Name(CustomFieldType type) => type switch
    {
        CustomFieldType.Text => "text",
        CustomFieldType.Number => "number",
        CustomFieldType.Date => "date",
        CustomFieldType.Choice => "choice",
        CustomFieldType.Rating => "rating",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No such type."),
    };
}

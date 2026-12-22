using System.Text.Json;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;

/// <summary>
/// Stores a <see cref="PackageImportSummary"/> as a JSON object.
/// </summary>
internal sealed class PackageImportSummaryConverter()
    : ValueConverter<PackageImportSummary, string>(summary => ToJson(summary), json => FromJson(json))
{
    private static string ToJson(PackageImportSummary summary) =>
        JsonSerializer.Serialize(summary, DataAccessJsonContext.Default.PackageImportSummary);

    private static PackageImportSummary FromJson(string json) =>
        JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.PackageImportSummary) ?? new PackageImportSummary();
}

/// <summary>
/// Stores a list of descriptive fields as a JSON array of their names.
/// </summary>
internal sealed class DescriptiveFieldListConverter()
    : ValueConverter<IReadOnlyList<DescriptiveField>, string>(fields => ToJson(fields), json => FromJson(json))
{
    /// <summary>
    /// Writes the list.
    /// </summary>
    /// <param name="fields">The fields.</param>
    /// <returns>The JSON.</returns>
    public static string ToJson(IReadOnlyList<DescriptiveField> fields) =>
        fields.Count == 0 ? "[]" : JsonSerializer.Serialize(fields.Select(field => field.ToString()).ToArray(), DataAccessJsonContext.Default.StringArray);

    private static IReadOnlyList<DescriptiveField> FromJson(string json) =>
        json == "[]"
            ? []
            : [.. (JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.StringArray) ?? []).Select(Enum.Parse<DescriptiveField>)];
}

/// <summary>
/// Compares lists of descriptive fields by their items.
/// </summary>
internal sealed class DescriptiveFieldListComparer()
    : ValueComparer<IReadOnlyList<DescriptiveField>>(
        (left, right) => left == right || (left != null && right != null && left.SequenceEqual(right)),
        fields => fields.Aggregate(0, (hash, field) => HashCode.Combine(hash, field)),
        fields => fields.ToArray());

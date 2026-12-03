using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaFileClassifier.UseCases.Analysis.Pipeline;

/// <summary>
/// The payload of an <see cref="AnalysisStages.Item"/> work item: which analyzers to run, and whether the results are
/// staged for review (E08-S06-T03). Without one, every analyzer of the library's profile runs and its results are
/// applied. Stored as JSON with the work item, so properties are only ever added, and a missing one means its default.
/// </summary>
/// <param name="Analyzers">Analyzer keys, e.g. only <c>ocr</c> to retry OCR, or <c>null</c> for every analyzer.</param>
/// <param name="Staged">Whether the describer and OCR results are stored as staged runs instead of applied.</param>
public sealed record AnalysisPayload(
    [property: JsonPropertyName("analyzers")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Analyzers,
    [property: JsonPropertyName("staged")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Staged = false)
{
    /// <summary>
    /// Writes a payload, or none for every analyzer with the results applied.
    /// </summary>
    /// <param name="analyzers">Analyzer keys, or <c>null</c> for every analyzer.</param>
    /// <param name="staged">Whether the results are staged for review.</param>
    /// <returns>The JSON, or <c>null</c>.</returns>
    public static string? Serialize(IReadOnlyCollection<string>? analyzers, bool staged = false) =>
        analyzers is null && !staged
            ? null
            : JsonSerializer.Serialize(new AnalysisPayload(analyzers is null ? null : [.. analyzers.Distinct(StringComparer.Ordinal)], staged));

    /// <summary>
    /// Reads the analyzer keys from a payload.
    /// </summary>
    /// <param name="payload">The work item's payload.</param>
    /// <returns>The analyzer keys, or <c>null</c> for every analyzer.</returns>
    /// <exception cref="JsonException">The payload isn't an analysis payload.</exception>
    public static IReadOnlyList<string>? ReadAnalyzers(string? payload) => Read(payload)?.Analyzers;

    /// <summary>
    /// Reads whether a payload stages its results.
    /// </summary>
    /// <param name="payload">The work item's payload.</param>
    /// <returns>Whether the results are staged.</returns>
    /// <exception cref="JsonException">The payload isn't an analysis payload.</exception>
    public static bool ReadStaged(string? payload) => Read(payload)?.Staged ?? false;

    private static AnalysisPayload? Read(string? payload) =>
        string.IsNullOrWhiteSpace(payload) ? null : JsonSerializer.Deserialize<AnalysisPayload>(payload);
}

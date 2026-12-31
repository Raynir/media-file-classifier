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
/// <param name="ReturnToReview">Whether the item goes back to the review queue once analysed (Re-analyze from review,
/// E08-S03-T03), also when the results didn't change.</param>
/// <param name="MaxFrames">The most frames read of the video this time, or <c>null</c> for the setting's limit only (D1386).</param>
public sealed record AnalysisPayload(
    [property: JsonPropertyName("analyzers")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Analyzers,
    [property: JsonPropertyName("staged")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Staged = false,
    [property: JsonPropertyName("review")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ReturnToReview = false,
    [property: JsonPropertyName("maxFrames")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxFrames = null)
{
    /// <summary>
    /// Writes a payload, or none for every analyzer with the results applied.
    /// </summary>
    /// <param name="analyzers">Analyzer keys, or <c>null</c> for every analyzer.</param>
    /// <param name="staged">Whether the results are staged for review.</param>
    /// <param name="returnToReview">Whether the item goes back to the review queue once analysed.</param>
    /// <param name="maxFrames">The most frames read of the video this time, or <c>null</c> for the setting's limit only.</param>
    /// <returns>The JSON, or <c>null</c>.</returns>
    public static string? Serialize(IReadOnlyCollection<string>? analyzers, bool staged = false, bool returnToReview = false, int? maxFrames = null) =>
        analyzers is null && !staged && !returnToReview && maxFrames is null
            ? null
            : JsonSerializer.Serialize(new AnalysisPayload(analyzers is null ? null : [.. analyzers.Distinct(StringComparer.Ordinal)], staged, returnToReview, maxFrames));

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

    /// <summary>
    /// Reads whether a payload sends the item back to the review queue once analysed.
    /// </summary>
    /// <param name="payload">The work item's payload.</param>
    /// <returns>Whether the item returns to review.</returns>
    /// <exception cref="JsonException">The payload isn't an analysis payload.</exception>
    public static bool ReadReturnToReview(string? payload) => Read(payload)?.ReturnToReview ?? false;

    /// <summary>
    /// Reads the most frames of the video this time.
    /// </summary>
    /// <param name="payload">The work item's payload.</param>
    /// <returns>The limit, or <c>null</c> for the setting's limit only.</returns>
    /// <exception cref="JsonException">The payload isn't an analysis payload.</exception>
    public static int? ReadMaxFrames(string? payload) => Read(payload)?.MaxFrames;

    private static AnalysisPayload? Read(string? payload) =>
        string.IsNullOrWhiteSpace(payload) ? null : JsonSerializer.Deserialize<AnalysisPayload>(payload);
}

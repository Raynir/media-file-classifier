using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Metadata;

namespace MediaFileClassifier.Ui.Details;

/// <summary>
/// Whose value a field shows (E07-S11-T01): the AI's, the user's own edit, or an AI value the user confirmed (D020).
/// A value read from the file has no provenance mark.
/// </summary>
public enum FieldProvenance
{
    /// <summary>No mark: the field is empty or its value comes from the file.</summary>
    None,

    /// <summary>The effective value is the AI's.</summary>
    Ai,

    /// <summary>The user wrote the value.</summary>
    Edited,

    /// <summary>The user confirmed an AI value as it was.</summary>
    Accepted,
}

/// <summary>
/// Works out a field's provenance mark and the tooltip text that names the model and the date (E07-S11-T01), the same
/// for a field in the editor and, later, in bulk editing.
/// </summary>
/// <param name="localizer">UI strings.</param>
internal sealed class ProvenanceText(Localizer localizer)
{
    /// <summary>
    /// Gets or sets the model names of the item shown, by registration.
    /// </summary>
    public IReadOnlyDictionary<Id<ModelRegistration>, string> ModelNames { get; set; } = new Dictionary<Id<ModelRegistration>, string>();

    /// <summary>
    /// Gets or sets the fields the describer the next analysis would use can produce, or <see langword="null"/> when
    /// that isn't known.
    /// </summary>
    public DescriberFields? Producible { get; set; }

    /// <summary>
    /// Gets or sets the confidence below which a value is low, from 0 to 1 (E08-S05-T02).
    /// </summary>
    public double ConfidenceThreshold { get; set; } = MediaFileClassifier.Domain.Libraries.LibrarySettings.DefaultConfidenceThreshold;

    /// <summary>
    /// Gets the confidence level of a field's effective value. Only an AI value has one.
    /// </summary>
    /// <param name="view">The field's layers.</param>
    /// <returns>The level, <see cref="ConfidenceLevel.None"/> when there is no score to show.</returns>
    public ConfidenceLevel LevelOf(FieldMetadataView view) =>
        view.Effective is { Source: MetadataSource.AI } value ? ConfidenceLevels.Of(value.Confidence, ConfidenceThreshold) : ConfidenceLevel.None;

    /// <summary>
    /// Builds the tooltip and accessible text of a confidence mark: "Confidence: low, 32%. Reported by {model}.".
    /// </summary>
    /// <param name="confidence">The score from 0 to 1.</param>
    /// <param name="modelId">The model that reported it.</param>
    /// <returns>The text.</returns>
    public string ConfidenceTip(double confidence, Id<ModelRegistration>? modelId)
    {
        var level = localizer.Get("Confidence_Level_" + ConfidenceLevels.Of(confidence, ConfidenceThreshold)).ToLower(System.Globalization.CultureInfo.CurrentCulture);
        var percent = Math.Round(confidence * 100, MidpointRounding.AwayFromZero);
        return Model(modelId) is { } model
            ? localizer.Format("Confidence_Tip", level, percent, model)
            : localizer.Format("Confidence_TipNoModel", level, percent);
    }

    /// <summary>
    /// Gets which mark a field's effective value gets.
    /// </summary>
    /// <param name="view">The field's layers.</param>
    /// <returns>The mark.</returns>
    public static FieldProvenance Of(FieldMetadataView view) => view.Effective switch
    {
        { Source: MetadataSource.AI } => FieldProvenance.Ai,
        { Source: MetadataSource.User, Origin: UserValueOrigin.Accepted } => FieldProvenance.Accepted,
        { Source: MetadataSource.User } => FieldProvenance.Edited,
        _ => FieldProvenance.None,
    };

    /// <summary>
    /// Works out whether a field is one the describer can't produce and that has no value in any layer (E06-S04-T03).
    /// </summary>
    /// <param name="view">The field's layers.</param>
    /// <returns><see langword="true"/> if the editor should call the field not available.</returns>
    public bool IsNotAvailable(FieldMetadataView view) =>
        Producible is { } producible
        && view.Effective is null
        && view.LatestAi is null
        && view.Field switch
        {
            DescriptiveField.Title => !producible.HasFlag(DescriberFields.Title),
            DescriptiveField.Description => !producible.HasFlag(DescriberFields.Description),
            DescriptiveField.Summary => !producible.HasFlag(DescriberFields.Summary),
            DescriptiveField.Objects => !producible.HasFlag(DescriberFields.Objects),
            DescriptiveField.Scenes => !producible.HasFlag(DescriberFields.Scenes),
            DescriptiveField.Actions => !producible.HasFlag(DescriberFields.Actions),
            DescriptiveField.Emotions => !producible.HasFlag(DescriberFields.Emotions),
            _ => false,
        };

    /// <summary>
    /// Builds the tooltip of a field's mark.
    /// </summary>
    /// <param name="view">The field's layers.</param>
    /// <returns>The tooltip, or an empty text when the field has no mark.</returns>
    public string Tip(FieldMetadataView view)
    {
        if (view.Effective is not { } value)
        {
            return string.Empty;
        }

        var date = Format.DateTime(value.Timestamp);
        return Of(view) switch
        {
            FieldProvenance.Ai => Model(value.ModelId) is { } model
                ? localizer.Format("Provenance_Tip_Ai", model, date)
                : localizer.Format("Provenance_Tip_AiNoModel", date),
            FieldProvenance.Edited => localizer.Format("Provenance_Tip_Edited", date),
            FieldProvenance.Accepted => Model(value.ModelId) is { } model
                ? localizer.Format("Provenance_Tip_Accepted", model, date)
                : localizer.Format("Provenance_Tip_AcceptedNoModel", date),
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Builds the tooltip of a field's new AI suggestion.
    /// </summary>
    /// <param name="suggestion">The suggested value.</param>
    /// <returns>The tooltip.</returns>
    public string SuggestionTip(AiFieldValue suggestion)
    {
        var date = Format.DateTime(suggestion.CreatedAt);
        return Model(suggestion.ModelId) is { } model
            ? localizer.Format("Provenance_Tip_Suggestion", model, date)
            : localizer.Format("Provenance_Tip_SuggestionNoModel", date);
    }

    private string? Model(Id<ModelRegistration>? id) => id is { } key && ModelNames.TryGetValue(key, out var name) ? name : null;
}

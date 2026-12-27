using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Domain.Metadata;

/// <summary>
/// What the edit history puts back (E07-S07).
/// </summary>
public sealed partial class ItemMetadata
{
    /// <summary>
    /// Takes every stored row of each tag, by tag.
    /// </summary>
    /// <returns>The rows, which later changes of this metadata don't affect.</returns>
    public Dictionary<MetadataKey, TagLayers> CaptureTagLayers()
    {
        var byRun = runs.ToDictionary(run => run.Id);
        var assignments = tags.ToLookup(tag => tag.Tag);
        return assignments.Select(group => group.Key).Concat(rejections.Keys).Concat(tagSuggestions.Keys).Distinct().ToDictionary(
            MetadataKey.Of,
            tag => new TagLayers(
                [.. assignments[tag].Select(assignment => assignment.RunId is { } runId && byRun.TryGetValue(runId, out var run)
                    ? new LayeredTag(assignment, run.Analyzer, run.IsActive)
                    : new LayeredTag(assignment, null, false))],
                rejections.GetValueOrDefault(tag),
                tagSuggestions.GetValueOrDefault(tag)));
    }

    /// <summary>
    /// Puts a field or tag back to what it showed before a logged change, by changing the user's layer. When an AI run
    /// or the file still gives that value, the field or tag follows it again; otherwise it becomes the user's own (D1169).
    /// </summary>
    /// <param name="key">The field or tag.</param>
    /// <param name="state">The state to restore.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="ArgumentException">The key names no descriptive field and no tag.</exception>
    public void RestoreState(MetadataKey key, MetadataState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(state);

        if (key.Field is { } field)
        {
            RestoreField(field, state.Value, now);
        }
        else if (key.Tag is { } tag)
        {
            RestoreTag(tag, state, now);
        }
        else if (key.CustomField is { } custom)
        {
            SetCustomValue(new Id<CustomField>(custom), CustomFieldValue.FromLogValue(state.Value), now);
        }
        else
        {
            throw new ArgumentException($"'{key}' is no field or tag of an item.", nameof(key));
        }
    }

    /// <summary>
    /// Puts every stored row of a tag back, each in its own layer. A row of an active run that was replaced by a newer
    /// analysis moves to the analyzer's active run, so the item shows the tag again. A row whose run is gone is dropped.
    /// </summary>
    /// <param name="key">The tag.</param>
    /// <param name="layers">The rows, or <see langword="null"/> if there were none.</param>
    /// <param name="newerRuns">The newer runs a row may move to, or <see langword="null"/> for any.</param>
    /// <exception cref="ArgumentException">The key names no tag.</exception>
    public void RestoreTagLayers(MetadataKey key, TagLayers? layers, IReadOnlySet<Id<AnalysisRun>>? newerRuns = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        var tag = key.Tag ?? throw new ArgumentException($"'{key}' is no tag.", nameof(key));

        tags.RemoveAll(assignment => assignment.Tag == tag);
        rejections.Remove(tag);
        tagSuggestions.Remove(tag);
        if (layers is null)
        {
            return;
        }

        foreach (var (assignment, analyzer, isOfActiveRun) in layers.Assignments)
        {
            if (assignment.RunId is not { } runId)
            {
                tags.Add(assignment);
                continue;
            }

            if (runs.Any(run => run.Id == runId))
            {
                tags.Add(assignment);
            }

            if (isOfActiveRun && analyzer is not null && GetActiveRun(analyzer) is { } active && active.Id != runId
                && newerRuns?.Contains(active.Id) != false
                && !tags.Any(existing => existing.RunId == active.Id && existing.Tag == tag))
            {
                tags.Add(new TagAssignment(
                    ItemId, assignment.Tag, assignment.Source, active.Id, active.ModelId, assignment.Confidence, null, null, assignment.CreatedAt,
                    assignment.OtherForm, assignment.IsOtherFormDerived));
            }
        }

        if (layers.Rejection is { } rejection)
        {
            rejections[tag] = rejection;
        }

        if (layers.Suggestion is { } suggestion && runs.Any(run => run.Id == suggestion.RunId))
        {
            tagSuggestions[tag] = suggestion;
        }
    }

    private void RestoreField(DescriptiveField field, FieldValue? value, DateTimeOffset now)
    {
        ClearUserValue(field);
        var follows = GetEffectiveValue(field)?.Value;
        if (value is null ? follows is not null : follows != value)
        {
            // An empty value of the user's own hides what a layer gives by now.
            EditValue(field, value ?? (follows!.IsList ? FieldValue.FromList([]) : FieldValue.FromText(string.Empty)), now);
        }
    }

    private void RestoreTag(TagName tag, MetadataState state, DateTimeOffset now)
    {
        if (state.Source == MetadataChangeSource.Rejected)
        {
            // The key has no spelling of its own.
            RejectTag(state.Value is { } rejected ? TagName.From(rejected.Text) : tag, now);
            return;
        }

        RemoveTag(tag);
        rejections.Remove(tag);
        var follows = GetEffectiveTags().FirstOrDefault(effective => effective.Tag == tag);
        if (state.Value is not { } value)
        {
            if (follows is not null)
            {
                RejectTag(follows.Tag, now);
            }
        }
        else if (follows?.Tag.Value != value.Text)
        {
            AddTag(TagName.From(value.Text), now, value.OtherForm);
        }
    }
}

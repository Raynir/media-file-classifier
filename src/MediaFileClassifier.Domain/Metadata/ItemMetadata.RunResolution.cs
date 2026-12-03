using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Metadata;

/// <summary>
/// Resolutions of the re-analysis comparison (E08-S06-T02) that take a value or tag from a specific retained run.
/// </summary>
public sealed partial class ItemMetadata
{
    /// <summary>
    /// Makes a retained run's value the field's value, Accepted from that run (E08-S06-T02): Accept new with the new run,
    /// Restore previous with the previous one. Any suggestion on the field is cleared.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="runId">The run.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="InvalidOperationException">The run isn't retained or gives no value for the field.</exception>
    public void AcceptRunValue(DescriptiveField field, Id<AnalysisRun> runId, DateTimeOffset now)
    {
        var value = aiValues.FirstOrDefault(value => value.RunId == runId && value.Field == field)
            ?? throw new InvalidOperationException($"Run {runId} gives no value for {field}.");

        userValues[field] = UserFieldValue.Accepted(ItemId, field, value.Value, GetRun(runId).ToReference(), now);
    }

    /// <summary>
    /// Makes a tag a retained run gives a user tag, Accepted from that run (E08-S06-T02): keeps a tag the new run
    /// dropped (DNEW-A3). Its tombstone and suggestion are removed.
    /// </summary>
    /// <param name="tag">The tag.</param>
    /// <param name="runId">The run.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="InvalidOperationException">The run isn't retained or doesn't give the tag.</exception>
    public void AcceptRunTag(TagName tag, Id<AnalysisRun> runId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var assignment = tags.FirstOrDefault(assignment => assignment.RunId == runId && assignment.Tag == tag)
            ?? throw new InvalidOperationException($"Run {runId} doesn't give the tag '{tag}'.");

        rejections.Remove(tag);
        tags.RemoveAll(existing => existing.Source == MetadataSource.User && existing.Tag == tag);
        tags.Add(TagAssignment.UserAccepted(ItemId, tag, GetRun(runId).ToReference(), now, assignment));
        tagSuggestions.Remove(tag);
    }
}

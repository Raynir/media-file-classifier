using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;

namespace MediaFileClassifier.UseCases.Tags.Operations;

/// <summary>
/// What came of asking for a tag operation.
/// </summary>
/// <param name="Outcome">The outcome.</param>
/// <param name="OperationId">The operation, if it was queued.</param>
/// <param name="Error">What is wrong with the new name, for <see cref="TagOperationOutcome.InvalidName"/>.</param>
public sealed record TagOperationResult(TagOperationOutcome Outcome, Id<MetadataOperation>? OperationId = null, MetadataValidationError? Error = null);

/// <summary>
/// The outcomes of asking for a tag operation.
/// </summary>
public enum TagOperationOutcome
{
    /// <summary>It runs now, or after the ones before it.</summary>
    Queued,

    /// <summary>The new name can't be a tag.</summary>
    InvalidName,

    /// <summary>There is nothing to change: no tag was given, or the only one is spelled like the new name already.</summary>
    NothingToDo,

    /// <summary>A metadata import runs or waits, and tags can't be changed meanwhile (D1182).</summary>
    ImportRunning,

    /// <summary>No library is open, the operation is gone, or it's in no state for this.</summary>
    Unavailable,
}

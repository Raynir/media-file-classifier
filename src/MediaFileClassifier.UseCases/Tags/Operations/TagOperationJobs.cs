namespace MediaFileClassifier.UseCases.Tags.Operations;

/// <summary>
/// Job and stage keys of the library-wide tag operations (E07-S05-T02).
/// </summary>
public static class TagOperationJobs
{
    /// <summary>
    /// The job type. Each operation, and each undo of one, is a job of its own.
    /// </summary>
    public const string Job = "tags.operation";

    /// <summary>
    /// The stage that runs the operation named by the work item's payload.
    /// </summary>
    public const string Stage = "tags.operation.run";
}

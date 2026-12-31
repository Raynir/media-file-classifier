using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// A job ran to its end (E15-S01-T02): its final counters and how it ended.
/// </summary>
/// <param name="Progress">The job's counters when it ended.</param>
/// <param name="State">How it ended: <see cref="ProcessingJobState.Completed"/> or <see cref="ProcessingJobState.Failed"/>
/// (every work item failed).</param>
public sealed record JobFinishedEventArgs(JobProgress Progress, ProcessingJobState State)
{
    /// <summary>
    /// Gets the library the job ran in. While that library closes, the open one is the next already. <see langword="null"/>
    /// when it isn't known.
    /// </summary>
    public IOpenLibrary? Library { get; init; }

    /// <summary>
    /// Gets how long ago this run of the app got to know the job, so waiting and pauses count too. <see langword="null"/>
    /// when it isn't known.
    /// </summary>
    public TimeSpan? Elapsed { get; init; }
}

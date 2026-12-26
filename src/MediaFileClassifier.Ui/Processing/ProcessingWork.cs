using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.UseCases.Analysis.Pipeline;

namespace MediaFileClassifier.Ui.Processing;

/// <summary>
/// Tells the AI analysis in a job's progress from the rest, which the limits treat differently.
/// </summary>
public static class ProcessingWork
{
    /// <summary>
    /// Gets the items of a job still waiting for AI analysis.
    /// </summary>
    /// <param name="job">The job's progress.</param>
    /// <returns>The count.</returns>
    public static int AiPending(JobProgress job)
    {
        ArgumentNullException.ThrowIfNull(job);

        return job.Stages.Where(stage => AnalysisStages.IsAnalysisStage(stage.Stage)).Sum(stage => stage.Pending);
    }

    /// <summary>
    /// Gets a value indicating whether all a job still has to do is AI analysis.
    /// </summary>
    /// <param name="job">The job's progress.</param>
    /// <returns><see langword="true"/> when nothing else is left.</returns>
    public static bool IsOnlyAi(JobProgress job)
    {
        ArgumentNullException.ThrowIfNull(job);

        return AiPending(job) > 0 && job.Stages.All(stage => stage.Pending == 0 || AnalysisStages.IsAnalysisStage(stage.Stage));
    }
}

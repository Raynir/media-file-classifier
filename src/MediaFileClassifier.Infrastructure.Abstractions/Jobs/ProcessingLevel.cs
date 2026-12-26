namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// How fast background processing may run (D1021), from the least to the most strict. Searching is never slowed.
/// </summary>
public enum ProcessingLevel
{
    /// <summary>
    /// No limits apart from the user's own settings.
    /// </summary>
    FullSpeed,

    /// <summary>
    /// A quarter of the file and thumbnail jobs, and one AI item at a time with a rest after each for as long as it took.
    /// </summary>
    SlowDown,

    /// <summary>
    /// AI analysis waits; file and thumbnail jobs run as in <see cref="SlowDown"/>, unless only the schedule
    /// holds AI analysis (<see cref="ProcessingLimitState.FilesAtFullSpeed"/>).
    /// </summary>
    PauseAi,
}

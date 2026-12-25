namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// Told when the jobs of a library have stopped and before the library closes, to store what it still holds in
/// memory for that library (E02-S08-T02), such as work to queue, which runs when the library is opened again.
/// </summary>
public interface IProcessingStopHandler
{
    /// <summary>
    /// Called once per stop, when no job is running any more.
    /// </summary>
    /// <param name="scheduler">The stopped scheduler. It still stores jobs, but starts none.</param>
    /// <returns>A task that completes when everything is stored. The library closes only then.</returns>
    Task OnStoppedAsync(IJobScheduler scheduler);
}

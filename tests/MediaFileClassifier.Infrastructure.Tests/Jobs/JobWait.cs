using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.Jobs;

/// <summary>
/// The job waits the job tests share, built on <see cref="TestWait"/>.
/// </summary>
internal static class JobWait
{
    /// <summary>
    /// Waits until the job is in <paramref name="state"/>.
    /// </summary>
    /// <param name="jobs">The library's jobs.</param>
    /// <param name="jobId">The job.</param>
    /// <param name="state">The state to wait for.</param>
    /// <param name="timeout">The timeout before the CI multiplier; <see cref="TestWait.DefaultTimeout"/> when null.</param>
    /// <returns>The job in that state.</returns>
    public static async Task<ProcessingJob> UntilStateAsync(this IJobRepository jobs, Id<ProcessingJob> jobId, ProcessingJobState state, TimeSpan? timeout = null) =>
        (await TestWait.UntilAsync(
            token => jobs.GetJobAsync(jobId, token),
            job => job?.State == state,
            job => $"the job to be {state}; it's {job?.State.ToString() ?? "missing"}",
            timeout))!;
}

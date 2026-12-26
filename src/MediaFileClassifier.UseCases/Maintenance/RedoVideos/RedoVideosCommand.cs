using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Maintenance.RedoVideos;

/// <summary>
/// Queues a job that redoes the videos imported while FFmpeg was missing (MFC-1157, D068): thumbnail, technical
/// metadata, and analysis. It runs when the library opens with FFmpeg available and from the "Redo videos" command.
/// </summary>
public sealed record RedoVideosCommand : IRequest<RedoVideosResult>;

/// <summary>
/// What <see cref="RedoVideosCommand"/> did.
/// </summary>
/// <param name="Outcome">Whether the job started, and why not.</param>
/// <param name="ItemCount">The number of videos queued.</param>
/// <param name="JobId">The job, when it started.</param>
public sealed record RedoVideosResult(RedoVideosOutcome Outcome, int ItemCount = 0, Id<ProcessingJob>? JobId = null);

/// <summary>
/// Whether a video redo job started.
/// </summary>
public enum RedoVideosOutcome
{
    /// <summary>
    /// The job is queued.
    /// </summary>
    Started,

    /// <summary>
    /// No video carries the FFmpeg-unavailable warnings.
    /// </summary>
    NothingToDo,

    /// <summary>
    /// A redo job is still unfinished.
    /// </summary>
    Busy,

    /// <summary>
    /// FFmpeg isn't available, so redoing would give the same result.
    /// </summary>
    FfmpegUnavailable,

    /// <summary>
    /// No library is open, or processing isn't available.
    /// </summary>
    Unavailable,
}

/// <summary>
/// Handles <see cref="RedoVideosCommand"/>.
/// </summary>
/// <param name="capabilities">Tells whether FFmpeg was found.</param>
/// <param name="logger">Logger.</param>
/// <param name="jobs">The job system, or <c>null</c> where there's none.</param>
public sealed class RedoVideosCommandHandler(ICapabilityService capabilities, ILogger<RedoVideosCommandHandler> logger, IJobSystem? jobs = null)
    : IRequestHandler<RedoVideosCommand, RedoVideosResult>
{
    // The busy check and the enqueue are one step, so two quick triggers don't queue two jobs.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <inheritdoc />
    public async Task<RedoVideosResult> Handle(RedoVideosCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (jobs?.Current is not { } scheduler)
        {
            return new(RedoVideosOutcome.Unavailable);
        }

        if (!capabilities.Get(KnownCapabilities.VideoAnalysis).IsAvailable)
        {
            return new(RedoVideosOutcome.FfmpegUnavailable);
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var library = scheduler.Library;
            var unfinished = await library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false);
            if (unfinished.Any(job => job.Type == MaintenanceJobs.VideoRedoJob))
            {
                return new(RedoVideosOutcome.Busy);
            }

            var ids = await library.Items.GetIdsWithWarningsAsync(MediaType.Video, RedoVideoStage.IsFfmpegMissing, cancellationToken).ConfigureAwait(false);
            if (ids.Count == 0)
            {
                return new(RedoVideosOutcome.NothingToDo);
            }

            var jobId = await scheduler.EnqueueJobAsync(
                new JobRequest(
                    MaintenanceJobs.VideoRedoJob,
                    "Redo videos after FFmpeg install",
                    JobPriority.Import,
                    [.. ids.Select(id => new WorkItemRequest(MaintenanceJobs.VideoRedoStage, id, null))]),
                cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Queued the redo of {Count} videos of {Library} now that FFmpeg is available", ids.Count, library.Library.Name);
            return new(RedoVideosOutcome.Started, ids.Count, jobId);
        }
        finally
        {
            Gate.Release();
        }
    }
}

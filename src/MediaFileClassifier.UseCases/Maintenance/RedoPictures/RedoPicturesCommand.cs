using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Maintenance.RedoPictures;

/// <summary>
/// Queues a job that redoes the pictures imported while their format couldn't be decoded on this device (E03-S08):
/// thumbnail, perceptual hash and analysis. Only formats that can be decoded now are redone. It runs when a library
/// opens and when a format becomes available, and returns the number of pictures queued.
/// </summary>
public sealed record RedoPicturesCommand : IRequest<int>;

/// <summary>
/// Handles <see cref="RedoPicturesCommand"/>.
/// </summary>
/// <param name="capabilities">Tells which formats can be decoded.</param>
/// <param name="logger">Logger.</param>
/// <param name="jobs">The job system, or <c>null</c> where there's none.</param>
public sealed class RedoPicturesCommandHandler(ICapabilityService capabilities, ILogger<RedoPicturesCommandHandler> logger, IJobSystem? jobs = null)
    : IRequestHandler<RedoPicturesCommand, int>
{
    private static readonly CapabilityDefinition[] Formats = [KnownCapabilities.HeicImages, KnownCapabilities.AvifImages];

    // The busy check and the enqueue are one step, so two quick triggers don't queue two jobs.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <inheritdoc />
    public async Task<int> Handle(RedoPicturesCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var available = Formats.Where(format => capabilities.Get(format).IsAvailable).Select(format => format.Id).ToHashSet(StringComparer.Ordinal);
        if (jobs?.Current is not { } scheduler || available.Count == 0)
        {
            return 0;
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var library = scheduler.Library;
            var unfinished = await library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false);
            if (unfinished.Any(job => job.Type == MaintenanceJobs.PictureRedoJob))
            {
                return 0;
            }

            var ids = await library.Items.GetIdsWithWarningsAsync(
                MediaType.Image,
                warning => warning.Code == ThumbnailWarnings.ThumbnailDecoderUnavailable && warning.Detail is { } format && available.Contains(format),
                cancellationToken).ConfigureAwait(false);
            if (ids.Count == 0)
            {
                return 0;
            }

            await scheduler.EnqueueJobAsync(
                new JobRequest(
                    MaintenanceJobs.PictureRedoJob,
                    "Redo pictures after codec install",
                    JobPriority.Import,
                    [.. ids.Select(id => new WorkItemRequest(MaintenanceJobs.PictureRedoStage, id, null))]),
                cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Queued the redo of {Count} pictures of {Library} now that they can be decoded", ids.Count, library.Library.Name);
            return ids.Count;
        }
        finally
        {
            Gate.Release();
        }
    }
}

using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;

namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// Shows how far a job is through a long video's frames, in <see cref="JobProgress.Frames"/> (MFC-1246).
/// </summary>
public interface IFrameReadTracker
{
    /// <summary>
    /// Starts following one video's reading.
    /// </summary>
    /// <param name="jobId">The job that reads it.</param>
    /// <returns>Takes the reading's progress; dispose it when the reading is over.</returns>
    IFrameReading Start(Id<ProcessingJob> jobId);
}

/// <summary>
/// One video's reading, as followed by <see cref="IFrameReadTracker"/>.
/// </summary>
public interface IFrameReading : IProgress<FrameReadProgress>, IDisposable
{
}

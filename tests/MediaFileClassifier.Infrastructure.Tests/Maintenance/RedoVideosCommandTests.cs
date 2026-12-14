using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Maintenance;
using MediaFileClassifier.UseCases.Maintenance.RedoVideos;

namespace MediaFileClassifier.Infrastructure.Tests.Maintenance;

/// <summary>
/// Redoing videos imported while FFmpeg was missing, with a real library, job system and thumbnail cache (MFC-1157).
/// </summary>
public sealed class RedoVideosCommandTests : IAsyncLifetime
{
    private ImportTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ICapabilityService Capabilities => bed.Get<ICapabilityService>();

    public async ValueTask InitializeAsync()
    {
        bed = await ImportTestBed.CreateAsync();

        // Imported while FFmpeg is missing, even where it is installed.
        Capabilities.SetUnavailable(KnownCapabilities.VideoAnalysis, CapabilityReasons.FfmpegMissing());
        bed.Copy(SampleMedia.ShortVideo, "clips/short.mp4");
        bed.Copy(SampleMedia.JpegWithExif, "photo.jpg");
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
    }

    public async ValueTask DisposeAsync() => await bed.DisposeAsync();

    [Fact]
    public async Task Redo_FfmpegStillMissing_DoesNothing()
    {
        var result = await bed.Sender.Send(new RedoVideosCommand(), Token);

        Assert.Equal(RedoVideosOutcome.FfmpegUnavailable, result.Outcome);
        Assert.Empty(await bed.Library.Jobs.GetUnfinishedJobsAsync(Token));
    }

    [Fact]
    public async Task Redo_NoVideoWithTheWarnings_QueuesNothing()
    {
        Capabilities.SetAvailable(KnownCapabilities.VideoAnalysis);
        var video = await VideoAsync();
        var metadata = (await bed.Library.Items.GetTechnicalMetadataAsync(video.Id, Token))!;
        await bed.Library.Items.ReplaceTechnicalMetadataAsync(metadata with { Warnings = [] }, Token);

        var result = await bed.Sender.Send(new RedoVideosCommand(), Token);

        Assert.Equal(RedoVideosOutcome.NothingToDo, result.Outcome);
        Assert.Null(result.JobId);
    }

    [Fact]
    public async Task Redo_FfmpegAvailableButNotFound_LeavesTheVideoAsItWas()
    {
        Assert.SkipWhen(ThumbnailTestSupport.HasFfmpeg, "FFmpeg is installed here, so the redo succeeds (see the next test).");
        Capabilities.SetAvailable(KnownCapabilities.VideoAnalysis);
        var video = await VideoAsync();

        var result = await bed.Sender.Send(new RedoVideosCommand(), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Equal(RedoVideosOutcome.Started, result.Outcome);
        Assert.Equal(ProcessingJobState.Completed, (await bed.Library.Jobs.GetJobAsync(result.JobId!.Value, Token))!.State);
        Assert.Contains(
            (await bed.Library.Items.GetTechnicalMetadataAsync(video.Id, Token))!.Warnings,
            warning => warning.Code == ThumbnailWarnings.ThumbnailFfmpegUnavailable);
    }

    [Fact]
    public async Task Redo_FfmpegInstalled_RedoesOnlyTheAffectedVideo_ClearsTheWarnings_AndQueuesItsAnalysis()
    {
        Assert.SkipUnless(ThumbnailTestSupport.HasFfmpeg, "FFmpeg isn't installed on this machine.");
        var video = await VideoAsync();
        var photo = (await bed.ItemsAsync()).Single(item => item.MediaType == MediaType.Image);
        var photoMetadata = await bed.Library.Items.GetTechnicalMetadataAsync(photo.Id, Token);
        var before = await bed.Library.Items.GetTechnicalMetadataAsync(video.Id, Token);
        Assert.Contains(before!.Warnings, warning => warning.Code == ThumbnailWarnings.ThumbnailFfmpegUnavailable);
        Assert.False(File.Exists(bed.Library.Layout.GetThumbnailPath(video.Id, ThumbnailSize.Small)));
        bed.Store.SetValue(KnownSettings.AnalyzeAutomatically, true);
        Capabilities.SetAvailable(KnownCapabilities.VideoAnalysis);

        var result = await bed.Sender.Send(new RedoVideosCommand(), Token);
        await bed.WaitUntilIdleAsync();
        await bed.Get<AutoAnalyzeBatcher>().FlushAsync();
        await bed.WaitUntilIdleAsync();

        Assert.Equal(RedoVideosOutcome.Started, result.Outcome);
        Assert.Equal(1, result.ItemCount);
        var after = (await bed.Library.Items.GetTechnicalMetadataAsync(video.Id, Token))!;
        Assert.DoesNotContain(after.Warnings, warning => warning.Code is ThumbnailWarnings.ThumbnailFfmpegUnavailable or MetadataWarnings.FfmpegUnavailable);
        Assert.NotNull(after.Duration);
        Assert.True(File.Exists(bed.Library.Layout.GetThumbnailPath(video.Id, ThumbnailSize.Small)));
        Assert.Equal(photoMetadata!.Warnings, (await bed.Library.Items.GetTechnicalMetadataAsync(photo.Id, Token))!.Warnings);
        Assert.Equal(photo.StatusChangedAt, (await bed.Library.Items.GetAsync(photo.Id, Token))!.StatusChangedAt);
        Assert.Equal(1, await CountAnalysisJobsAsync());

        // Idempotent: nothing is left to redo.
        Assert.Equal(RedoVideosOutcome.NothingToDo, (await bed.Sender.Send(new RedoVideosCommand(), Token)).Outcome);
    }

    [Fact]
    public async Task Redo_AJobIsUnfinished_IsBusy()
    {
        Capabilities.SetAvailable(KnownCapabilities.VideoAnalysis);
        await bed.Library.Jobs.AddJobAsync(
            new ProcessingJob { Id = Domain.Identity.Id<ProcessingJob>.New(), Type = MaintenanceJobs.VideoRedoJob, Description = "Redo", CreatedAt = LibraryTestBed.Start },
            [],
            Token);

        var result = await bed.Sender.Send(new RedoVideosCommand(), Token);

        Assert.Equal(RedoVideosOutcome.Busy, result.Outcome);
    }

    [Fact]
    public async Task OnFfmpegAvailable_TheLibraryOpen_QueuesTheRedoWithoutACommand()
    {
        using var trigger = bed.Get<RedoVideosOnFfmpegAvailable>();
        trigger.Start();

        Capabilities.SetAvailable(KnownCapabilities.VideoAnalysis);
        await TestWait.UntilAsync(
            async _ => await CountJobsAsync(MaintenanceJobs.VideoRedoJob),
            count => count == 1,
            count => $"{count} redo jobs were queued");
    }

    private Task<int> CountAnalysisJobsAsync() => CountJobsAsync("analysis");

    private async Task<int> CountJobsAsync(string type) =>
        (await bed.Library.Jobs.GetRecentJobsAsync(100, Token)).Count(job => job.Type == type);

    private async Task<MediaItem> VideoAsync() => (await bed.ItemsAsync()).Single(item => item.MediaType == MediaType.Video);
}

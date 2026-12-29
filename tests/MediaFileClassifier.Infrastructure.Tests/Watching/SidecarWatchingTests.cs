using System.Collections.Concurrent;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.Infrastructure.Abstractions.Watching;
using MediaFileClassifier.Infrastructure.Files;
using MediaFileClassifier.Infrastructure.Media.Sidecars;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Monitoring;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Watching;

/// <summary>
/// The app writes sidecars into the folders it watches (E07-S10-T03); its own files must not look like changes there.
/// </summary>
public sealed class SidecarWatchingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SidecarsWrittenReplacedAndGivenUp_AreNotReportedAsChanges()
    {
        var reported = new Reported();
        await using var bed = await ImportTestBed.CreateAsync(configure: services => services
            .AddSingleton<IFolderWatcherFactory>(new FileSystemFolderWatcherFactory())
            .AddSingleton<INotificationHandler<FolderChangesDetected>>(reported));
        var photo = bed.Copy(SampleMedia.JpegWithExif, "photo.jpg");
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
        var manager = bed.Get<FolderWatchManager>();
        manager.Start();
        await manager.RefreshAsync();
        Assert.Contains(bed.Folder.Id, manager.WatchedFolders);

        var writer = new XmpSidecarWriter(new SidecarLocator(), NullLogger<XmpSidecarWriter>.Instance);
        Assert.Equal(SidecarWriteResult.Written, await writer.WriteAsync(photo, new SidecarUpdate { Tags = [TagName.From("first")] }, Token));
        Assert.Equal(SidecarWriteResult.Written, await writer.WriteAsync(photo, new SidecarUpdate { Tags = [TagName.From("second")] }, Token));

        // Another tool saves the sidecar in between, so the temporary file is deleted without replacing it.
        var disturbed = new XmpSidecarWriter(
            new SidecarLocator(), NullLogger<XmpSidecarWriter>.Instance, _ => File.AppendAllText(photo + ".xmp", "\n"));
        Assert.Equal(SidecarWriteResult.InUse, await disturbed.WriteAsync(photo, new SidecarUpdate { Tags = [TagName.From("third")] }, Token));

        // Events come in order, and a new file waits longest, so whatever the sidecars caused is reported before it.
        bed.Copy(SampleMedia.PngWithAlpha, "marker.png");
        await TestWait.UntilAsync(() => reported.Paths.Contains("marker.png"), () => "the marker to be reported");

        Assert.Equal(["marker.png"], reported.Paths.Distinct());
    }

    private sealed class Reported : INotificationHandler<FolderChangesDetected>
    {
        public ConcurrentQueue<string> Paths { get; } = new();

        public Task Handle(FolderChangesDetected notification, CancellationToken cancellationToken)
        {
            foreach (var change in notification.Changes)
            {
                Paths.Enqueue(change.RelativePath);
            }

            return Task.CompletedTask;
        }
    }
}

#pragma warning disable RS0030 // real-clock folder watching flow, D760; wall-clock reads in test data or the real clock for the code under test, MFC-1137
using System.Collections.Concurrent;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Watching;
using MediaFileClassifier.Infrastructure.Files;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Monitoring;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Watching;

/// <summary>
/// The watching flow on a real folder (E04-S01-T02): the file-system watcher feeds the change buffer, which checks the
/// real files; on the system clock where real file-system events are involved, on a manual clock otherwise.
/// </summary>
public sealed class FolderWatchingFlowTests
{
    [Fact]
    public async Task Copy_OfALargeVideo_IsReportedOnce_AfterTheCopyCompletes()
    {
        var token = TestContext.Current.CancellationToken;
        using var folder = new TemporaryFolder();
        var handle = LocalFolder.ToHandle(folder.Path);
        var folderId = Id<IndexedFolder>.New();
        var reported = new ConcurrentQueue<(FolderChange Change, DateTimeOffset At)>();
        using var buffer = new FolderChangeBuffer(new FileSystemMediaFileSource(), TimeProvider.System, NullLogger.Instance, (_, changes, _) =>
        {
            foreach (var change in changes)
            {
                reported.Enqueue((change, DateTimeOffset.UtcNow));
            }

            return Task.CompletedTask;
        });
        using var watcher = new FileSystemFolderWatcherFactory().Watch(handle);
        watcher.Changed += (_, change) => buffer.Record(folderId, handle, change);

        // A slow copy: 40 MB in 1 MB chunks, pausing between them, with the file open for writing all along.
        var chunk = new byte[1 << 20];
        DateTimeOffset copied;
        await using (var copy = new FileStream(folder.Combine("clip.mp4"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            for (var index = 0; index < 40; index++)
            {
                await copy.WriteAsync(chunk, token);
                await copy.FlushAsync(token);
                await Task.Delay(50, token);
            }

            copied = DateTimeOffset.UtcNow;
        }

        await TestWait.UntilAsync(() => !reported.IsEmpty, () => "the copied file to be reported");

        // A file created after the report: the watcher reports events in order, so a late event of the copy is recorded
        // before the marker's, is due no later, and is reported with it or before it (a locked clip only waits longer,
        // and then the marker's report proves nothing; so the clip's first report is waited for above). The buffer runs
        // on the real clock here, because the copy and the file system's events do (MFC-1130).
        await File.WriteAllTextAsync(folder.Combine("marker.txt"), "after the copy", token);
        await TestWait.UntilAsync(
            () => reported.Any(entry => entry.Change.RelativePath == "marker.txt"),
            () => $"the marker to be reported; reported {string.Join(", ", reported.Select(entry => entry.Change.RelativePath))}");

        var (change, at) = Assert.Single(reported, entry => entry.Change.RelativePath != "marker.txt");
        Assert.Equal((FolderChangeKind.Changed, "clip.mp4", 40L << 20), (change.Kind, change.RelativePath, change.Stat!.Length));
        Assert.True(at >= copied, "The file was reported before the copy completed.");
        Assert.Equal(0, buffer.PendingCount);
    }

    [Fact]
    public async Task RenamedFolder_ThatIsGoneWhenChecked_IsDropped()
    {
        // MFC-1032: a gone rename taken for a folder, or a folder renamed again, has nothing left to list.
        using var folder = new TemporaryFolder();
        var handle = LocalFolder.ToHandle(folder.Path);
        var clock = new ManualClock();
        var reported = new ConcurrentQueue<FolderChange>();
        using var buffer = new FolderChangeBuffer(new FileSystemMediaFileSource(), clock, NullLogger.Instance, (_, changes, _) =>
        {
            foreach (var change in changes)
            {
                reported.Enqueue(change);
            }

            return Task.CompletedTask;
        });

        buffer.Record(Id<IndexedFolder>.New(), handle, new FolderWatchEvent(FolderWatchEventKind.Renamed, "Photos2", "Photos", IsDirectory: true));

        // It's checked again twice first, in case its next rename comes late. No file-system event is involved, so the
        // buffer runs on a manual clock: each poll moves it on by a tick, and a tick that finds a check still running on
        // the real folder is skipped, so the drop comes after however many ticks the checks need.
        await TestWait.UntilAsync(
            () =>
            {
                clock.Advance(FolderChangeBuffer.Tick);
                return buffer.PendingCount == 0;
            },
            () => $"the rename to be dropped; {buffer.PendingCount} pending");
        Assert.Empty(reported);
    }
}

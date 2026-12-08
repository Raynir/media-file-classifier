using System.Collections.Concurrent;
using MediaFileClassifier.Infrastructure.Abstractions.Watching;
using MediaFileClassifier.Infrastructure.Files;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.Watching;

/// <summary>
/// Tests for <c>FileSystemFolderWatcher</c> (E04-S01-T01) on a real temp folder: events carry paths relative to the
/// folder, subfolders are watched, renames keep the old path, and a missing folder can't be watched.
/// </summary>
public sealed class FileSystemFolderWatcherTests
{
    [Fact]
    public async Task Watch_ReportsChangesInSubfolders_WithRelativePaths()
    {
        using var folder = new TemporaryFolder();
        Directory.CreateDirectory(folder.Combine("2024"));
        using var watcher = new FileSystemFolderWatcherFactory().Watch(LocalFolder.ToHandle(folder.Path));
        var events = new ConcurrentQueue<FolderWatchEvent>();
        watcher.Changed += (_, change) => events.Enqueue(change);

        await File.WriteAllBytesAsync(folder.Combine("2024", "a.jpg"), [1, 2, 3], TestContext.Current.CancellationToken);
        await TestWait.UntilAsync(() => events.Any(change => change.Kind == FolderWatchEventKind.Created && change.RelativePath == "2024/a.jpg"), () => Seen("Created 2024/a.jpg", events));

        File.Move(folder.Combine("2024", "a.jpg"), folder.Combine("2024", "b.jpg"));
        await TestWait.UntilAsync(() => events.Any(change => change is { Kind: FolderWatchEventKind.Renamed, RelativePath: "2024/b.jpg", OldRelativePath: "2024/a.jpg" }), () => Seen("Renamed 2024/a.jpg to 2024/b.jpg", events));

        Directory.CreateDirectory(folder.Combine("2025"));
        await TestWait.UntilAsync(() => events.Any(change => change is { Kind: FolderWatchEventKind.Created, RelativePath: "2025", IsDirectory: true }), () => Seen("Created folder 2025", events));
    }

    [Fact]
    public async Task Watch_ReportsAnAttributeOnlyChange_LikeAPlaceholderMadeLocal()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "File attributes for cloud files exist only on Windows.");
        using var folder = new TemporaryFolder();
        var path = folder.Combine("a.jpg");
        await File.WriteAllBytesAsync(path, [1, 2, 3], TestContext.Current.CancellationToken);
        File.SetAttributes(path, FileAttributes.Offline);
        using var watcher = new FileSystemFolderWatcherFactory().Watch(LocalFolder.ToHandle(folder.Path));
        var events = new ConcurrentQueue<FolderWatchEvent>();
        watcher.Changed += (_, change) => events.Enqueue(change);

        // Neither the size nor the modification time changes.
        File.SetAttributes(path, FileAttributes.Normal);

        await TestWait.UntilAsync(() => events.Any(change => change is { Kind: FolderWatchEventKind.Changed, RelativePath: "a.jpg" }), () => Seen("Changed a.jpg", events));
    }

    [Fact]
    public async Task Watch_AFolderRenamedTwiceAtOnce_ReportsItsFirstRenameAsAFolderOrGone()
    {
        // MFC-1032: the first event may come after the second rename, when its new name is gone.
        using var folder = new TemporaryFolder();
        Directory.CreateDirectory(folder.Combine("Photos"));
        using var watcher = new FileSystemFolderWatcherFactory().Watch(LocalFolder.ToHandle(folder.Path));
        var events = new ConcurrentQueue<FolderWatchEvent>();
        watcher.Changed += (_, change) => events.Enqueue(change);

        Directory.Move(folder.Combine("Photos"), folder.Combine("Photos2"));
        Directory.Move(folder.Combine("Photos2"), folder.Combine("Photos3"));
        await TestWait.UntilAsync(() => events.Any(change => change is { Kind: FolderWatchEventKind.Renamed, RelativePath: "Photos3" }), () => Seen("Renamed to Photos3", events));

        var first = Assert.Single(events, change => change is { Kind: FolderWatchEventKind.Renamed, RelativePath: "Photos2", OldRelativePath: "Photos" });
        Assert.True(first.IsDirectory || first.IsGone);
    }

    [Fact]
    public void Watch_AMissingFolder_Throws()
    {
        using var folder = new TemporaryFolder();

        Assert.Throws<DirectoryNotFoundException>(() => new FileSystemFolderWatcherFactory().Watch(LocalFolder.ToHandle(folder.Combine("missing"))));
    }

    [Fact]
    public async Task Dispose_StopsTheEvents()
    {
        using var folder = new TemporaryFolder();
        var watcher = new FileSystemFolderWatcherFactory().Watch(LocalFolder.ToHandle(folder.Path));
        var raised = 0;
        watcher.Changed += (_, _) => Interlocked.Increment(ref raised);

        // A second watcher, still running, sees the write: the disposed one would have had it by then too.
        using var witness = new FileSystemFolderWatcherFactory().Watch(LocalFolder.ToHandle(folder.Path));
        var seen = new ConcurrentQueue<FolderWatchEvent>();
        witness.Changed += (_, change) => seen.Enqueue(change);

        watcher.Dispose();
        await File.WriteAllBytesAsync(folder.Combine("a.jpg"), [1], TestContext.Current.CancellationToken);
        await TestWait.UntilAsync(() => seen.Any(change => change.RelativePath == "a.jpg"), () => Seen("any a.jpg event", seen));

        Assert.Equal(0, Volatile.Read(ref raised));
    }

    private static string Seen(string expected, IEnumerable<FolderWatchEvent> events) =>
        $"{expected}; saw [{string.Join(", ", events.Select(change => $"{change.Kind} {change.RelativePath}"))}]";
}

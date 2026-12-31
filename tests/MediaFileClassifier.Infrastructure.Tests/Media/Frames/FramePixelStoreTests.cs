using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Media.Frames;
using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Frames;

/// <summary>
/// Tests <see cref="FramePixelStore"/> (MFC-1244): a fixed amount of memory for any number of frames, the same pixels
/// back, and no file left.
/// </summary>
public sealed class FramePixelStoreTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(11)]
    [InlineData(500)]
    [InlineData(5000)]
    public void Add_AnyNumberOfFrames_KeepsWithinTheMemoryLimit_AndReadsTheSamePixels(int count)
    {
        const int Size = 1000;
        const long Limit = (10 * Size) + 1;
        using var folder = new TemporaryFolder();
        using var store = new FramePixelStore(Limit, () => FramePixelStore.OpenFile(folder.Path));

        var frames = new List<FramePixels>();
        for (var index = 0; index < count; index++)
        {
            frames.Add(store.Add(Pixels(index, Size)));
            Assert.InRange(store.BytesInMemory, 0, Limit);
        }

        // Within the limit all in memory without a file, past it all in the file.
        Assert.Equal(count <= 10 ? count * Size : 0, store.BytesInMemory);
        Assert.Equal(count <= 10 ? 0 : 1, Directory.GetFiles(folder.Path).Length);
        Assert.All(frames, frame => Assert.Equal(Size, frame.Length));

        // Backwards, so the reads don't depend on the order.
        for (var index = count - 1; index >= 0; index--)
        {
            Assert.Equal(Pixels(index, Size), frames[index].Read().ToArray());
            var copy = new byte[Size + 1];
            frames[index].CopyTo(copy);
            Assert.Equal(Pixels(index, Size), copy[..Size]);
        }
    }

    [Fact]
    public void Add_TheFramesOfTheDefaultLimit_AtTheLargestSize_NeverNeedAFile()
    {
        var options = FrameSamplingOptions.Default;
        using var store = new FramePixelStore(openFile: () => throw new InvalidOperationException("No file is needed."));

        for (var index = 0; index < options.MaxFrames; index++)
        {
            store.Add(GC.AllocateUninitializedArray<byte>(options.MaxLongestEdge * options.MaxLongestEdge * 4));
        }

        Assert.True(store.BytesInMemory <= FramePixelStore.DefaultMemoryLimit);
    }

    [Fact]
    public void Add_TheFolderIsMissing_ThrowsAStorageError()
    {
        using var folder = new TemporaryFolder();
        using var store = new FramePixelStore(0, () => FramePixelStore.OpenFile(Path.Combine(folder.Path, "missing")));

        Assert.IsType<DirectoryNotFoundException>(Assert.Throws<FrameStorageException>(() => store.Add([1])).InnerException);
    }

    [Fact]
    public void Add_KeepsTheReservedSpaceFree_AndStopsAtTheFrameThatWouldTakeIt()
    {
        using var folder = new TemporaryFolder();
        long? free = FramePixelStore.ReservedSpace + 4;
        using var store = new FramePixelStore(0, () => FramePixelStore.OpenFile(folder.Path), () => free);

        // Exactly the reserve stays free.
        var kept = store.Add([1, 2, 3, 4]);
        free = FramePixelStore.ReservedSpace + 3;
        var error = Assert.Throws<FrameStorageException>(() => store.Add([5, 6, 7, 8]));

        Assert.Contains("1 GB", error.Message, StringComparison.Ordinal);
        Assert.Equal([1, 2, 3, 4], kept.Read().ToArray());
        Assert.Equal(4, new FileInfo(Assert.Single(Directory.GetFiles(folder.Path))).Length);
    }

    [Fact]
    public void Add_WithinTheMemoryLimit_DoesntAskForFreeSpace()
    {
        using var store = new FramePixelStore(4, freeSpace: () => throw new InvalidOperationException("No file is needed."));

        Assert.Equal([1, 2, 3, 4], store.Add([1, 2, 3, 4]).Read().ToArray());
    }

    [Fact]
    public void Add_TheFreeSpaceIsUnknown_WritesTheFrame()
    {
        using var folder = new TemporaryFolder();
        using var store = new FramePixelStore(0, () => FramePixelStore.OpenFile(folder.Path), () => null);

        Assert.Equal([1, 2], store.Add([1, 2]).Read().ToArray());
    }

    [Fact]
    public void FreeSpace_IsKnownForALocalFolder_AndUnknownForAShare()
    {
        using var folder = new TemporaryFolder();

        Assert.True(FramePixelStore.FreeSpace(folder.Path) > 0);
        if (OperatingSystem.IsWindows())
        {
            Assert.Null(FramePixelStore.FreeSpace(@"\\server\share\temp"));
        }
    }

    [Fact]
    public void Dispose_DeletesTheFile_AndItsPixelsCantBeReadAnyMore()
    {
        using var folder = new TemporaryFolder();
        var store = new FramePixelStore(0, () => FramePixelStore.OpenFile(folder.Path));
        var pixels = store.Add([1, 2, 3, 4]);
        Assert.Single(Directory.GetFiles(folder.Path));

        store.Dispose();

        Assert.Empty(Directory.GetFiles(folder.Path));
        Assert.Throws<ObjectDisposedException>(() => pixels.Read());
        Assert.Throws<ObjectDisposedException>(() => store.Add([1]));
    }

    private static byte[] Pixels(int index, int size) => [.. Enumerable.Range(0, size).Select(offset => (byte)((index * 7) + offset))];
}

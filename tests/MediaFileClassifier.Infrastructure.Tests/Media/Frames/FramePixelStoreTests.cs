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
    [InlineData(500)]
    [InlineData(5000)]
    public void Add_AnyNumberOfFrames_KeepsWithinTheMemoryLimit_AndReadsTheSamePixels(int count)
    {
        const int Size = 1000;
        const long Limit = (10 * Size) + 1;
        using var folder = new TemporaryFolder();
        using var store = new FramePixelStore(Limit, () => FramePixelStore.OpenFile(folder.Path));

        var frames = Enumerable.Range(0, count).Select(index => store.Add(Pixels(index, Size))).ToList();

        Assert.Equal(Math.Min(count, 10) * Size, store.BytesInMemory);
        Assert.All(frames, frame => Assert.Equal(Size, frame.Length));

        // Backwards, so the reads don't depend on the order.
        for (var index = count - 1; index >= 0; index--)
        {
            Assert.Equal(Pixels(index, Size), frames[index].Read().ToArray());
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

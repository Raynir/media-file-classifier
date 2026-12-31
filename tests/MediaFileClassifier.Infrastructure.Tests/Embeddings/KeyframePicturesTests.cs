using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Tests.Analysis;
using MediaFileClassifier.UseCases.Embeddings;

namespace MediaFileClassifier.Infrastructure.Tests.Embeddings;

/// <summary>
/// Tests <see cref="KeyframePictures"/> (MFC-1244).
/// </summary>
public sealed class KeyframePicturesTests
{
    [Fact]
    public void Pictures_AreReadOnlyWhenAskedFor()
    {
        using var storage = new FakeFrameStorage();
        var pictures = new KeyframePictures([.. Enumerable.Range(0, 100).Select(index => Frame(index, storage))]);

        Assert.Equal(100, pictures.Count);
        Assert.Equal(0, storage.Reads);

        var picture = pictures[42];

        Assert.Equal(1, storage.Reads);
        Assert.Equal("frame 42", picture.Name);
        Assert.Equal([42, 42, 42, 42], picture.Data.ToArray());

        Assert.Equal(3, pictures.Take(3).Count());
        Assert.Equal(4, storage.Reads);
    }

    private static KeyframeImage Frame(int index, FakeFrameStorage storage)
    {
        var value = (byte)index;
        var frame = new SampledFrame
        {
            Index = index,
            Timestamp = TimeSpan.FromSeconds(index),
            PerceptualHash = (ulong)index,
            Width = 1,
            Height = 1,
            Pixels = storage.Hold(FramePixels.InMemory(new[] { value, value, value, value })),
        };
        return new KeyframeImage(frame.ToKeyframe(Id<MediaItem>.New()), frame);
    }
}

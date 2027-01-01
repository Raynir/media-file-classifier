using Avalonia.Controls;
using Avalonia.Labs.AnimatedImage;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Browser.Previews;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Tests.Details;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;

namespace MediaFileClassifier.Ui.Tests.Browser;

// E14-S09-T01 (MFC-496): animated images play from their file, up to 64 MB decoded.
public sealed class AnimatedImagePreviewSourceTests
{
    [Theory]
    [InlineData(MediaType.AnimatedImage, false, true)]
    [InlineData(MediaType.AnimatedImage, true, false)]
    [InlineData(MediaType.Image, false, false)]
    [InlineData(MediaType.Video, false, false)]
    public void CanPreview_OnlyAnimatedImagesWhoseFolderIsThere(MediaType type, bool offline, bool expected)
    {
        var item = FakeResultSource.Summary(Id<MediaItem>.New(), 0) with { MediaType = type, IsFolderOffline = offline };

        Assert.Equal(expected, Source(SampleMedia.AnimatedGif).CanPreview(item));
    }

    [Fact]
    public Task Load_PlaysTheFile_AndDisposingStopsIt() => TestApp.RunAsync(async () =>
    {
        var preview = await Load(SampleMedia.AnimatedGif);

        Assert.NotNull(preview);
        var image = Assert.IsType<AnimatedImage>(Assert.IsType<Border>(preview.View).Child);
        Assert.True(image.IsPlaying);
        Assert.NotNull(image.Source);

        preview.Dispose();

        Assert.False(image.IsPlaying);
        Assert.Null(image.Source);
    });

    [Theory]
    [InlineData("still")]
    [InlineData("too large")]
    public Task Load_GivesNothing_ForAPictureThatStaysStill(string file) => TestApp.RunAsync(async () =>
    {
        using var temp = new TemporaryFolder();
        var path = SampleMedia.StaticGif;
        if (file == "too large")
        {
            // Two frames of 3000 x 3000 take 72 MB: over the preview's limit, under the details panel's.
            path = temp.Combine("large.gif");
            await File.WriteAllBytesAsync(path, AnimatedPreviewTests.HugeGif(3000, 3000), TestContext.Current.CancellationToken);
        }

        Assert.Null(await Load(path));
    });

    private static AnimatedImagePreviewSource Source(string path)
    {
        var thumbnails = new ThumbnailLoader(new FakeBrowserSession(), new FakeThumbnailCache(), new ThumbnailBitmapCache());
        var loader = new PreviewLoader(thumbnails, new AnimatedPreviewTests.PathFiles(path), new SkiaPreviewDecoder(new ImageConverter([new TiffImageDecoder()])));
        return new AnimatedImagePreviewSource(new DetailsSender(path), loader);
    }

    private static Task<IHoverPreview?> Load(string path)
    {
        var item = FakeResultSource.Summary(Id<MediaItem>.New(), 0) with { MediaType = MediaType.AnimatedImage };
        return Source(path).LoadAsync(item, TestContext.Current.CancellationToken);
    }

    private sealed class DetailsSender(string path) : FakeSender
    {
        protected override object? Handle(object request)
        {
            var id = ((GetItemDetailsQuery)request).ItemId;
            var name = Path.GetFileName(path);
            var location = new ItemLocation(
                id, new FileLocation(new FolderHandle(Path.GetDirectoryName(path)!, "Photos"), name), path, "Photos", ItemAvailability.Available);
            return new ItemDetails(
                id, name, "gif", MediaType.AnimatedImage, 1000, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, MediaItemStatus.Indexed, null, location, null, null, null, []);
        }
    }
}

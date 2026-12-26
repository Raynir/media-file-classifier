using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Infrastructure.Tests.Media;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Maintenance;
using MediaFileClassifier.UseCases.Maintenance.RedoPictures;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Infrastructure.Tests.Maintenance;

/// <summary>
/// Pictures imported before their codec was installed, and <see cref="RedoPicturesCommand"/> (E03-S08).
/// </summary>
public sealed class RedoPicturesCommandTests : IAsyncLifetime
{
    private readonly FakePlatformCodec codec = new();
    private ImportTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ICapabilityService Capabilities => bed.Get<ICapabilityService>();

    public async ValueTask InitializeAsync()
    {
        codec.Missing.UnionWith([PlatformImageFormat.Heic, PlatformImageFormat.Avif]);
        bed = await ImportTestBed.CreateAsync(configure: services => services.AddSingleton<IPlatformImageCodec>(codec));
        Capabilities.SetUnavailable(KnownCapabilities.HeicImages, CapabilityReasons.HeicExtensionsMissing());
        Capabilities.SetUnavailable(KnownCapabilities.AvifImages, CapabilityReasons.AvifExtensionsMissing());
        bed.Copy(SampleMedia.Heic, "photo.heic");
        bed.Copy(SampleMedia.Avif, "picture.avif");
        bed.Copy(SampleMedia.JpegWithExif, "photo.jpg");
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
    }

    public async ValueTask DisposeAsync() => await bed.DisposeAsync();

    [Fact]
    public async Task Import_CodecMissing_ImportsTheFileWithItsSizeAndWaits()
    {
        var item = await ItemAsync("photo.heic");
        var metadata = (await bed.Library.Items.GetTechnicalMetadataAsync(item.Id, Token))!;

        Assert.Equal(MediaItemStatus.Pending, item.Status);
        Assert.Equal((128, 96), (metadata.Width, metadata.Height));
        Assert.Contains(metadata.Warnings, warning => warning.Code == ThumbnailWarnings.ThumbnailDecoderUnavailable);
        Assert.NotNull(item.Hashes.ContentHash);
        Assert.Null(item.Hashes.PerceptualHash);
        Assert.Equal(0, await bed.Sender.Send(new RedoPicturesCommand(), Token));
    }

    [Fact]
    public async Task Redo_OneCodecInstalled_RedoesOnlyThatFormat()
    {
        codec.Missing.Remove(PlatformImageFormat.Heic);
        Capabilities.SetAvailable(KnownCapabilities.HeicImages);

        Assert.Equal(1, await bed.Sender.Send(new RedoPicturesCommand(), Token));
        await bed.WaitUntilIdleAsync();

        var item = await ItemAsync("photo.heic");
        Assert.Empty((await bed.Library.Items.GetTechnicalMetadataAsync(item.Id, Token))!.Warnings);
        Assert.True(File.Exists(bed.Library.Layout.GetThumbnailPath(item.Id, ThumbnailSize.Small)));
        Assert.NotNull(item.Hashes.PerceptualHash);
        Assert.Null((await ItemAsync("picture.avif")).Hashes.PerceptualHash);

        // Idempotent, and the AVIF isn't tried again and again.
        Assert.Equal(0, await bed.Sender.Send(new RedoPicturesCommand(), Token));
    }

    [Fact]
    public async Task OnDecoderAvailable_TheLibraryOpen_RedoesWithoutACommand()
    {
        using var trigger = bed.Get<RedoOnDecoderAvailable>();
        trigger.Start();

        codec.Missing.Clear();
        Capabilities.SetAvailable(KnownCapabilities.AvifImages);

        await TestWait.UntilAsync(
            async _ => (await ItemAsync("picture.avif")).Hashes.PerceptualHash,
            hash => hash is not null,
            _ => "the AVIF wasn't redone");
    }

    private async Task<MediaItem> ItemAsync(string name) => (await bed.ItemsAsync()).Single(item => item.Path.Value == name);
}

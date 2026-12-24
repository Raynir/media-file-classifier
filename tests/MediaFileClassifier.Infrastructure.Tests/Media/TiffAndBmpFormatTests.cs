using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Capabilities;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails;
using MediaFileClassifier.Testing.Files;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using static MediaFileClassifier.Infrastructure.Tests.Media.FormatTestSupport;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// Detection, metadata, thumbnails and capability of TIFF and BMP files (E03-S08-T04).
/// </summary>
public sealed class TiffAndBmpFormatTests : IDisposable
{
    private readonly TemporaryFolder folder = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => folder.Dispose();

    [Theory]
    [InlineData("wl", "scan.tif", "tiff")]
    [InlineData("wb", "scan.TIFF", "tiff")]
    [InlineData("wl8", "scan.tif", "tiff")]
    [InlineData("bmp", "drawing.bmp", "bmp")]
    [InlineData("bmp", "drawing.dib", "bmp")]
    public async Task DetectAsync_Signature_IsAStillImage(string kind, string name, string formatId)
    {
        var detection = await DetectBytesAsync(Sample(kind), name);

        Assert.True(detection.IsSupported);
        Assert.Equal(formatId, detection.Handler?.FormatId);
        Assert.Equal(MediaType.Image, detection.MediaType);
    }

    [Fact]
    public async Task DetectAsync_TextThatStartsWithBm_IsNotABitmap()
        => Assert.False((await DetectBytesAsync("BMW is a car maker from Munich."u8.ToArray(), "notes.bmp")).IsSupported);

    [Theory]
    [InlineData("tiff")]
    [InlineData("bmp")]
    [InlineData("bmp-top-down")]
    public async Task ExtractAndGenerate_File_HasDimensionsAndThumbnail(string kind)
    {
        using var first = TiffSamples.Pattern(640, 360);
        using var second = TiffSamples.Pattern(100, 100);
        var bytes = kind switch
        {
            "tiff" => TiffSamples.Tiff([first, second], new TiffOptions { Orientation = 6, RowsPerStrip = 32 }),
            _ => TiffSamples.Bmp(first, topDown: kind == "bmp-top-down"),
        };
        var path = Path.Combine(folder.Path, kind == "tiff" ? "scan.tif" : "drawing.bmp");
        await File.WriteAllBytesAsync(path, bytes, Token);
        var content = ThumbnailTestSupport.Content(path);
        var detection = await DetectFileAsync(path);

        var metadata = await detection.Handler!.MetadataExtractor.ExtractAsync(content, detection, Token);
        var thumbnails = await detection.Handler.ThumbnailGenerator.GenerateAsync(content, detection, metadata, Token);

        Assert.Equal((640, 360), (metadata.Width, metadata.Height));
        Assert.Equal(kind == "tiff" ? ImageOrientation.Rotate90 : ImageOrientation.Normal, metadata.Orientation);
        Assert.Equal(kind == "tiff" ? "Test camera" : null, metadata.CameraMake);
        Assert.Empty(thumbnails.Warnings);
        using var large = SKBitmap.Decode(thumbnails.Images[ThumbnailSize.Large]);
        Assert.Equal(kind == "tiff" ? (288, 512) : (512, 288), (large.Width, large.Height));
    }

    [Fact]
    public async Task GenerateAsync_DamagedTiff_GivesAPlaceholderWarning()
    {
        var path = Path.Combine(folder.Path, "damaged.tif");
        await File.WriteAllBytesAsync(path, Sample("wl")[..60], Token);

        var thumbnails = await ThumbnailTestSupport.GenerateAsync(path);

        Assert.Equal(ThumbnailWarnings.ThumbnailFailed, Assert.Single(thumbnails.Warnings).Code);
    }

    [Fact]
    public async Task ContributeAsync_Decoders_AreReportedAsCapabilities()
    {
        var capabilities = new CapabilityService([], NullLogger<CapabilityService>.Instance);
        var missing = new MissingDecoder();

        await new ImageFormatCapabilityContributor([new TiffImageDecoder(), missing]).ContributeAsync(capabilities, Token);

        Assert.True(capabilities.Get(KnownCapabilities.TiffImages).IsAvailable);
        Assert.False(capabilities.Get(missing.Capability).IsAvailable);
        Assert.Throws<ImageDecoderUnavailableException>(() => new ImageConverter([missing]).TryConvert(new MemoryStream([1, 2, 3]), upright: true, maxLongestEdge: null, Token));
    }

    private static byte[] Sample(string kind)
    {
        using var picture = TiffSamples.Pattern(32, 20);
        return kind == "bmp" ? TiffSamples.Bmp(picture) : TiffSamples.Tiff(picture, new TiffOptions { Mode = kind });
    }

    private sealed class MissingDecoder : IImageFormatDecoder
    {
        public CapabilityDefinition Capability { get; } = new("media.format.test", "Test pictures");

        public CapabilityReason? UnavailableReason => CapabilityReasons.NoFileExplorerOnPlatform();

        public bool Matches(ReadOnlySpan<byte> header) => true;

        public byte[] Decode(Stream content, bool upright, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

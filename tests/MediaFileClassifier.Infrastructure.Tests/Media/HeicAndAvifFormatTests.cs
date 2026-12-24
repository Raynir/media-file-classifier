using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Hashing;
using MediaFileClassifier.Infrastructure.Media.Formats;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Testing.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using static MediaFileClassifier.Infrastructure.Tests.Media.FormatTestSupport;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// Detection, metadata, limits and decoding of HEIC and AVIF files (E03-S08-T01, T02), with a fake platform codec.
/// </summary>
public sealed class HeicAndAvifFormatTests
{
    private readonly FakePlatformCodec codec = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("heic", "mif1", "heic")]
    [InlineData("heix", "mif1", "heic")]
    [InlineData("hevc", "msf1", "heic")]
    [InlineData("mif1", "heic", "heic")]
    [InlineData("mif1", "miaf", "heic")]
    [InlineData("msf1", "hevc", "heic")]
    [InlineData("avif", "mif1", "avif")]
    [InlineData("avis", "msf1", "avif")]
    [InlineData("mif1", "avif", "avif")]
    public async Task DetectAsync_Brand_TellsTheFormat(string major, string compatible, string formatId)
    {
        // Whatever the name says, the content decides.
        foreach (var name in new[] { "a.heic", "a.avif", "a.mp4", "a.jpg" })
        {
            var detection = await DetectBytesAsync(HeifSamples.FileType(major, "miaf", compatible), name);

            Assert.Equal(formatId, detection.Handler?.FormatId);
            Assert.Equal(MediaType.Image, detection.MediaType);
        }
    }

    [Theory]
    [InlineData("isom")]
    [InlineData("mp42")]
    [InlineData("qt  ")]
    [InlineData("crx ")]
    [InlineData("heiz")]
    public async Task DetectAsync_OtherBrand_IsNeither(string major)
        => Assert.False((await DetectBytesAsync(HeifSamples.FileType(major, "avif"), "a.heic")).IsSupported);

    [Fact]
    public async Task DetectAsync_Video_WithAHeicName_IsAVideo()
    {
        var detection = await DetectFileAsync(SampleMedia.ShortVideo, "photo.heic");

        Assert.Equal("mp4", detection.Handler?.FormatId);
        Assert.Equal(MediaFormatIssues.ExtensionMismatch, Assert.Single(detection.Warnings).Code);
    }

    [Fact]
    public void ReadSize_MainPictureListedTwice_UsesTheFirstEntry()
    {
        // A crafted file could repeat the entry millions of times to make reading slow. Applied twice, the picture would
        // be turned twice.
        var file = HeifSamples.RepeatedEntry(2, HeifSamples.Rotation(1), HeifSamples.Size(400, 300), HeifSamples.Rotation(1));

        Assert.Equal((300, 400), HeifStructure.ReadSize(new MemoryStream(file)));
    }

    [Fact]
    public void ReadSize_AppliesTheCropAndTheRotationOfTheMainPicture()
    {
        Assert.Equal((400, 300), Read(HeifSamples.Size(400, 300)));
        Assert.Equal((300, 400), Read(HeifSamples.Size(400, 300), HeifSamples.Rotation(1)));
        Assert.Equal((400, 300), Read(HeifSamples.Size(400, 300), HeifSamples.Rotation(2)));
        Assert.Equal((200, 390), Read(HeifSamples.Size(400, 300), HeifSamples.Crop(390, 200), HeifSamples.Rotation(3)));

        static (int Width, int Height)? Read(params byte[][] properties) => HeifStructure.ReadSize(new MemoryStream(HeifSamples.File("heic", properties)));
    }

    [Fact]
    public void ReadSize_DamagedFile_HasNoSizeAndDoesNotThrow()
    {
        var file = HeifSamples.File("heic", HeifSamples.Size(400, 300), HeifSamples.Rotation(1));
        for (var length = 0; length < file.Length; length++)
        {
            Assert.Null(HeifStructure.ReadSize(new MemoryStream(file[..length])));
        }

        // Any byte wrong gives a size or none, never an exception or an endless loop.
        foreach (var value in new byte[] { 0, 1, 7, 0x7F, 0xFF })
        {
            for (var i = 0; i < file.Length; i++)
            {
                var damaged = (byte[])file.Clone();
                damaged[i] = value;
                HeifStructure.ReadSize(new MemoryStream(damaged));
            }
        }
    }

    [Fact]
    public async Task ExtractAsync_RotatedHeic_HasTheUprightSizeAndNoOrientationLeft()
    {
        await using var services = CreateServices();
        var detection = await DetectFileAsync(SampleMedia.RotatedHeic);

        var metadata = await detection.Handler!.MetadataExtractor.ExtractAsync(Content(SampleMedia.RotatedHeic), detection, Token);

        Assert.Equal((96, 128), (metadata.Width, metadata.Height));
        Assert.Equal(ImageOrientation.Normal, metadata.Orientation);
        Assert.Contains("Rotate 90 CW", metadata.RawMetadataJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractAsync_Avif_HasItsSize()
    {
        var detection = await DetectFileAsync(SampleMedia.Avif);

        var metadata = await detection.Handler!.MetadataExtractor.ExtractAsync(Content(SampleMedia.Avif), detection, Token);

        Assert.Equal((128, 96), (metadata.Width, metadata.Height));
        Assert.Empty(metadata.Warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryConvert_Picture_KeepsItsRowsInOrder(bool upright)
    {
        var converted = Converter().TryConvert(File.OpenRead(SampleMedia.RotatedHeic), upright, maxLongestEdge: null, Token);

        using var picture = SKBitmap.Decode(converted);
        Assert.Equal((120, 80), (picture.Width, picture.Height));
        Assert.True(picture.GetPixel(119, 0) is { Red: > 240, Green: 0, Blue: 0, Alpha: 255 });
        Assert.True(picture.GetPixel(0, 79) is { Red: 0, Green: > 240, Blue: 0 });
    }

    [Fact]
    public void TryConvert_PixelsThatDoNotMatchTheSize_AreRefused()
        => Assert.Throws<InvalidDataException>(() => new BmpImage(4, 4, hasAlpha: false).WritePicture(new byte[12]));

    [Theory]
    [InlineData("heic", 20_000, 10_000, true)]
    [InlineData("heic", 20_000, 10_001, false)]
    [InlineData("avif", 10_000, 10_000, true)]
    [InlineData("avif", 10_000, 10_001, false)]
    public void TryConvert_FileThatClaimsTooManyPixels_IsNotOpened(string brand, uint width, uint height, bool opens)
    {
        var file = new MemoryStream(HeifSamples.File(brand, HeifSamples.Size(width, height)));

        var error = Record.Exception(() => Converter().TryConvert(file, upright: true, maxLongestEdge: null, Token));

        Assert.Equal(opens, codec.Opened == 1);
        Assert.Equal(opens, error is null);
        Assert.True(opens || error is InvalidDataException);
    }

    [Fact]
    public void TryConvert_CodecFindsMorePixelsThanClaimed_IsNotDecoded()
    {
        codec.Size = (20_000, 10_001);
        var file = new MemoryStream(HeifSamples.File("heic", HeifSamples.Size(40, 30)));

        Assert.Throws<InvalidDataException>(() => Converter().TryConvert(file, upright: true, maxLongestEdge: null, Token));
        Assert.Equal(0, codec.Decoded);
    }

    [Fact]
    public async Task CodecMissing_ThumbnailWaitsAndNothingElseFails()
    {
        codec.Missing.Add(PlatformImageFormat.Heic);
        var detection = await DetectFileAsync(SampleMedia.Heic);
        var metadata = await detection.Handler!.MetadataExtractor.ExtractAsync(Content(SampleMedia.Heic), detection, Token);

        var thumbnails = await new ImageThumbnailer(Converter(), NullLogger<ImageThumbnailer>.Instance).GenerateAsync(Content(SampleMedia.Heic), detection, metadata, Token);

        var warning = Assert.Single(thumbnails.Warnings);
        Assert.Equal((ThumbnailWarnings.ThumbnailDecoderUnavailable, KnownCapabilities.HeicImages.Id), (warning.Code, warning.Detail));
        await using var file = File.OpenRead(SampleMedia.Heic);
        Assert.Null(new SkiaPerceptualHasher(Converter()).Compute(file));

        // The other format has its own extension.
        Assert.NotNull(Converter().TryConvert(File.OpenRead(SampleMedia.Avif), upright: true, maxLongestEdge: null, Token));
    }

    [Fact]
    public async Task AddMedia_WithoutAPlatformCodec_ReportsBothFormatsAsUnavailable()
    {
        await using var services = CreateServices();
        var capabilities = services.GetRequiredService<ICapabilityService>();

        await services.GetServices<ICapabilityContributor>().OfType<ImageFormatCapabilityContributor>().Single().ContributeAsync(capabilities, Token);

        Assert.Equal(CapabilityReasons.NoImageCodec, capabilities.Get(KnownCapabilities.HeicImages).Reason?.Code);
        Assert.Equal(CapabilityReasons.NoImageCodec, capabilities.Get(KnownCapabilities.AvifImages).Reason?.Code);
    }

    private static MediaContent Content(string path)
        => new(Domain.Identity.Id<MediaItem>.New(), DateTimeOffset.UnixEpoch, _ => Task.FromResult<Stream>(File.OpenRead(path))) { LocalPath = path };

    private ImageConverter Converter() => new([new HeicImageDecoder(codec), new AvifImageDecoder(codec)]);
}

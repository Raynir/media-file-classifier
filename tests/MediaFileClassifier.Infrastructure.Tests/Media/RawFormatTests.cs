using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails;
using MediaFileClassifier.Testing.Files;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// Detection, metadata, thumbnails and decoding of RAW camera files (E03-S08-T05).
/// </summary>
public sealed class RawFormatTests : IDisposable
{
    private static readonly byte[] Large = RawSamples.Jpeg(1200, 800);

    private readonly TemporaryFolder folder = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => folder.Dispose();

    [Theory]
    [InlineData("photo.cr2", 6000, 4000, "Canon", 1200)]
    [InlineData("photo.CR3", 5472, 3648, "Canon", 1200)]
    [InlineData("photo.nef", 1200, 800, "NIKON CORPORATION", 1200)]
    [InlineData("photo.arw", 6000, 4000, "SONY", 1200)]
    [InlineData("photo.raf", 6240, 4160, "FUJIFILM", 1200)]
    [InlineData("photo.dng", 96, 64, "Test", 96)]
    public async Task Import_CameraFile_UsesThePreviewAndTheCamerasPictureSize(string name, int width, int height, string make, int decodedWidth)
    {
        var bytes = Sample(name);
        var path = Path.Combine(folder.Path, name);
        await File.WriteAllBytesAsync(path, bytes, Token);
        var content = ThumbnailTestSupport.Content(path);
        var detection = await FormatTestSupport.DetectFileAsync(path);

        var metadata = await detection.Handler!.MetadataExtractor.ExtractAsync(content, detection, Token);
        var thumbnails = await detection.Handler.ThumbnailGenerator.GenerateAsync(content, detection, metadata, Token);

        Assert.Equal("raw", detection.Handler.FormatId);
        Assert.Equal(MediaType.Image, detection.MediaType);
        Assert.Empty(detection.Warnings);
        Assert.Equal((width, height), (metadata.Width, metadata.Height));
        Assert.Equal(make, metadata.CameraMake);
        Assert.Empty(thumbnails.Warnings);
        Assert.True(thumbnails.HasImages);
        Assert.Equal(decodedWidth, DecodedSize(Convert(bytes, upright: true)).Width);
    }

    [Theory]
    [InlineData("photo.cr2")]
    [InlineData("photo.dng")]
    public async Task ExtractAsync_DateInTheExifOrMainDirectory_IsRead(string name)
    {
        var path = Path.Combine(folder.Path, name);
        await File.WriteAllBytesAsync(path, Sample(name), Token);
        var detection = await FormatTestSupport.DetectFileAsync(path);

        var metadata = await detection.Handler!.MetadataExtractor.ExtractAsync(ThumbnailTestSupport.Content(path), detection, Token);

        Assert.Equal(new DateTime(2024, 5, 6, 7, 8, 9), metadata.DateTaken);
        Assert.Equal(DateTakenSource.ExifDateTimeOriginal, metadata.DateTakenSource);
    }

    [Theory]
    [InlineData("nef")]
    [InlineData("arw")]
    [InlineData("raf")]
    [InlineData("cr3")]
    [InlineData("dng")]
    public async Task Decode_TurnedPicture_IsTurnedOnce(string kind)
    {
        // The preview keeps its pixels and gets the orientation in EXIF; a rendered DNG is turned itself.
        var bytes = kind switch
        {
            "nef" => RawSamples.Nef(Large, orientation: 6),
            "arw" => RawSamples.Arw(Large, orientation: 6),
            "raf" => RawSamples.Raf(Large, orientation: 6),
            "cr3" => RawSamples.Cr3(Large, RawSamples.Jpeg(600, 400), orientation: 6),
            _ => RawSamples.Dng(96, 64, orientation: 6),
        };

        Assert.Equal(SKEncodedOrigin.TopLeft, Origin(Convert(bytes, upright: false)));
        var stored = DecodedSize(Convert(bytes, upright: false));
        var upright = Convert(bytes, upright: true);
        Assert.Equal(kind == "dng" ? SKEncodedOrigin.TopLeft : SKEncodedOrigin.RightTop, Origin(upright));
        Assert.Equal(kind == "dng" ? (stored.Height, stored.Width) : (stored.Width, stored.Height), DecodedSize(upright));
        if (kind == "dng")
        {
            // The stored picture is darkest on the left, which a clockwise quarter turn moves to the top.
            using var turned = SKBitmap.Decode(upright);
            Assert.True(turned.GetPixel(turned.Width / 2, 4).Green + 30 < turned.GetPixel(turned.Width / 2, turned.Height - 5).Green);
        }

        var path = Path.Combine(folder.Path, "turned." + kind);
        await File.WriteAllBytesAsync(path, bytes, Token);
        var detection = await FormatTestSupport.DetectFileAsync(path);
        var metadata = await detection.Handler!.MetadataExtractor.ExtractAsync(ThumbnailTestSupport.Content(path), detection, Token);
        var thumbnails = await detection.Handler.ThumbnailGenerator.GenerateAsync(ThumbnailTestSupport.Content(path), detection, metadata, Token);
        using var thumbnail = SKBitmap.Decode(thumbnails.Images[ThumbnailSize.Large]);

        Assert.Equal(ImageOrientation.Rotate90, metadata.Orientation);
        Assert.True(thumbnail.Height > thumbnail.Width);
    }

    [Fact]
    public void Decode_Cr3WithoutTheFullPicture_UsesTheSmallerOne()
        => Assert.Equal((600, 400), DecodedSize(Convert(RawSamples.Cr3(null, RawSamples.Jpeg(600, 400)), upright: true)));

    [Fact]
    public void Decode_PreviewOfTheSmallestSize_IsUsed()
        => Assert.Equal((512, 340), DecodedSize(Convert(RawSamples.Dng(96, 64, RawSamples.Jpeg(512, 340)), upright: true)));

    [Theory]
    [InlineData(4)]
    [InlineData(51177)]
    [InlineData(52527)]
    public void Decode_DngWithALargerMask_UsesThePreview(int maskPhotometric)
        => Assert.Equal((600, 400), DecodedSize(Convert(RawSamples.DngWithMask(RawSamples.Jpeg(600, 400), RawSamples.Jpeg(900, 600), (ushort)maskPhotometric), upright: true)));

    [Theory]
    [InlineData(262, 34892)]
    [InlineData(259, 34713)]
    public void TryRead_NefWithoutAColorFilterArray_IsRaw(int tag, int value)
    {
        // Small RAW files of some Nikon cameras aren't mosaic data.
        using var content = new MemoryStream(RawSamples.Nef(Large, sensorTag: (ushort)tag, sensorValue: (ushort)value));

        Assert.Equal((1200, 800), RawFile.TryRead(content) is { } raw ? (raw.Width, raw.Height) : default);
    }

    [Fact]
    public void Decode_PreviewTooSmall_CantBeDecoded()
        => Assert.Throws<InvalidDataException>(() => Convert(RawSamples.Arw(RawSamples.Jpeg(511, 340)), upright: true));

    [Fact]
    public void Decode_DngOverTheLimit_IsRefusedBeforeItIsRendered()
        => Assert.Contains("too large", Assert.Throws<InvalidDataException>(() => Convert(RawSamples.Dng(96, 64, claimedWidth: 2_000_000), upright: true)).Message, StringComparison.Ordinal);

    [Fact]
    public void Decode_DngWhoseSensorDataIsOutsideTheFile_CantBeDecoded()
    {
        var bytes = RawSamples.Dng(96, 64);

        // The entry of the sensor data's offset: tag 273, type LONG, one value.
        var entry = bytes.AsSpan().LastIndexOf((ReadOnlySpan<byte>)[0x11, 0x01, 0x04, 0x00, 0x01, 0x00, 0x00, 0x00]);
        bytes.AsSpan(entry + 8, 4).Fill(0xFF);

        Assert.Throws<InvalidDataException>(() => Convert(bytes, upright: true));
    }

    [Fact]
    public async Task Convert_PlainTiffNamedLikeRaw_IsDecodedAsTiff()
    {
        using var picture = TiffSamples.Pattern(640, 360);
        var path = Path.Combine(folder.Path, "scan.dng");
        await File.WriteAllBytesAsync(path, TiffSamples.Tiff(picture), Token);

        var detection = await FormatTestSupport.DetectFileAsync(path);
        var metadata = await detection.Handler!.MetadataExtractor.ExtractAsync(ThumbnailTestSupport.Content(path), detection, Token);

        Assert.Equal((640, 360), (metadata.Width, metadata.Height));
        Assert.Equal((640, 360), DecodedSize(Convert(await File.ReadAllBytesAsync(path, Token), upright: true)));
    }

    [Fact]
    public async Task DetectAsync_Cr3WithAnotherExtension_IsNotAVideo()
    {
        var detection = await FormatTestSupport.DetectBytesAsync(Sample("photo.cr3"), "clip.mp4");

        Assert.Equal("raw", detection.Handler?.FormatId);
        Assert.Equal(MediaType.Image, detection.MediaType);
        Assert.Equal(MediaFormatIssues.ExtensionMismatch, Assert.Single(detection.Warnings).Code);
    }

    [Theory]
    [InlineData("photo.cr2")]
    [InlineData("photo.cr3")]
    [InlineData("photo.nef")]
    [InlineData("photo.arw")]
    [InlineData("photo.raf")]
    public void Decode_DamagedFile_GivesAPictureOrInvalidData(string name)
    {
        // DNG is left out: a damaged one may reach SkiaSharp's native renderer, which was fuzzed outside the tests.
        var original = Sample(name);
        var random = new Random(673);
        for (var i = 0; i < 400; i++)
        {
            var bytes = original.ToArray();
            for (var change = random.Next(1, 6); change > 0; change--)
            {
                // The structure is at the start and the end, around the picture.
                var position = random.Next(1200);
                bytes[random.Next(2) == 0 ? position : bytes.Length - 1 - position] = random.Next(3) == 0 ? (byte)0xFF : (byte)random.Next(256);
            }

            if (random.Next(5) == 0)
            {
                bytes = bytes[..random.Next(bytes.Length)];
            }

            using var content = new MemoryStream(bytes);
            var raw = RawFile.TryRead(content);
            if (raw is null or { IsDng: true })
            {
                continue;
            }

            try
            {
                Assert.NotEmpty(new RawImageDecoder().Decode(content, upright: true, Token));
            }
            catch (InvalidDataException)
            {
                // What the decoder promises for damaged files.
            }
        }
    }

    [Fact]
    public void TryRead_DirectoriesThatPointAtEachOther_End()
    {
        // The next-directory field of the last directory points at the first one.
        var bytes = RawSamples.Nef(Large);
        var first = BitConverter.ToUInt32(bytes, 4);
        BitConverter.GetBytes(first).CopyTo(bytes, bytes.Length - 4);

        Assert.NotNull(RawFile.TryRead(new MemoryStream(bytes))?.Preview);
    }

    private static byte[] Sample(string name) => Path.GetExtension(name).ToUpperInvariant() switch
    {
        ".CR2" => RawSamples.Cr2(Large),
        ".CR3" => RawSamples.Cr3(Large, RawSamples.Jpeg(600, 400)),
        ".NEF" => RawSamples.Nef(Large),
        ".ARW" => RawSamples.Arw(Large),
        ".RAF" => RawSamples.Raf(Large),
        _ => RawSamples.Dng(96, 64),
    };

    private static byte[] Convert(byte[] bytes, bool upright)
        => TestImages.Converter.TryConvert(new MemoryStream(bytes), upright, maxLongestEdge: null, Token) ?? throw new InvalidOperationException("The picture wasn't converted.");

    private static (int Width, int Height) DecodedSize(byte[] file)
    {
        var info = SKBitmap.DecodeBounds(file);
        return (info.Width, info.Height);
    }

    private static SKEncodedOrigin Origin(byte[] file)
    {
        using var data = SKData.CreateCopy(file);
        using var codec = SKCodec.Create(data);
        return codec.EncodedOrigin;
    }
}

using System.Buffers.Binary;
using BitMiracle.LibTiff.Classic;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.AI.Imaging;
using MediaFileClassifier.Infrastructure.Hashing;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Images;

/// <summary>
/// Tests for <see cref="TiffImageDecoder"/> through <see cref="ImageConverter"/> (E03-S08-T04).
/// </summary>
public sealed class TiffImageDecoderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("wl", Compression.NONE, 8, null)]
    [InlineData("wb", Compression.LZW, 8, null)]
    [InlineData("wl", Compression.ADOBE_DEFLATE, 8, null)]
    [InlineData("wl", Compression.PACKBITS, 8, null)]
    [InlineData("wl8", Compression.LZW, 8, null)]
    [InlineData("wl", Compression.LZW, 16, null)]
    [InlineData("wb", Compression.LZW, 16, null)]
    [InlineData("wl", Compression.LZW, 8, 16)]
    [InlineData("wb", Compression.ADOBE_DEFLATE, 16, 32)]
    public void TryConvert_Variants_KeepEveryPixel(string mode, Compression compression, int bits, int? tileSize)
    {
        using var picture = TiffSamples.Pattern(45, 30);
        var tiff = TiffSamples.Tiff(picture, new TiffOptions { Mode = mode, Compression = compression, Bits = bits, TileSize = tileSize });

        using var decoded = Convert(tiff);

        AssertSame(picture, decoded);
    }

    [Fact]
    public void TryConvert_NoRowsPerStrip_IsOneStrip()
    {
        using var picture = TiffSamples.Pattern(45, 30);
        var tiff = TiffSamples.Tiff(picture, new TiffOptions { RowsPerStrip = 30 });

        RemoveTag(tiff, TiffTag.ROWSPERSTRIP);

        using var decoded = Convert(tiff);

        AssertSame(picture, decoded);
    }

    [Fact]
    public void TryConvert_SeveralPages_ReadsTheFirst()
    {
        using var first = TiffSamples.Pattern(20, 10);
        using var second = TiffSamples.Pattern(64, 48);

        using var decoded = Convert(TiffSamples.Tiff([first, second, second]));

        AssertSame(first, decoded);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void TryConvert_EveryOrientation_IsAppliedOnlyWhenAsked(int orientation)
    {
        using var picture = TiffSamples.Pattern(23, 11);
        var tiff = TiffSamples.Tiff(picture, new TiffOptions { Orientation = orientation });

        using var stored = Convert(tiff, upright: false);
        using var upright = Convert(tiff, upright: true);

        AssertSame(picture, stored);
        using var expected = OrientationTransform.Apply(picture.Copy(), (ImageOrientation)orientation);
        AssertSame(expected, upright);
    }

    [Fact]
    public void TryConvert_Transparency_IsKept()
    {
        using var picture = TiffSamples.Pattern(12, 9, alpha: 128);

        using var decoded = Convert(TiffSamples.Tiff(picture, new TiffOptions { WithAlpha = true }));

        var (expected, actual) = (picture.GetPixel(6, 4), decoded.GetPixel(6, 4));
        Assert.Equal(128, actual.Alpha);
        Assert.InRange(actual.Red - expected.Red, -2, 2);
        Assert.InRange(actual.Green - expected.Green, -2, 2);
    }

    [Fact]
    public void TryConvert_ColorProfile_IsConvertedToSrgb()
    {
        using var picture = new SKBitmap(new SKImageInfo(8, 8, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        picture.Erase(new SKColor(100, 200, 100));
        using var wide = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.AdobeRgb);
        using var tagged = new SKBitmap(new SKImageInfo(8, 8, SKColorType.Rgba8888, SKAlphaType.Opaque, wide));
        using var jpeg = tagged.Encode(SKEncodedImageFormat.Jpeg, 90);
        var icc = ReadProfile(jpeg.ToArray());

        using var decoded = Convert(TiffSamples.Tiff(picture, new TiffOptions { IccProfile = icc }));

        // Adobe RGB's green lies outside sRGB, so the same numbers mean less red there.
        Assert.True(decoded.GetPixel(4, 4).Red < 90, $"The profile was ignored: {decoded.GetPixel(4, 4)}.");
    }

    [Fact]
    public void TryConvert_BrokenColorProfile_IsReadAsSrgb()
    {
        using var picture = TiffSamples.Pattern(16, 16);

        using var decoded = Convert(TiffSamples.Tiff(picture, new TiffOptions { IccProfile = new byte[200] }));

        AssertSame(picture, decoded);
    }

    [Theory]
    [InlineData(ExtraSample.ASSOCALPHA)]
    [InlineData(ExtraSample.UNASSALPHA)]
    public void TryConvert_GrayWithTransparency_KeepsTheGray(ExtraSample kind)
    {
        using var stream = new MemoryStream();
        using (var tiff = Tiff.ClientOpen("test", "w", stream, new TiffStream()))
        {
            tiff.SetField(TiffTag.IMAGEWIDTH, 8);
            tiff.SetField(TiffTag.IMAGELENGTH, 8);
            tiff.SetField(TiffTag.SAMPLESPERPIXEL, 2);
            tiff.SetField(TiffTag.BITSPERSAMPLE, 8);
            tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISBLACK);
            tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
            tiff.SetField(TiffTag.EXTRASAMPLES, 1, new[] { (short)kind });
            tiff.SetField(TiffTag.ROWSPERSTRIP, 8);
            var samples = Enumerable.Range(0, 128).Select(i => (byte)(i % 2 == 0 ? 120 : 255)).ToArray();
            tiff.WriteEncodedStrip(0, samples, samples.Length);
        }

        using var decoded = Convert(stream.ToArray());

        Assert.Equal(new SKColor(120, 120, 120), decoded.GetPixel(4, 4));
    }

    [Fact]
    public void TryConvert_MaxLongestEdge_ScalesDown()
    {
        using var picture = TiffSamples.Pattern(400, 200);
        using var stream = new MemoryStream(TiffSamples.Tiff(picture));

        using var decoded = SKBitmap.Decode(TestImages.Converter.TryConvert(stream, upright: true, maxLongestEdge: 100, Token));

        Assert.Equal((100, 50), (decoded.Width, decoded.Height));
    }

    [Theory]
    [InlineData("jpeg-exif.jpg")]
    [InlineData("png-alpha.png")]
    [InlineData("webp.webp")]
    [InlineData("gif-static.gif")]
    [InlineData("zero-byte.png")]
    public void TryConvert_FormatsSkiaReads_AreLeftAlone(string sample)
    {
        using var stream = File.OpenRead(Path.Combine(MediaFileClassifier.Testing.Media.SampleMedia.Directory, sample));

        Assert.Null(TestImages.Converter.TryConvert(stream, upright: true, maxLongestEdge: null, Token));
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public void TryConvert_ClaimsTooManyPixels_IsRefusedWithoutDecoding()
    {
        using var picture = TiffSamples.Pattern(16, 16);
        var tiff = TiffSamples.Tiff(picture);
        SetTag(tiff, TiffTag.IMAGEWIDTH, 20_001);
        SetTag(tiff, TiffTag.IMAGELENGTH, 10_000);

        var exception = Assert.Throws<InvalidDataException>(() => Convert(tiff));

        Assert.Contains("too large", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TryConvert_EntryLargerThanTheFile_IsRefused()
    {
        using var picture = TiffSamples.Pattern(16, 16);
        var tiff = TiffSamples.Tiff(picture);
        var entry = FindTag(tiff, TiffTag.STRIPOFFSETS);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(entry + 4), 500_000_000);

        Assert.Throws<InvalidDataException>(() => Convert(tiff));
    }

    [Fact]
    public void TryConvert_DamagedFiles_OnlyThrowInvalidData()
    {
        using var picture = TiffSamples.Pattern(45, 30);
        byte[][] samples = [TiffSamples.Tiff(picture), TiffSamples.Tiff(picture, new TiffOptions { TileSize = 16 }), TiffSamples.Tiff(picture, new TiffOptions { Mode = "wb8", Bits = 16 })];
        var random = new Random(191);
        for (var run = 0; run < 600; run++)
        {
            var damaged = samples[run % samples.Length].ToArray();
            for (var i = random.Next(1, 10); i > 0; i--)
            {
                damaged[random.Next(4, damaged.Length)] = (byte)random.Next(256);
            }

            if (run % 5 == 0)
            {
                Array.Resize(ref damaged, random.Next(8, damaged.Length));
            }

            try
            {
                Convert(damaged).Dispose();
            }
            catch (InvalidDataException)
            {
                // The only exception callers expect.
            }
        }
    }

    [Fact]
    public void Compute_TiffAndPngOfTheSamePicture_HaveTheSamePerceptualHash()
    {
        using var picture = TiffSamples.Pattern(300, 200);
        using var png = picture.Encode(SKEncodedImageFormat.Png, 100);
        var hasher = new SkiaPerceptualHasher(TestImages.Converter);

        var expected = hasher.Compute(new MemoryStream(png.ToArray()));

        Assert.NotNull(expected);
        Assert.Equal(expected, hasher.Compute(new MemoryStream(TiffSamples.Tiff(picture))));
        Assert.Equal(expected, hasher.Compute(new NonSeekableStream(new MemoryStream(TiffSamples.Tiff(picture)))));

        // A picture stored on its side hashes like the upright one, as a JPEG does.
        using var upright = OrientationTransform.Apply(picture.Copy(), ImageOrientation.Rotate90);
        using var uprightPng = upright.Encode(SKEncodedImageFormat.Png, 100);
        Assert.Equal(hasher.Compute(new MemoryStream(uprightPng.ToArray())), hasher.Compute(new MemoryStream(TiffSamples.Tiff(picture, new TiffOptions { Orientation = 6 }))));
        Assert.Null(hasher.Compute(new MemoryStream("II*\0garbage"u8.ToArray())));
    }

    [Fact]
    public void Decode_RotatedTiffForAnalysis_IsUpright()
    {
        using var picture = TiffSamples.Pattern(40, 24);

        var decoded = new SkiaAnalysisImageDecoder(TestImages.Converter).Decode(TiffSamples.Tiff(picture, new TiffOptions { Orientation = 6 }), 0, 0);

        Assert.Equal((24, 40), (decoded.Width, decoded.Height));

        // Turned by 90° clockwise, the stored lower left corner comes to the upper left.
        var corner = picture.GetPixel(0, 23);
        Assert.Equal([corner.Red, corner.Green, corner.Blue, 255], decoded.Pixels.Span[..4].ToArray());
    }

    private static SKBitmap Convert(byte[] tiff, bool upright = true)
    {
        using var stream = new MemoryStream(tiff);
        var converted = TestImages.Converter.TryConvert(stream, upright, maxLongestEdge: null, Token);
        Assert.NotNull(converted);
        using var data = SKData.CreateCopy(converted);
        using var codec = SKCodec.Create(data);
        Assert.NotNull(codec);
        var bitmap = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Assert.Equal(SKCodecResult.Success, codec.GetPixels(bitmap.Info, bitmap.GetPixels()));
        return bitmap;
    }

    // SkiaSharp stores a picture's color space as an ICC profile in the JPEGs it writes, after this marker and two bytes.
    private static byte[] ReadProfile(byte[] jpeg)
    {
        var marker = jpeg.AsSpan().IndexOf("ICC_PROFILE\0"u8);
        Assert.True(marker > 0);
        var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(marker - 2));
        return jpeg.AsSpan(marker + 14, length - 16).ToArray();
    }

    private static void AssertSame(SKBitmap expected, SKBitmap actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        Assert.Equal(expected.Pixels, actual.Pixels);
    }

    private static void SetTag(byte[] tiff, TiffTag tag, int value)
    {
        var entry = FindTag(tiff, tag);
        BinaryPrimitives.WriteInt16LittleEndian(tiff.AsSpan(entry + 2), (short)TiffType.LONG);
        BinaryPrimitives.WriteInt32LittleEndian(tiff.AsSpan(entry + 8), value);
    }

    private static void RemoveTag(byte[] tiff, TiffTag tag)
    {
        var entry = FindTag(tiff, tag);
        var directory = BinaryPrimitives.ReadInt32LittleEndian(tiff.AsSpan(4));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(directory));

        // The entries after it and the offset of the next directory move up by one entry.
        tiff.AsSpan((entry + 12)..(directory + 2 + (count * 12) + 4)).CopyTo(tiff.AsSpan(entry));
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(directory), (ushort)(count - 1));
    }

    private static int FindTag(byte[] tiff, TiffTag tag)
    {
        var directory = BinaryPrimitives.ReadInt32LittleEndian(tiff.AsSpan(4));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(directory));
        return Enumerable.Range(0, count).Select(i => directory + 2 + (i * 12)).First(entry => BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(entry)) == (int)tag);
    }
}

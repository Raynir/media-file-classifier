using BitMiracle.LibTiff.Classic;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// Writes small TIFF and BMP files for the tests, so none has to be committed.
/// </summary>
internal static class TiffSamples
{
    /// <summary>
    /// Creates a picture whose pixels all differ from their neighbours, so a mirrored, turned or shifted result shows.
    /// </summary>
    public static SKBitmap Pattern(int width, int height, byte alpha = 255)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul, SKColorSpace.CreateSrgb()));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, new SKColor((byte)(x * 255 / width), (byte)(y * 255 / height), (byte)((x + y) % 2 * 90), alpha));
            }
        }

        return bitmap;
    }

    /// <summary>
    /// Writes a TIFF with one page per picture.
    /// </summary>
    public static byte[] Tiff(IReadOnlyList<SKBitmap> pages, TiffOptions? options = null)
    {
        options ??= new TiffOptions();
        using var stream = new MemoryStream();
        using (var tiff = BitMiracle.LibTiff.Classic.Tiff.ClientOpen("test", options.Mode, stream, new TiffStream()))
        {
            for (var i = 0; i < pages.Count; i++)
            {
                WritePage(tiff, pages[i], options);
                if (pages.Count > 1)
                {
                    tiff.SetField(TiffTag.SUBFILETYPE, FileType.PAGE);
                    tiff.SetField(TiffTag.PAGENUMBER, (short)i, (short)pages.Count);
                }

                Assert.True(tiff.WriteDirectory());
            }

            // The stream is closed with the file, but keeps its content.
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Writes a TIFF with one page.
    /// </summary>
    public static byte[] Tiff(SKBitmap page, TiffOptions? options = null) => Tiff([page], options);

    /// <summary>
    /// Writes a plain 24-bit BMP, the kind Windows Paint saves.
    /// </summary>
    public static byte[] Bmp(SKBitmap picture, bool topDown = false)
    {
        var stride = ((picture.Width * 3) + 3) / 4 * 4;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("BM"u8);
        writer.Write(54 + (stride * picture.Height));
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(picture.Width);
        writer.Write(topDown ? -picture.Height : picture.Height);
        writer.Write((short)1);
        writer.Write((short)24);
        writer.Write(new byte[24]);
        for (var row = 0; row < picture.Height; row++)
        {
            for (var x = 0; x < picture.Width; x++)
            {
                var color = picture.GetPixel(x, topDown ? row : picture.Height - 1 - row);
                writer.Write([color.Blue, color.Green, color.Red]);
            }

            writer.Write(new byte[stride - (picture.Width * 3)]);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static void WritePage(Tiff tiff, SKBitmap page, TiffOptions options)
    {
        var samples = options.WithAlpha ? 4 : 3;
        tiff.SetField(TiffTag.IMAGEWIDTH, page.Width);
        tiff.SetField(TiffTag.IMAGELENGTH, page.Height);
        tiff.SetField(TiffTag.SAMPLESPERPIXEL, samples);
        tiff.SetField(TiffTag.BITSPERSAMPLE, options.Bits);
        tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
        tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
        tiff.SetField(TiffTag.COMPRESSION, options.Compression);
        tiff.SetField(TiffTag.ORIENTATION, (Orientation)options.Orientation);
        tiff.SetField(TiffTag.MAKE, "Test camera");
        if (options.WithAlpha)
        {
            tiff.SetField(TiffTag.EXTRASAMPLES, 1, new[] { (short)ExtraSample.UNASSALPHA });
        }

        if (options.IccProfile is { } profile)
        {
            tiff.SetField(TiffTag.ICCPROFILE, profile.Length, profile);
        }

        if (options.TileSize is { } tile)
        {
            tiff.SetField(TiffTag.TILEWIDTH, tile);
            tiff.SetField(TiffTag.TILELENGTH, tile);
            for (var top = 0; top < page.Height; top += tile)
            {
                for (var left = 0; left < page.Width; left += tile)
                {
                    var data = Samples(page, left, top, tile, tile, samples, options.Bits);
                    Assert.True(tiff.WriteEncodedTile(tiff.ComputeTile(left, top, 0, 0), data, data.Length) > 0);
                }
            }

            return;
        }

        tiff.SetField(TiffTag.ROWSPERSTRIP, options.RowsPerStrip);
        for (var top = 0; top < page.Height; top += options.RowsPerStrip)
        {
            var data = Samples(page, 0, top, page.Width, Math.Min(options.RowsPerStrip, page.Height - top), samples, options.Bits);
            Assert.True(tiff.WriteEncodedStrip(top / options.RowsPerStrip, data, data.Length) > 0);
        }
    }

    private static byte[] Samples(SKBitmap page, int left, int top, int columns, int rows, int samples, int bits)
    {
        var bytes = bits / 8;
        var data = new byte[columns * rows * samples * bytes];
        for (var y = 0; y < Math.Min(rows, page.Height - top); y++)
        {
            for (var x = 0; x < Math.Min(columns, page.Width - left); x++)
            {
                var color = page.GetPixel(left + x, top + y);
                ReadOnlySpan<byte> values = [color.Red, color.Green, color.Blue, color.Alpha];
                for (var sample = 0; sample < samples; sample++)
                {
                    // The same byte twice is the same brightness in 16 bits, in either byte order.
                    data.AsSpan(((((y * columns) + x) * samples) + sample) * bytes, bytes).Fill(values[sample]);
                }
            }
        }

        return data;
    }
}

/// <summary>
/// How <see cref="TiffSamples"/> writes a TIFF.
/// </summary>
internal sealed record TiffOptions
{
    /// <summary>Gets the LibTiff mode: w, with l or b for the byte order and 8 for BigTIFF.</summary>
    public string Mode { get; init; } = "wl";

    public Compression Compression { get; init; } = Compression.LZW;

    public int Bits { get; init; } = 8;

    public int Orientation { get; init; } = 1;

    public int RowsPerStrip { get; init; } = 7;

    public int? TileSize { get; init; }

    public bool WithAlpha { get; init; }

    public byte[]? IccProfile { get; init; }
}

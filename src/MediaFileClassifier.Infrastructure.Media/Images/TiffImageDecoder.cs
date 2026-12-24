using BitMiracle.LibTiff.Classic;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Decodes the first page of a TIFF with LibTiff.NET (E03-S08-T04), which is managed code, so a damaged file ends in an
/// exception and never takes the process down. The sizes a file claims are checked before memory is reserved for them.
/// </summary>
public sealed class TiffImageDecoder : IImageFormatDecoder
{
    /// <summary>
    /// The most pixels a page may have. The converted picture takes 4 bytes per pixel, and decoding that again as much.
    /// </summary>
    public const long MaxPixels = 200_000_000;

    // Converting a picture of the largest size takes up to 2.9 GB, so those above this size are converted one at a time.
    private const long LargePixels = 50_000_000;

    // Samples of up to 16 bits in up to 4 channels, for a picture of the largest size stored in one piece.
    private const long MaxBlockBytes = MaxPixels * 8;

    // How much larger than the picture the tiles may be together: small pictures are often padded to a whole tile.
    private const long MaxTilePixels = 4096 * 4096;

    private static readonly SemaphoreSlim LargePictures = new(1, 1);

    static TiffImageDecoder() => Tiff.SetErrorHandler(new SilentErrorHandler());

    /// <inheritdoc/>
    public CapabilityDefinition Capability => KnownCapabilities.TiffImages;

    /// <inheritdoc/>
    public CapabilityReason? UnavailableReason => null;

    /// <summary>
    /// Checks for the TIFF signature: the byte order, then 42, or 43 for BigTIFF.
    /// </summary>
    /// <param name="header">The first bytes of the file.</param>
    /// <returns><see langword="true"/> when the content is a TIFF.</returns>
    public static bool IsTiff(ReadOnlySpan<byte> header)
        => header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8) || header.StartsWith("II+\0"u8) || header.StartsWith("MM\0+"u8);

    /// <inheritdoc/>
    public bool Matches(ReadOnlySpan<byte> header) => IsTiff(header);

    /// <inheritdoc/>
    public byte[] Decode(Stream content, bool upright, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            TiffDirectoryCheck.ThrowIfInvalid(content);
            content.Position = 0;
            using var tiff = Tiff.ClientOpen("image", "r", content, new KeepOpenStream())
                ?? throw new InvalidDataException("The TIFF can't be read.");
            return Decode(tiff, upright, cancellationToken);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or InvalidDataException or IOException or OutOfMemoryException))
        {
            // LibTiff.NET reports damage with whatever exception it runs into, e.g. an index out of range.
            throw new InvalidDataException("The TIFF is damaged or uses an unsupported variant.", ex);
        }
    }

    private static byte[] Decode(Tiff tiff, bool upright, CancellationToken cancellationToken)
    {
        var width = tiff.GetField(TiffTag.IMAGEWIDTH)?[0].ToInt() ?? 0;
        var height = tiff.GetField(TiffTag.IMAGELENGTH)?[0].ToInt() ?? 0;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("The TIFF has no picture size.");
        }

        if ((long)width * height > MaxPixels)
        {
            throw new InvalidDataException($"The TIFF is too large: {width} x {height} pixels.");
        }

        if (!tiff.RGBAImageOK(out var problem))
        {
            throw new InvalidDataException($"This kind of TIFF isn't supported: {problem}");
        }

        if ((long)width * height <= LargePixels)
        {
            return ReadPicture(tiff, width, height, upright, cancellationToken);
        }

        LargePictures.Wait(cancellationToken);
        try
        {
            return ReadPicture(tiff, width, height, upright, cancellationToken);
        }
        finally
        {
            LargePictures.Release();
        }
    }

    private static byte[] ReadPicture(Tiff tiff, int width, int height, bool upright, CancellationToken cancellationToken)
    {
        var orientation = (ImageOrientation)(tiff.GetField(TiffTag.ORIENTATION)?[0].ToInt() ?? 1);

        // LibTiff mirrors some orientations itself, but never rotates. Reading as if upright gives the pixels as stored.
        tiff.SetField(TiffTag.ORIENTATION, Orientation.TOPLEFT);
        if (tiff.GetField(TiffTag.PHOTOMETRIC)?[0].ToInt() is (int)Photometric.MINISBLACK or (int)Photometric.MINISWHITE
            && HasAlpha(tiff))
        {
            // LibTiff.NET returns black for gray pictures with transparency, so theirs is ignored.
            tiff.SetField(TiffTag.EXTRASAMPLES, 1, new[] { (short)ExtraSample.UNSPECIFIED });
        }

        var image = new BmpImage(width, height, HasAlpha(tiff));
        using var profile = ReadColorSpace(tiff);
        using var srgb = SKColorSpace.CreateSrgb();
        if (tiff.IsTiled())
        {
            ReadTiles(tiff, image, width, height, profile ?? srgb, cancellationToken);
        }
        else
        {
            ReadStrips(tiff, image, width, height, profile ?? srgb, cancellationToken);
        }

        return image.ToFile(upright ? orientation : ImageOrientation.Normal);
    }

    private static void ReadStrips(Tiff tiff, BmpImage image, int width, int height, SKColorSpace colors, CancellationToken cancellationToken)
    {
        var rowsPerStrip = tiff.GetFieldDefaulted(TiffTag.ROWSPERSTRIP)?[0].ToInt() ?? height;
        if (rowsPerStrip <= 0 || rowsPerStrip > height)
        {
            // Left out, it means one strip with the whole picture, but LibTiff.NET then reads no rows at all (it gets -1).
            rowsPerStrip = height;
            tiff.SetField(TiffTag.ROWSPERSTRIP, height);
        }

        ThrowIfTooLarge(tiff.StripSize());
        var raster = new int[checked(width * rowsPerStrip)];
        for (var row = 0; row < height; row += rowsPerStrip)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = Math.Min(rowsPerStrip, height - row);

            // A strip that can't be read stays blank, like the missing end of a truncated JPEG, unless it is the first.
            if (tiff.ReadRGBAStrip(row, raster))
            {
                image.WriteBlock(raster, 0, width, 0, row, width, rows, colors);
            }
            else if (row == 0)
            {
                throw new InvalidDataException("The TIFF's pixels can't be read.");
            }
        }
    }

    private static void ReadTiles(Tiff tiff, BmpImage image, int width, int height, SKColorSpace colors, CancellationToken cancellationToken)
    {
        var tileWidth = tiff.GetField(TiffTag.TILEWIDTH)?[0].ToInt() ?? 0;
        var tileHeight = tiff.GetField(TiffTag.TILELENGTH)?[0].ToInt() ?? 0;
        if (tileWidth <= 0 || tileHeight <= 0 || (long)tileWidth * tileHeight > Math.Max(MaxTilePixels, (long)width * height * 2))
        {
            throw new InvalidDataException($"The TIFF's tiles have an invalid size: {tileWidth} x {tileHeight}.");
        }

        ThrowIfTooLarge(tiff.TileSize());
        var raster = new int[tileWidth * tileHeight];
        for (var row = 0; row < height; row += tileHeight)
        {
            for (var column = 0; column < width; column += tileWidth)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (tiff.ReadRGBATile(column, row, raster))
                {
                    // A tile's rows run from bottom to top, so those past the picture's lower edge come first.
                    var rows = Math.Min(tileHeight, height - row);
                    var skipped = (tileHeight - rows) * tileWidth;
                    image.WriteBlock(raster, skipped, tileWidth, column, row, Math.Min(tileWidth, width - column), rows, colors);
                }
                else if (row == 0 && column == 0)
                {
                    throw new InvalidDataException("The TIFF's pixels can't be read.");
                }
            }
        }
    }

    private static void ThrowIfTooLarge(long blockBytes)
    {
        if (blockBytes is <= 0 or > MaxBlockBytes)
        {
            throw new InvalidDataException("The TIFF's blocks have an invalid size.");
        }
    }

    private static bool HasAlpha(Tiff tiff)
        => tiff.GetField(TiffTag.EXTRASAMPLES) is { Length: > 1 } extra
            && extra[0].ToInt() > 0
            && extra[1].ToShortArray() is { Length: > 0 } kinds
            && (ExtraSample)kinds[0] is ExtraSample.ASSOCALPHA or ExtraSample.UNASSALPHA;

    // Only RGB profiles describe the pixels LibTiff returns: it has already turned gray, CMYK and Lab into plain RGB.
    private static SKColorSpace? ReadColorSpace(Tiff tiff)
        => tiff.GetField(TiffTag.PHOTOMETRIC)?[0].ToInt() is (int)Photometric.RGB or (int)Photometric.YCBCR or (int)Photometric.PALETTE
            && tiff.GetField(TiffTag.ICCPROFILE) is { Length: > 1 } profile
            && profile[1].GetBytes() is { Length: > 0 } bytes
                ? ParseProfile(bytes)
                : null;

    private static SKColorSpace? ParseProfile(byte[] profile)
    {
        try
        {
            return SKColorSpace.CreateIcc(profile);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // A broken profile must not cost the picture: it is read as sRGB.
            return null;
        }
    }

    // The caller owns the stream; by default LibTiff closes it with the file.
    private sealed class KeepOpenStream : TiffStream
    {
        // A damaged offset must not look like a disk problem, which is what a failed seek of the stream would report.
        public override long Seek(object clientData, long offset, SeekOrigin origin)
            => origin == SeekOrigin.Begin && offset < 0
                ? throw new InvalidDataException("The TIFF points outside the file.")
                : base.Seek(clientData, offset, origin);

        public override void Close(object clientData)
        {
        }
    }

    // LibTiff.NET writes problems to the console unless it is told otherwise. The exceptions say what matters.
    private sealed class SilentErrorHandler : TiffErrorHandler
    {
        public override void ErrorHandler(Tiff tif, string method, string format, params object[] args)
        {
        }

        public override void ErrorHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args)
        {
        }

        public override void WarningHandler(Tiff tif, string method, string format, params object[] args)
        {
        }

        public override void WarningHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args)
        {
        }
    }
}

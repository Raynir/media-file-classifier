using System.Buffers.Binary;
using System.Runtime.InteropServices;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// An uncompressed 32-bit sRGB BMP file built in memory, the format the decoders hand to SkiaSharp. Decoders write
/// blocks of rows straight into it, so a large picture is held only once.
/// </summary>
internal sealed class BmpImage
{
    // BITMAPV4HEADER, whose channel masks describe the transparency. The two bytes after it align the pixels.
    private const int InfoHeaderSize = 108;
    private const int PixelOffset = 124;
    private const int BitFields = 3;

    private readonly byte[] file;
    private readonly int width;
    private readonly int height;

    /// <summary>
    /// Initializes a new instance of the <see cref="BmpImage"/> class, with transparent black pixels.
    /// </summary>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="hasAlpha">Whether the picture can have transparent pixels.</param>
    public BmpImage(int width, int height, bool hasAlpha)
    {
        this.width = width;
        this.height = height;
        HasAlpha = hasAlpha;
        var pixelBytes = checked(width * height * 4);
        file = new byte[checked(PixelOffset + pixelBytes)];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        Write(2, file.Length);
        Write(10, PixelOffset);
        Write(14, InfoHeaderSize);
        Write(18, width);
        Write(22, height);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(28), 32);
        Write(30, BitFields);
        Write(34, pixelBytes);
        Write(54, 0x00FF0000);
        Write(58, 0x0000FF00);
        Write(62, 0x000000FF);
        Write(66, hasAlpha ? unchecked((int)0xFF000000) : 0);
    }

    /// <summary>
    /// Gets a value indicating whether the picture can have transparent pixels.
    /// </summary>
    public bool HasAlpha { get; }

    /// <summary>
    /// Writes a block of rows, converting its colors to sRGB. The rows of the block run from bottom to top, as in the file.
    /// </summary>
    /// <param name="rgba">Premultiplied RGBA pixels, bottom row first.</param>
    /// <param name="start">Where the block starts in <paramref name="rgba"/>.</param>
    /// <param name="sourceStride">Pixels between the starts of two rows in <paramref name="rgba"/>.</param>
    /// <param name="left">The block's first column.</param>
    /// <param name="top">The block's first row, counted from the top.</param>
    /// <param name="columns">The block's width.</param>
    /// <param name="rows">The block's height.</param>
    /// <param name="colorSpace">The colors of <paramref name="rgba"/>.</param>
    public void WriteBlock(int[] rgba, int start, int sourceStride, int left, int top, int columns, int rows, SKColorSpace colorSpace)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(left + columns, width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(top + rows, height);
        ArgumentOutOfRangeException.ThrowIfLessThan(rgba.Length, start + ((rows - 1) * sourceStride) + columns);
        var sourceInfo = new SKImageInfo(columns, rows, SKColorType.Rgba8888, HasAlpha ? SKAlphaType.Premul : SKAlphaType.Opaque, colorSpace);
        using var srgb = SKColorSpace.CreateSrgb();
        var targetInfo = new SKImageInfo(columns, rows, SKColorType.Bgra8888, HasAlpha ? SKAlphaType.Unpremul : SKAlphaType.Opaque, srgb);
        var offset = PixelOffset + ((((height - top - rows) * width) + left) * 4);
        var source = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        var target = GCHandle.Alloc(file, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(sourceInfo, source.AddrOfPinnedObject() + (start * 4), sourceStride * 4);
            if (!pixmap.ReadPixels(targetInfo, target.AddrOfPinnedObject() + offset, width * 4))
            {
                throw new InvalidDataException("The picture's colors can't be converted.");
            }
        }
        finally
        {
            source.Free();
            target.Free();
        }
    }

    /// <summary>
    /// Writes the whole picture.
    /// </summary>
    /// <param name="bgra">Opaque sRGB BGRA pixels, top row first.</param>
    public void WritePicture(ReadOnlySpan<byte> bgra)
    {
        var stride = width * 4;
        if (bgra.Length != (long)stride * height)
        {
            throw new InvalidDataException("The picture's pixels don't match its size.");
        }

        for (var row = 0; row < height; row++)
        {
            bgra.Slice(row * stride, stride).CopyTo(file.AsSpan(PixelOffset + ((height - 1 - row) * stride)));
        }
    }

    /// <summary>
    /// Gets the file.
    /// </summary>
    /// <param name="orientation">The orientation to apply, <see cref="ImageOrientation.Normal"/> to keep the pixels as they are.</param>
    /// <returns>The BMP file.</returns>
    public byte[] ToFile(ImageOrientation orientation)
    {
        if (orientation is ImageOrientation.Normal || !Enum.IsDefined(orientation))
        {
            return file;
        }

        var swapsAxes = orientation >= ImageOrientation.Transpose;
        var upright = new BmpImage(swapsAxes ? height : width, swapsAxes ? width : height, HasAlpha);
        var matrix = OrientationTransform.ToMatrix(orientation, width, height);
        var source = MemoryMarshal.Cast<byte, int>(file.AsSpan(PixelOffset));
        var target = MemoryMarshal.Cast<byte, int>(upright.file.AsSpan(PixelOffset));

        // The matrix maps pixel corners, so a mirrored axis is one pixel further than the pixel's own position.
        var offsetX = (int)matrix.TransX - (matrix.TransX > 0 ? 1 : 0);
        var offsetY = (int)matrix.TransY - (matrix.TransY > 0 ? 1 : 0);
        var (scaleX, skewX, skewY, scaleY) = ((int)matrix.ScaleX, (int)matrix.SkewX, (int)matrix.SkewY, (int)matrix.ScaleY);
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice((height - 1 - y) * width, width);
            for (var x = 0; x < width; x++)
            {
                var uprightX = (scaleX * x) + (skewX * y) + offsetX;
                var uprightY = (skewY * x) + (scaleY * y) + offsetY;
                target[((upright.height - 1 - uprightY) * upright.width) + uprightX] = row[x];
            }
        }

        return upright.file;
    }

    private void Write(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(offset), value);
}

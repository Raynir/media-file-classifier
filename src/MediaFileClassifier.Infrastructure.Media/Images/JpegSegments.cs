using System.Buffers.Binary;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Reads and changes the header segments of a JPEG that is embedded in another file.
/// </summary>
internal static class JpegSegments
{
    // Far more than any camera writes before the picture data.
    private const int MaxSegments = 512;

    /// <summary>
    /// Reads the size of a JPEG that SkiaSharp can decode: 8 bits per channel, gray or color, baseline or progressive.
    /// RAW files also store their sensor data as lossless JPEG, which this leaves out.
    /// </summary>
    /// <param name="content">The file that holds the JPEG.</param>
    /// <param name="offset">Where the JPEG starts.</param>
    /// <param name="length">How long it is.</param>
    /// <returns>The size, or <see langword="null"/> when there is no such JPEG.</returns>
    public static (int Width, int Height)? ReadSize(StreamWindow content, long offset, long length)
    {
        (int, int)? size = null;
        Walk(content, offset, length, (marker, data, dataLength) =>
        {
            // SOF0 to SOF2. The other frame types are lossless, hierarchical or arithmetic; DHT, JPG and DAC share their range.
            if (marker is < 0xC0 or > 0xCF or 0xC4 or 0xC8 or 0xCC)
            {
                return true;
            }

            Span<byte> frame = stackalloc byte[6];
            if (marker <= 0xC2 && dataLength >= frame.Length && content.TryRead(data, frame) && frame[0] == 8 && frame[5] is 1 or 3)
            {
                var height = BinaryPrimitives.ReadUInt16BigEndian(frame[1..]);
                var width = BinaryPrimitives.ReadUInt16BigEndian(frame[3..]);
                size = width > 0 && height > 0 ? (width, height) : null;
            }

            return false;
        });
        return size;
    }

    /// <summary>
    /// Finds the TIFF structure of a JPEG's EXIF segment.
    /// </summary>
    /// <param name="content">The file that holds the JPEG.</param>
    /// <param name="offset">Where the JPEG starts.</param>
    /// <param name="length">How long it is.</param>
    /// <returns>Where the structure starts in the file, or <see langword="null"/> without EXIF.</returns>
    public static long? FindExif(StreamWindow content, long offset, long length)
    {
        long? found = null;
        Walk(content, offset, length, (marker, data, dataLength) =>
        {
            if (IsExif(content, marker, data, dataLength))
            {
                found = data + 6;
            }

            return found is null;
        });
        return found;
    }

    /// <summary>
    /// Makes the orientation of a JPEG the given one, whatever its own EXIF says, without decoding it. Its other EXIF
    /// data is dropped.
    /// </summary>
    /// <param name="jpeg">The JPEG.</param>
    /// <param name="orientation">The orientation.</param>
    /// <returns>The JPEG, the same array when nothing had to change.</returns>
    public static byte[] SetOrientation(byte[] jpeg, ImageOrientation orientation)
    {
        var content = new StreamWindow(new MemoryStream(jpeg, writable: false));
        var exif = new List<(int Start, int End)>();
        Walk(content, 0, jpeg.Length, (marker, data, dataLength) =>
        {
            if (IsExif(content, marker, data, dataLength))
            {
                exif.Add(((int)data - 4, (int)(data + dataLength)));
            }

            return true;
        });
        byte[] added = [];
        if (orientation != ImageOrientation.Normal)
        {
            // An EXIF block with nothing but the orientation.
            added =
            [
                0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8,
                .. "MM\0*"u8, 0, 0, 0, 8,
                0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0,
            ];
        }

        if (exif.Count == 0 && added.Length == 0)
        {
            return jpeg;
        }

        using var result = new MemoryStream(jpeg.Length + added.Length);
        result.Write(jpeg, 0, 2);
        result.Write(added);
        var position = 2;
        foreach (var (start, end) in exif)
        {
            result.Write(jpeg, position, start - position);
            position = end;
        }

        result.Write(jpeg, position, jpeg.Length - position);
        return result.ToArray();
    }

    private static bool IsExif(StreamWindow content, byte marker, long data, int dataLength)
    {
        Span<byte> name = stackalloc byte[6];
        return marker == 0xE1 && dataLength >= name.Length && content.TryRead(data, name) && name.SequenceEqual("Exif\0\0"u8);
    }

    /// <summary>
    /// Goes through the segments before the picture data, until <paramref name="visit"/> returns
    /// <see langword="false"/> or something isn't a segment.
    /// </summary>
    private static void Walk(StreamWindow content, long offset, long length, Func<byte, long, int, bool> visit)
    {
        Span<byte> header = stackalloc byte[4];
        if (length < 4 || !content.Contains(offset, length) || !content.TryRead(offset, header[..2]) || header[0] != 0xFF || header[1] != 0xD8)
        {
            return;
        }

        var end = offset + length;
        var position = offset + 2;
        for (var i = 0; i < MaxSegments; i++)
        {
            if (position > end - 4 || !content.TryRead(position, header) || header[0] != 0xFF)
            {
                return;
            }

            if (header[1] == 0xFF)
            {
                // Padding in front of a marker.
                position++;
                continue;
            }

            var size = BinaryPrimitives.ReadUInt16BigEndian(header[2..]);
            if (header[1] is < 0xC0 or 0xDA || size < 2 || size > end - position - 2 || !visit(header[1], position + 4, size - 2))
            {
                return;
            }

            position += 2 + size;
        }
    }
}

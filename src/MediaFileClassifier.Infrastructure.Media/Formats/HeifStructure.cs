using System.Buffers.Binary;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// Reads the size of a HEIF or AVIF file's main picture from its <c>meta</c> box (ISO/IEC 23008-12), without a decoder,
/// so files met before the codec is installed have their size too.
/// </summary>
internal static class HeifStructure
{
    // The meta box of a 200-megapixel phone photo takes tens of kilobytes; its EXIF is stored outside of it.
    private const long MaxMetaSize = 16 * 1024 * 1024;

    /// <summary>
    /// Reads the size of the main picture as it is shown: cropped and rotated the way the file asks for.
    /// </summary>
    /// <param name="content">The seekable file, positioned at the start.</param>
    /// <returns>The size, or <see langword="null"/> when the file has no main picture or is damaged.</returns>
    public static (int Width, int Height)? ReadSize(Stream content)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            return ReadMeta(content) is { } meta ? ReadSize(meta) : null;
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or EndOfStreamException)
        {
            // A box that ends before its fields.
            return null;
        }
    }

    private static byte[]? ReadMeta(Stream content)
    {
        Span<byte> header = stackalloc byte[16];
        while (content.ReadAtLeast(header[..8], 8, throwOnEndOfStream: false) == 8)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var headerSize = 8;
            if (size == 1)
            {
                content.ReadExactly(header[8..]);
                size = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(header[8..]), long.MaxValue);
                headerSize = 16;
            }

            var remaining = content.Length - content.Position;
            var payload = size == 0 ? remaining : size - headerSize;
            if (payload < 0 || payload > remaining)
            {
                return null;
            }

            if (!header[4..8].SequenceEqual("meta"u8))
            {
                content.Seek(payload, SeekOrigin.Current);
                continue;
            }

            if (payload > MaxMetaSize)
            {
                return null;
            }

            var meta = new byte[payload];
            content.ReadExactly(meta);
            return meta;
        }

        return null;
    }

    private static (int Width, int Height)? ReadSize(ReadOnlySpan<byte> meta)
    {
        // A full box: the version and flags come first.
        var boxes = meta[4..];
        var primary = Find(boxes, "pitm"u8);
        var properties = Find(boxes, "iprp"u8);
        if (primary.IsEmpty || properties.IsEmpty)
        {
            return null;
        }

        var item = primary[0] == 0 ? BinaryPrimitives.ReadUInt16BigEndian(primary[4..]) : BinaryPrimitives.ReadUInt32BigEndian(primary[4..]);
        var container = Find(properties, "ipco"u8);
        (long Width, long Height)? size = null;
        foreach (var index in ReadAssociations(Find(properties, "ipma"u8), item))
        {
            var property = GetProperty(container, index, out var type);
            if (type.SequenceEqual("ispe"u8))
            {
                size = (BinaryPrimitives.ReadUInt32BigEndian(property[4..]), BinaryPrimitives.ReadUInt32BigEndian(property[8..]));
            }
            else if (type.SequenceEqual("clap"u8) && size is { } full)
            {
                size = (Math.Min(full.Width, ReadFraction(property)), Math.Min(full.Height, ReadFraction(property[8..])));
            }
            else if (type.SequenceEqual("irot"u8) && size is { } unturned && (property[0] & 1) == 1)
            {
                size = (unturned.Height, unturned.Width);
            }
        }

        return size is (> 0 and <= int.MaxValue, > 0 and <= int.MaxValue) found ? ((int)found.Width, (int)found.Height) : null;
    }

    /// <summary>
    /// Lists the one-based indexes of an item's properties, in the order they apply.
    /// </summary>
    private static List<int> ReadAssociations(ReadOnlySpan<byte> box, uint item)
    {
        var indexes = new List<int>();
        if (box.IsEmpty)
        {
            return indexes;
        }

        var wideItems = box[0] >= 1;
        var wideIndexes = (box[3] & 1) == 1;
        var entries = BinaryPrimitives.ReadUInt32BigEndian(box[4..]);
        var rest = box[8..];
        for (uint entry = 0; entry < entries; entry++)
        {
            var id = wideItems ? BinaryPrimitives.ReadUInt32BigEndian(rest) : BinaryPrimitives.ReadUInt16BigEndian(rest);
            rest = rest[(wideItems ? 4 : 2)..];
            var count = rest[0];
            rest = rest[1..];
            for (var i = 0; i < count; i++)
            {
                // The top bit says whether the property is essential.
                var index = wideIndexes ? BinaryPrimitives.ReadUInt16BigEndian(rest) & 0x7FFF : rest[0] & 0x7F;
                rest = rest[(wideIndexes ? 2 : 1)..];
                if (id == item && index > 0)
                {
                    indexes.Add(index);
                }
            }

            // An item has one entry. Stopping here keeps a crafted file from listing millions of properties.
            if (id == item)
            {
                break;
            }
        }

        return indexes;
    }

    private static long ReadFraction(ReadOnlySpan<byte> bytes)
    {
        var denominator = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
        return denominator == 0 ? 0 : BinaryPrimitives.ReadUInt32BigEndian(bytes) / denominator;
    }

    private static ReadOnlySpan<byte> GetProperty(ReadOnlySpan<byte> container, int index, out ReadOnlySpan<byte> type)
    {
        for (var i = 1; i < index; i++)
        {
            container = container[Measure(container).End..];
        }

        var (start, end) = Measure(container);
        type = container[4..8];
        return container[start..end];
    }

    private static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> boxes, ReadOnlySpan<byte> wanted)
    {
        while (boxes.Length >= 8)
        {
            var (start, end) = Measure(boxes);
            if (boxes[4..8].SequenceEqual(wanted))
            {
                return boxes[start..end];
            }

            boxes = boxes[end..];
        }

        return [];
    }

    /// <summary>
    /// Finds where the payload of the first box starts and where the box ends. Slicing with an end past the data
    /// throws, which <see cref="ReadSize(Stream)"/> takes as damage.
    /// </summary>
    private static (int Start, int End) Measure(ReadOnlySpan<byte> boxes)
    {
        long size = BinaryPrimitives.ReadUInt32BigEndian(boxes);
        var start = 8;
        if (size == 1)
        {
            size = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(boxes[8..]), long.MaxValue);
            start = 16;
        }
        else if (size == 0)
        {
            size = boxes.Length;
        }

        // A box smaller than its header would never end.
        return size < start ? throw new EndOfStreamException() : (start, (int)Math.Min(size, int.MaxValue));
    }
}

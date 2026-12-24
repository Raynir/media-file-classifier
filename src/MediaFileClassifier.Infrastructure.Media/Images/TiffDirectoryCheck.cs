using System.Buffers.Binary;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Checks the first directory of a TIFF before LibTiff.NET reads it. LibTiff.NET reserves memory for as many values as
/// an entry claims, so a few damaged bytes could ask for gigabytes; no entry can really be larger than the file.
/// </summary>
internal static class TiffDirectoryCheck
{
    // Bytes per value of the TIFF field types 1 to 18: BYTE, ASCII, SHORT, LONG, RATIONAL, SBYTE, UNDEFINED, SSHORT,
    // SLONG, SRATIONAL, FLOAT, DOUBLE, IFD, two unused ones, LONG8, SLONG8 and IFD8.
    private static ReadOnlySpan<byte> TypeSizes => [0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8, 4, 0, 0, 8, 8, 8];

    /// <summary>
    /// Checks the directory.
    /// </summary>
    /// <param name="content">The seekable file. Its position changes.</param>
    /// <exception cref="InvalidDataException">The directory lies outside the file, or an entry claims more than the file holds.</exception>
    public static void ThrowIfInvalid(Stream content)
    {
        Span<byte> buffer = stackalloc byte[20];
        content.Position = 0;
        Read(content, buffer[..8]);
        var littleEndian = buffer[0] == (byte)'I';
        var big = buffer[littleEndian ? 2 : 3] == 43;
        ulong offset = ReadUInt32(buffer[4..], littleEndian);
        if (big)
        {
            Read(content, buffer[..8]);
            offset = ReadUInt64(buffer, littleEndian);
        }

        Seek(content, offset);
        Read(content, buffer[..(big ? 8 : 2)]);
        var count = big ? ReadUInt64(buffer, littleEndian) : ReadUInt16(buffer, littleEndian);
        if (count is 0 or > ushort.MaxValue)
        {
            throw Damaged();
        }

        var entry = buffer[..(big ? 20 : 12)];
        for (ulong i = 0; i < count; i++)
        {
            Read(content, entry);
            var type = ReadUInt16(entry[2..], littleEndian);
            var values = big ? ReadUInt64(entry[4..], littleEndian) : ReadUInt32(entry[4..], littleEndian);
            var size = type < TypeSizes.Length ? TypeSizes[type] : (byte)0;
            if (size > 0 && values > (ulong)content.Length / size)
            {
                throw Damaged();
            }
        }
    }

    private static void Seek(Stream content, ulong offset)
    {
        if (offset < 8 || offset >= (ulong)content.Length)
        {
            throw Damaged();
        }

        content.Position = (long)offset;
    }

    private static void Read(Stream content, Span<byte> buffer)
    {
        if (content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) < buffer.Length)
        {
            throw Damaged();
        }
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, bool littleEndian)
        => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, bool littleEndian)
        => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);

    private static ulong ReadUInt64(ReadOnlySpan<byte> bytes, bool littleEndian)
        => littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : BinaryPrimitives.ReadUInt64BigEndian(bytes);

    private static InvalidDataException Damaged() => new("The TIFF's directory is damaged.");
}

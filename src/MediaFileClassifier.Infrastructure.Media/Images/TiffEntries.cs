using System.Buffers.Binary;
using System.Text;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Reads the directories of a TIFF structure, which most RAW files and all EXIF blocks have. Every offset and count in
/// it is untrusted: whatever lies outside the file is treated as missing.
/// </summary>
/// <param name="content">The file.</param>
/// <param name="start">Where the TIFF structure starts in the file. Its offsets count from there.</param>
/// <param name="littleEndian">The byte order.</param>
internal sealed class TiffEntries(StreamWindow content, long start, bool littleEndian)
{
    // A camera's directory has at most a few hundred entries.
    private const int MaxEntries = 4096;

    /// <summary>
    /// Opens the TIFF structure at a position.
    /// </summary>
    /// <param name="content">The file.</param>
    /// <param name="start">Where the structure starts.</param>
    /// <param name="firstDirectory">The offset of the first directory.</param>
    /// <returns>The reader, or <see langword="null"/> when there is no TIFF structure.</returns>
    public static TiffEntries? Open(StreamWindow content, long start, out uint firstDirectory)
    {
        firstDirectory = 0;
        Span<byte> header = stackalloc byte[8];
        if (!content.TryRead(start, header) || !(header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8)))
        {
            return null;
        }

        var entries = new TiffEntries(content, start, header[0] == (byte)'I');
        firstDirectory = entries.ToUInt32(header[4..]);
        return entries;
    }

    /// <summary>
    /// Reads a directory.
    /// </summary>
    /// <param name="offset">Its offset.</param>
    /// <returns>The directory, or <see langword="null"/> when it lies outside the file or is empty or oversized.</returns>
    public Directory? ReadDirectory(uint offset)
    {
        Span<byte> number = stackalloc byte[4];
        if (offset < 8 || !content.TryRead(start + offset, number[..2]))
        {
            return null;
        }

        var count = ToUInt16(number);
        if (count is 0 or > MaxEntries)
        {
            return null;
        }

        var block = new byte[count * 12];
        if (!content.TryRead(start + offset + 2, block))
        {
            return null;
        }

        var next = content.TryRead(start + offset + 2 + block.Length, number) ? ToUInt32(number) : 0;
        return new(this, block, next);
    }

    private ushort ToUInt16(ReadOnlySpan<byte> bytes)
        => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private uint ToUInt32(ReadOnlySpan<byte> bytes)
        => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);

    /// <summary>
    /// One directory.
    /// </summary>
    /// <param name="owner">The reader.</param>
    /// <param name="block">The entries, 12 bytes each.</param>
    /// <param name="next">The offset of the next directory, 0 for none.</param>
    public sealed class Directory(TiffEntries owner, byte[] block, uint next)
    {
        /// <summary>
        /// Gets the offset of the next directory, 0 for none.
        /// </summary>
        public uint Next => next;

        /// <summary>
        /// Checks for a tag.
        /// </summary>
        /// <param name="tag">The tag.</param>
        /// <returns>Whether the directory has it.</returns>
        public bool Has(ushort tag) => Find(tag).Length > 0;

        /// <summary>
        /// Gets how many values a tag has.
        /// </summary>
        /// <param name="tag">The tag.</param>
        /// <returns>The count the file claims, 0 without the tag.</returns>
        public uint Count(ushort tag) => Find(tag) is { Length: > 0 } entry ? owner.ToUInt32(entry[4..]) : 0;

        /// <summary>
        /// Reads one whole number of a BYTE, SHORT, LONG, IFD or RATIONAL tag.
        /// </summary>
        /// <param name="tag">The tag.</param>
        /// <param name="index">Which of its values.</param>
        /// <returns>The number, or <see langword="null"/> without a readable one.</returns>
        public uint? Number(ushort tag, uint index = 0) => Number(Find(tag), index);

        /// <summary>
        /// Gets the largest number another reader could take from a tag, for checks before native code gets the file:
        /// a crafted file may repeat a tag, or use a type this class doesn't read.
        /// </summary>
        /// <param name="tag">The tag.</param>
        /// <returns>The number, 0 without the tag, or the largest there is when it can't be read.</returns>
        public uint LargestClaim(ushort tag)
        {
            uint largest = 0;
            for (var i = 0; i < block.Length; i += 12)
            {
                if (owner.ToUInt16(block.AsSpan(i)) == tag)
                {
                    largest = Math.Max(largest, Number(block.AsSpan(i, 12), 0) ?? uint.MaxValue);
                }
            }

            return largest;
        }

        private uint? Number(ReadOnlySpan<byte> entry, uint index)
        {
            if (entry.IsEmpty || index >= owner.ToUInt32(entry[4..]))
            {
                return null;
            }

            var type = owner.ToUInt16(entry[2..]);
            var size = type switch { 1 => 1, 3 => 2, 4 or 13 => 4, 5 => 8, _ => 0 };
            Span<byte> value = stackalloc byte[8];
            if (size == 0 || !TryReadValue(entry, size, index, value[..size]))
            {
                return null;
            }

            return type switch
            {
                1 => value[0],
                3 => owner.ToUInt16(value),
                4 or 13 => owner.ToUInt32(value),
                _ => owner.ToUInt32(value[4..]) is > 0 and var divisor ? owner.ToUInt32(value) / divisor : null,
            };
        }

        /// <summary>
        /// Checks how an ASCII tag starts.
        /// </summary>
        /// <param name="tag">The tag.</param>
        /// <param name="prefix">The start, at most 16 characters.</param>
        /// <returns>Whether the text starts so, ignoring case.</returns>
        public bool TextStartsWith(ushort tag, string prefix)
        {
            var entry = Find(tag);
            Span<byte> text = stackalloc byte[16];
            text = text[..prefix.Length];
            return !entry.IsEmpty
                && owner.ToUInt16(entry[2..]) == 2
                && owner.ToUInt32(entry[4..]) >= prefix.Length
                && TryReadValue(entry, 1, 0, text)
                && Encoding.Latin1.GetString(text).Equals(prefix, StringComparison.OrdinalIgnoreCase);
        }

        // Values that fit into 4 bytes are in the entry itself, others where it points.
        private bool TryReadValue(ReadOnlySpan<byte> entry, int size, uint index, Span<byte> value)
        {
            var offset = (long)index * size;
            if (owner.ToUInt32(entry[4..]) * (long)size > 4)
            {
                return owner.Content.TryRead(owner.Start + owner.ToUInt32(entry[8..]) + offset, value);
            }

            if (offset + value.Length > 4)
            {
                return false;
            }

            entry.Slice(8 + (int)offset, value.Length).CopyTo(value);
            return true;
        }

        private ReadOnlySpan<byte> Find(ushort tag)
        {
            for (var i = 0; i < block.Length; i += 12)
            {
                if (owner.ToUInt16(block.AsSpan(i)) == tag)
                {
                    return block.AsSpan(i, 12);
                }
            }

            return default;
        }
    }

    private StreamWindow Content => content;

    private long Start => start;
}

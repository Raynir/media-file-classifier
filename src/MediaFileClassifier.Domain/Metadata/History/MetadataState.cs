using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MediaFileClassifier.Domain.Metadata.History;

/// <summary>
/// What an item shows for one field or tag: the value and where it comes from. A tag's value is its spelling.
/// </summary>
/// <param name="Source">The source.</param>
/// <param name="Value">The value; <see langword="null"/> exactly when the source is <see cref="MetadataChangeSource.None"/>.</param>
public sealed record MetadataState(MetadataChangeSource Source, FieldValue? Value)
{
    /// <summary>
    /// Gets the state of a field without a value and of a tag the item doesn't have.
    /// </summary>
    public static MetadataState None { get; } = new(MetadataChangeSource.None, null);

    /// <summary>
    /// Gets a number that tells this state from others. The log stores it in place of the new value, to find out
    /// later whether the value is still as an operation left it (D1172). It's the same on every machine and version.
    /// </summary>
    public long Fingerprint
    {
        get
        {
            if (Value is null)
            {
                return (long)Source;
            }

            var text = new StringBuilder().Append((char)('0' + (int)Source)).Append(Value.IsList ? 'L' : 'T');
            foreach (var item in Value.Items)
            {
                text.Append('\0').Append(item);
            }

            return BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        }
    }
}

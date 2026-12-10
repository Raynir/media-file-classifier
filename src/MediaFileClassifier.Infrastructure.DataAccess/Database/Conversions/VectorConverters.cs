using System.Buffers.Binary;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;

/// <summary>
/// Stores an embedding vector as a little-endian half-precision BLOB, 2 bytes per dimension (D067). Loading widens
/// the values back to <see cref="float"/>; the in-memory search index reads the BLOBs directly instead.
/// </summary>
internal sealed class HalfVectorConverter()
    : ValueConverter<ReadOnlyMemory<float>, byte[]>(vector => ToBytes(vector), bytes => FromBytes(bytes))
{
    /// <summary>
    /// Encodes a vector.
    /// </summary>
    /// <param name="vector">The vector.</param>
    /// <returns>Two bytes per value.</returns>
    public static byte[] ToBytes(ReadOnlyMemory<float> vector)
    {
        var bytes = new byte[vector.Length * sizeof(short)];
        var values = vector.Span;
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(i * sizeof(short)), (Half)values[i]);
        }

        return bytes;
    }

    /// <summary>
    /// Decodes a vector.
    /// </summary>
    /// <param name="bytes">Two bytes per value.</param>
    /// <returns>The vector.</returns>
    public static ReadOnlyMemory<float> FromBytes(byte[] bytes)
    {
        var values = new float[bytes.Length / sizeof(short)];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = (float)BinaryPrimitives.ReadHalfLittleEndian(bytes.AsSpan(i * sizeof(short)));
        }

        return values;
    }
}

/// <summary>
/// Compares vectors by content. <see cref="ReadOnlyMemory{T}"/> has no value equality of its own.
/// </summary>
internal sealed class VectorComparer()
    : ValueComparer<ReadOnlyMemory<float>>((left, right) => AreEqual(left, right), vector => vector.Length, vector => vector)
{
    private static bool AreEqual(ReadOnlyMemory<float> left, ReadOnlyMemory<float> right) => left.Span.SequenceEqual(right.Span);
}

/// <summary>
/// Stores a vector as a little-endian single-precision BLOB, 4 bytes per dimension, where it must come back exactly, such
/// as a saved search's reference image embedding (E09-S09).
/// </summary>
internal sealed class FloatVectorConverter()
    : ValueConverter<float[], byte[]>(vector => ToBytes(vector), bytes => FromBytes(bytes))
{
    private static byte[] ToBytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), vector[i]);
        }

        return bytes;
    }

    private static float[] FromBytes(byte[] bytes)
    {
        var values = new float[bytes.Length / sizeof(float)];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * sizeof(float)));
        }

        return values;
    }
}

/// <summary>
/// Compares <see cref="float"/> arrays by content.
/// </summary>
internal sealed class FloatVectorComparer()
    : ValueComparer<float[]>(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        vector => vector.Length,
        vector => vector.ToArray());

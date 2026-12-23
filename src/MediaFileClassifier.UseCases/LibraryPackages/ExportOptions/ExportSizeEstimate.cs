using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.UseCases.LibraryPackages.ExportOptions;

/// <summary>
/// Estimates the size of an export from its row counts (E07-S08-T02, D925): vectors take <c>rows × dimension × 2</c>
/// bytes (half precision) plus a little overhead for keys, and every item takes a fixed amount of metadata.
/// </summary>
public static class ExportSizeEstimate
{
    /// <summary>
    /// Bytes of metadata (technical data, tags, descriptions, search text) assumed per item of a package, from a measured
    /// package of 8 sample items (about 180 KB); not measured on a large library.
    /// </summary>
    public const long PackageBytesPerItem = 8192;

    /// <summary>
    /// Bytes a package has whatever it holds (the database's schema, pages and manifest).
    /// </summary>
    public const long PackageBaseBytes = 131072;

    /// <summary>
    /// Bytes assumed per item of a CSV or JSON file.
    /// </summary>
    public const long FlatBytesPerItem = 300;

    /// <summary>
    /// Gets the bytes of a model's vectors.
    /// </summary>
    /// <param name="rows">The model's row counts.</param>
    /// <returns>Bytes, with the overhead of 12 bytes per row for the row's key and keyframe time.</returns>
    public static long Embeddings(EmbeddingModelRows rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        return rows.Rows * ((rows.Dimension * 2L) + 12);
    }

    /// <summary>
    /// Gets the bytes of a whole export.
    /// </summary>
    /// <param name="format">What is written.</param>
    /// <param name="items">Number of items.</param>
    /// <param name="embeddingBytes">Bytes of the included embeddings.</param>
    /// <returns>The estimate in bytes.</returns>
    public static long Total(ExportFormat format, int items, long embeddingBytes) => format == ExportFormat.Package
        ? PackageBaseBytes + (items * PackageBytesPerItem) + embeddingBytes
        : items * FlatBytesPerItem;

    /// <summary>
    /// Rounds a size to two significant figures, as the dialog says "about".
    /// </summary>
    /// <param name="bytes">The size.</param>
    /// <returns>The rounded size.</returns>
    public static long Round(long bytes)
    {
        if (bytes < 100)
        {
            return bytes;
        }

        var scale = (long)Math.Pow(10, Math.Floor(Math.Log10(bytes)) - 1);
        return (long)Math.Round((double)bytes / scale) * scale;
    }
}

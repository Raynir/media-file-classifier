namespace MediaFileClassifier.UseCases.Libraries.GetLibraryStatistics;

/// <summary>
/// The item counts of the open library (E02-S05-T01). Excluded items don't count anywhere (MFC-123).
/// </summary>
/// <param name="Images">Still images.</param>
/// <param name="AnimatedImages">Animated images.</param>
/// <param name="Videos">Videos.</param>
/// <param name="Indexed">Items with status Indexed.</param>
/// <param name="Pending">Items still to do: status Discovered or Pending.</param>
/// <param name="Errors">Items with status Error.</param>
/// <param name="Missing">Items whose file is missing.</param>
/// <param name="ImagesSizeBytes">The summed file size of the still images whose file is there, i.e. all but Missing.</param>
/// <param name="AnimatedImagesSizeBytes">The same for animated images.</param>
/// <param name="VideosSizeBytes">The same for videos.</param>
/// <param name="IncludesPairedRaw">Whether <paramref name="ImagesSizeBytes"/> includes hidden RAW files (MFC-675).</param>
public sealed record LibraryStatistics(
    int Images,
    int AnimatedImages,
    int Videos,
    int Indexed,
    int Pending,
    int Errors,
    int Missing,
    long ImagesSizeBytes,
    long AnimatedImagesSizeBytes,
    long VideosSizeBytes,
    bool IncludesPairedRaw = false)
{
    /// <summary>
    /// Gets the statistics of an empty library.
    /// </summary>
    public static LibraryStatistics Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>
    /// Gets the number of items.
    /// </summary>
    public int Total => Images + AnimatedImages + Videos;

    /// <summary>
    /// Gets the summed file size of the items whose file is there, i.e. all but Missing.
    /// </summary>
    public long MediaSizeBytes => ImagesSizeBytes + AnimatedImagesSizeBytes + VideosSizeBytes;
}

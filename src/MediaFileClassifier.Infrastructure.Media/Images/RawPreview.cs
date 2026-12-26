namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// A JPEG embedded in a RAW file.
/// </summary>
/// <param name="Offset">Where it starts in the file.</param>
/// <param name="Length">Its length in bytes. The whole of it lies inside the file.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
internal sealed record RawPreview(long Offset, int Length, int Width, int Height);

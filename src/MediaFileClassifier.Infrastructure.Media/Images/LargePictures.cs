namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Lets pictures above 50 megapixels be converted one at a time (D1033), whatever their format: a conversion can take
/// gigabytes.
/// </summary>
internal static class LargePictures
{
    private const long MinPixels = 50_000_000;

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Runs a conversion, after any other large one when the picture is large.
    /// </summary>
    /// <param name="pixels">The picture's pixel count.</param>
    /// <param name="convert">The conversion.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The converted picture.</returns>
    public static byte[] Convert(long pixels, Func<byte[]> convert, CancellationToken cancellationToken)
    {
        if (pixels <= MinPixels)
        {
            return convert();
        }

        Gate.Wait(cancellationToken);
        try
        {
            return convert();
        }
        finally
        {
            Gate.Release();
        }
    }
}

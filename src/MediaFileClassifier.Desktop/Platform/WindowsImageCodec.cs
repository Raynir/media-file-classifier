using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using Microsoft.Extensions.Logging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Decodes HEIC and AVIF with the Windows Imaging Component (D1030), which needs extensions from the Microsoft Store:
/// HEIF Image Extensions for both, and HEVC Video Extensions or AV1 Video Extension for the coding.
/// Windows drops the transparency these formats can have.
/// </summary>
public sealed partial class WindowsImageCodec : IPlatformImageCodec
{
    private readonly ILogger<WindowsImageCodec> logger;
    private readonly Task<bool> canDecodeHeic;
    private readonly Task<bool> canDecodeAvif;

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsImageCodec"/> class, and starts checking which formats
    /// Windows can decode. An extension installed later counts after a restart.
    /// </summary>
    /// <param name="logger">Logger.</param>
    public WindowsImageCodec(ILogger<WindowsImageCodec> logger)
    {
        this.logger = logger;

        // Decoding a tiny picture is the only sure check: Windows lists one HEIF decoder, whatever it can decode.
        canDecodeHeic = Task.Run(() => CanDecode(PlatformImageFormat.Heic, CodecProbePictures.Heic));
        canDecodeAvif = Task.Run(() => CanDecode(PlatformImageFormat.Avif, CodecProbePictures.Avif));
    }

    /// <inheritdoc/>
    public CapabilityReason? GetUnavailableReason(PlatformImageFormat format)
        => format switch
        {
            PlatformImageFormat.Heic => canDecodeHeic.GetAwaiter().GetResult() ? null : CapabilityReasons.HeicExtensionsMissing(),
            PlatformImageFormat.Avif => canDecodeAvif.GetAwaiter().GetResult() ? null : CapabilityReasons.AvifExtensionsMissing(),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

    /// <inheritdoc/>
    public IPlatformImage Open(Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        // Not disposed on success: the decoder reads from it later.
        var stream = content.AsRandomAccessStream();
        try
        {
            return Run(async () => new WindowsImage(stream, await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken).ConfigureAwait(false)));
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Waits for a Windows call. Windows reports damaged files with many kinds of errors, null references among them.
    /// </summary>
    private static T Run<T>(Func<Task<T>> call)
    {
        try
        {
            return call().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            throw new InvalidDataException($"Windows can't decode the picture (0x{ex.HResult:X8}).", ex);
        }
    }

    private bool CanDecode(PlatformImageFormat format, byte[] picture)
    {
        try
        {
            using var content = new MemoryStream(picture, writable: false);
            using var image = Open(content, CancellationToken.None);
            image.ReadPixels(CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            LogUnavailable(format, ex.Message);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Format} pictures can't be decoded: {Problem}")]
    private partial void LogUnavailable(PlatformImageFormat format, string problem);

    private sealed class WindowsImage(IRandomAccessStream stream, BitmapDecoder decoder) : IPlatformImage
    {
        public int Width { get; } = (int)Math.Min(decoder.PixelWidth, int.MaxValue);

        public int Height { get; } = (int)Math.Min(decoder.PixelHeight, int.MaxValue);

        public byte[] ReadPixels(CancellationToken cancellationToken)
            => Run(async () =>
            {
                // The HEIF decoder turns the picture upright itself, whatever the orientation mode.
                var pixels = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Ignore,
                    new BitmapTransform(),
                    ExifOrientationMode.IgnoreExifOrientation,
                    ColorManagementMode.ColorManageToSRgb).AsTask(cancellationToken).ConfigureAwait(false);
                return pixels.DetachPixelData();
            });

        public void Dispose() => stream.Dispose();
    }
}

using MediaFileClassifier.Desktop.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Testing.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Desktop.Tests.Platform;

/// <summary>
/// Tests for <see cref="WindowsImageCodec"/>. Those that decode are skipped where the Microsoft Store extensions aren't
/// installed, as on the CI machines.
/// </summary>
public sealed class WindowsImageCodecTests
{
    private static readonly WindowsImageCodec Codec = new(NullLogger<WindowsImageCodec>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(PlatformImageFormat.Heic, CapabilityReasons.HeicExtensionsNotFound)]
    [InlineData(PlatformImageFormat.Avif, CapabilityReasons.AvifExtensionsNotFound)]
    public void GetUnavailableReason_IsNoneOrNamesTheExtensions(PlatformImageFormat format, string code)
    {
        var reason = Codec.GetUnavailableReason(format);

        Assert.True(reason is null || reason.Code == code);
    }

    [Theory]
    [InlineData(PlatformImageFormat.Heic)]
    [InlineData(PlatformImageFormat.Avif)]
    public void ReadPixels_Picture_HasItsColorsInPlace(PlatformImageFormat format)
    {
        SkipWithoutCodec(format);

        var (width, height, pixels) = Decode(format == PlatformImageFormat.Heic ? SampleMedia.Heic : SampleMedia.Avif);

        Assert.Equal((128, 96), (width, height));
        Assert.True(IsRed(pixels, 100, 20, width));
        Assert.False(IsRed(pixels, 20, 20, width));
        Assert.True(IsRed(pixels, 20, 80, width));
        Assert.InRange(pixels[((20 * width) + 100) * 4], 160, 240);
    }

    [Fact]
    public void ReadPixels_RotatedHeic_IsTurnedOnce()
    {
        SkipWithoutCodec(PlatformImageFormat.Heic);

        var (width, height, pixels) = Decode(SampleMedia.RotatedHeic);

        // A quarter turn clockwise takes (x, y) to (95 - y, x).
        Assert.Equal((96, 128), (width, height));
        Assert.True(IsRed(pixels, 75, 100, width));
        Assert.False(IsRed(pixels, 75, 20, width));
        Assert.True(IsRed(pixels, 15, 20, width));
    }

    [Theory]
    [InlineData(PlatformImageFormat.Heic)]
    [InlineData(PlatformImageFormat.Avif)]
    public void Decode_DamagedFile_ThrowsOnlyInvalidData(PlatformImageFormat format)
    {
        // Runs without the extensions too: every file is then refused, which must look the same.
        var file = File.ReadAllBytes(format == PlatformImageFormat.Heic ? SampleMedia.Heic : SampleMedia.Avif);
        var random = new Random(191);
        for (var i = 0; i < 100; i++)
        {
            var damaged = (byte[])file.Clone();
            for (var change = 0; change < 6; change++)
            {
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            }

            var error = Record.Exception(() => Decode(new MemoryStream(i % 5 == 0 ? damaged[..random.Next(damaged.Length)] : damaged)));

            Assert.True(error is null or InvalidDataException, $"Damage {i}: {error}");
        }
    }

    private static bool IsRed(byte[] pixels, int x, int y, int width) => pixels[(((y * width) + x) * 4) + 2] > 100;

    private static (int Width, int Height, byte[] Pixels) Decode(string path)
    {
        using var file = File.OpenRead(path);
        return Decode(file);
    }

    private static (int Width, int Height, byte[] Pixels) Decode(Stream content)
    {
        using var image = Codec.Open(content, Token);
        if ((long)image.Width * image.Height > 10_000_000)
        {
            throw new InvalidDataException("The damage made the picture too large to test with.");
        }

        return (image.Width, image.Height, image.ReadPixels(Token));
    }

    private static void SkipWithoutCodec(PlatformImageFormat format)
        => Assert.SkipWhen(Codec.GetUnavailableReason(format) is not null, $"Windows has no codec for {format} here (Microsoft Store extension missing).");
}

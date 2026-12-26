using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Tests.Media;

/// <summary>
/// Tests for <see cref="RawPairing"/> (E03-S08-T06).
/// </summary>
public sealed class RawPairingTests
{
    private static readonly DateTime Shot = new(2026, 5, 6, 7, 8, 9);

    [Theory]
    [InlineData("trip/IMG_1.CR3", "trip/IMG_1.JPG", true)]
    [InlineData("trip/IMG_1.CR3", "trip/img_1.jpeg", true)]
    [InlineData("trip/ФОТО.dng", "trip/фото.jpg", true)]
    [InlineData("trip/IMG.1.nef", "trip/IMG.1.jpg", true)]
    [InlineData("trip/IMG_1.CR3", "other/IMG_1.JPG", false)]
    [InlineData("trip/IMG_1.CR3", "IMG_1.JPG", false)]
    [InlineData("trip/IMG_1.CR3", "trip/IMG_1.edited.jpg", false)]
    [InlineData("trip/IMG_1.CR3", "trip/IMG_1 (2).jpg", false)]
    [InlineData("trip/IMG_1.CR3", "trip/IMG_10.jpg", false)]
    public void FindMain_MatchesFolderAndBaseName(string raw, string picture, bool isPair)
    {
        var jpeg = File(picture);

        Assert.Equal(isPair ? jpeg.Id : null, RawPairing.FindMain(File(raw), [jpeg], null));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, true)]
    [InlineData(-2, true)]
    [InlineData(3, false)]
    [InlineData(-86400, false)]
    [InlineData(null, true)]
    public void FindMain_NeedsTheSameCaptureDate_WhenBothHaveOne(int? secondsApart, bool isPair)
    {
        var jpeg = File("a.jpg", capturedAt: secondsApart is { } seconds ? Shot.AddSeconds(seconds) : null);

        Assert.Equal(isPair ? jpeg.Id : null, RawPairing.FindMain(File("a.cr3", capturedAt: Shot), [jpeg], null));
        Assert.Equal(jpeg.Id, RawPairing.FindMain(File("a.cr3"), [jpeg], null));
    }

    [Fact]
    public void FindMain_SeveralPictures_PrefersJpegThenTheJpgExtension()
    {
        var heic = File("a.heic", RawPairing.HeicFormat);
        var jpeg = File("a.jpeg");
        var jpg = File("a.JPG");
        var raw = File("a.dng");

        Assert.Equal(heic.Id, RawPairing.FindMain(raw, [heic], null));
        Assert.Equal(jpeg.Id, RawPairing.FindMain(raw, [heic, jpeg], heic.Id));
        Assert.Equal(jpg.Id, RawPairing.FindMain(raw, [heic, jpeg, jpg], jpeg.Id));
    }

    [Fact]
    public void FindMain_OtherFormats_AreNoPair()
    {
        Assert.Null(RawPairing.FindMain(File("a.dng"), [File("a.png", "png"), File("a.cr3", RawPairing.RawFormat), File("a.jpg", format: null)], null));
        Assert.Null(RawPairing.FindMain(File("a.tif", "tiff"), [File("a.jpg")], null));
    }

    [Theory]
    [InlineData(MediaItemStatus.Pending, MediaItemStatus.Indexed, true, true)]
    [InlineData(MediaItemStatus.Error, MediaItemStatus.Error, true, true)]
    [InlineData(MediaItemStatus.Indexed, MediaItemStatus.Missing, false, false)]
    [InlineData(MediaItemStatus.Indexed, MediaItemStatus.Excluded, false, false)]
    [InlineData(MediaItemStatus.Missing, MediaItemStatus.Indexed, false, true)]
    [InlineData(MediaItemStatus.Excluded, MediaItemStatus.Indexed, false, true)]
    [InlineData(MediaItemStatus.Missing, MediaItemStatus.Missing, false, true)]
    [InlineData(MediaItemStatus.Excluded, MediaItemStatus.Excluded, false, true)]
    [InlineData(MediaItemStatus.Missing, MediaItemStatus.Excluded, false, false)]
    public void FindMain_Status_DecidesWhetherAPairStartsAndStays(MediaItemStatus rawStatus, MediaItemStatus pictureStatus, bool starts, bool stays)
    {
        var raw = File("a.cr3", RawPairing.RawFormat, rawStatus);
        var jpeg = File("a.jpg", RawPairing.JpegFormat, pictureStatus);

        Assert.Equal(starts ? jpeg.Id : null, RawPairing.FindMain(raw, [jpeg], null));
        Assert.Equal(stays ? jpeg.Id : null, RawPairing.FindMain(raw, [jpeg], jpeg.Id));
    }

    private static PairingFile File(string path, DateTime? capturedAt = null) =>
        File(path, path.EndsWith("jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith("jpeg", StringComparison.OrdinalIgnoreCase) ? RawPairing.JpegFormat : RawPairing.RawFormat, capturedAt: capturedAt);

    private static PairingFile File(string path, string? format, MediaItemStatus status = MediaItemStatus.Indexed, DateTime? capturedAt = null) =>
        new(Id<MediaItem>.New(), RelativePath.From(path), format, status, capturedAt);
}

using MediaFileClassifier.Infrastructure.Media.Sidecars;
using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Sidecars;

/// <summary>
/// Tests for <see cref="SidecarLocator"/>.
/// </summary>
public sealed class SidecarLocatorTests : IDisposable
{
    private readonly TemporaryFolder folder = new();

    public void Dispose() => folder.Dispose();

    [Theory]
    [InlineData("photo.jpg", null, "photo.jpg.xmp")]
    [InlineData("photo.jpg photo.jpg.xmp", "photo.jpg.xmp", "photo.jpg.xmp")]
    [InlineData("photo.jpg photo.xmp", "photo.xmp", "photo.xmp")]
    [InlineData("photo.jpg PHOTO.XMP", "photo.xmp", "photo.xmp")]
    [InlineData("photo.jpg photo.jpg.xmp photo.xmp", "photo.jpg.xmp", "photo.jpg.xmp")]
    [InlineData("photo.jpg photo.cr2 photo.xmp", "photo.xmp", "photo.jpg.xmp")]
    [InlineData("photo.jpg PHOTO.ORF photo.xmp", "photo.xmp", "photo.jpg.xmp")]
    [InlineData("photo.jpg photo.cr2 photo.cr2.xmp photo.xmp", "photo.xmp", "photo.jpg.xmp")]
    [InlineData("photo.jpg photo.edit.jpg photo-2.jpg photo.xmp", "photo.xmp", "photo.xmp")]
    [InlineData("photo.jpg photo.jpg.pp3 photo.xmp", "photo.xmp", "photo.xmp")]
    [InlineData("photo.jpg photo.cr2.xmp photo.edit.xmp", null, "photo.jpg.xmp")]
    public void Locate_FindsBothForms_AndNeverWritesASharedOne(string files, string? expectedRead, string expectedWrite)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || files == files.ToLowerInvariant(), "Needs case-insensitive file names.");
        foreach (var file in files.Split(' '))
        {
            File.WriteAllText(Path.Combine(folder.Path, file), string.Empty);
        }

        var location = new SidecarLocator().Locate(Path.Combine(folder.Path, "photo.jpg"));

        Assert.Equal(expectedRead, Path.GetFileName(location.ReadPath));
        Assert.Equal(expectedWrite, Path.GetFileName(location.WritePath));
        Assert.Equal(folder.Path, Path.GetDirectoryName(location.WritePath));
    }

    [Fact]
    public void Locate_NameWithSeveralDots_ReplacesOnlyTheLastExtension()
    {
        File.WriteAllText(Path.Combine(folder.Path, "trip.2026.jpg"), string.Empty);
        File.WriteAllText(Path.Combine(folder.Path, "trip.2026.xmp"), string.Empty);
        File.WriteAllText(Path.Combine(folder.Path, "trip.xmp"), string.Empty);

        var location = new SidecarLocator().Locate(Path.Combine(folder.Path, "trip.2026.jpg"));

        Assert.Equal("trip.2026.xmp", Path.GetFileName(location.WritePath));
    }

    [Fact]
    public void Locate_MissingFolder_NamesTheNewSidecar()
    {
        var location = new SidecarLocator().Locate(Path.Combine(folder.Path, "gone", "photo.jpg"));

        Assert.Null(location.ReadPath);
        Assert.Equal("photo.jpg.xmp", Path.GetFileName(location.WritePath));
    }
}

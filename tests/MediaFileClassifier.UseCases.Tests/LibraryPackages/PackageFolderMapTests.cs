using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

namespace MediaFileClassifier.UseCases.Tests.LibraryPackages;

/// <summary>
/// Tests for <see cref="PackageFolderMap"/> and <see cref="PackageFolderMapping"/>: subfolder offsets and saved-search
/// folder filters.
/// </summary>
public sealed class PackageFolderMapTests
{
    private static readonly Id<IndexedFolder> Target = new(Guid.Parse("11111111-1111-1111-1111-111111111111"));

    [Theory]
    [InlineData("", "", "", "")]
    [InlineData("", "", "2024/Trips", "2024/Trips")]
    [InlineData("", "Photos", "", "Photos")]
    [InlineData("", "Photos", @"2024\Trips\", "Photos/2024/Trips")]
    [InlineData("2024", "", "", "")]
    [InlineData("2024", "", "2024", "")]
    [InlineData("2024", "", "2024/Trips", "Trips")]
    [InlineData("2024", "", "2024/TRIPS", "TRIPS")]
    [InlineData("2024", "", "2023/Trips", null)]
    [InlineData("2024", "", "20245", null)]
    public void MapSubfolder_WithPrefixes_MovesThePath(string strip, string add, string subfolder, string? expected)
    {
        var mapping = new PackageFolderMapping(new PackageFolder(Guid.NewGuid(), "Photos"), Target, PackageFolderMappingSource.Items, strip, add);

        Assert.Equal(expected, mapping.MapSubfolder(subfolder));
    }

    [Theory]
    [InlineData("2024", "", "", null)]
    [InlineData("2024", "", "2024/Trips", "Trips")]
    [InlineData("", "Photos", "", "Photos")]
    public void MapSubfolder_WithoutSubfolders_DropsAPackageFolderThatIsWiderThanTheLibraryFolder(string strip, string add, string subfolder, string? expected)
    {
        var mapping = new PackageFolderMapping(new PackageFolder(Guid.NewGuid(), "Videos"), Target, PackageFolderMappingSource.Items, strip, add);

        Assert.Equal(expected, mapping.MapSubfolder(subfolder, includeSubfolders: false));
    }

    [Fact]
    public void MapSubfolder_UnmappedFolder_IsNull()
    {
        var mapping = new PackageFolderMapping(new PackageFolder(Guid.NewGuid(), "Scans"), null, PackageFolderMappingSource.None);

        Assert.Null(mapping.MapSubfolder(string.Empty));
    }

    [Fact]
    public void Map_FolderFilter_MapsKnownFoldersAndDropsTheRest()
    {
        var photos = new PackageFolder(Guid.NewGuid(), "Photos");
        var scans = new PackageFolder(Guid.NewGuid(), "Scans");
        var map = new PackageFolderMap(
        [
            new PackageFolderMapping(photos, Target, PackageFolderMappingSource.Name),
            new PackageFolderMapping(scans, null, PackageFolderMappingSource.None),
        ]);

        var mapped = map.Map(new FolderValue([$"{photos.Id}/2024", $"{scans.Id}", $"{Guid.NewGuid()}", "not-an-id/x"], includeSubfolders: false));

        Assert.Equal(3, mapped.Dropped);
        Assert.Equal(new FolderValue([$"{Target}/2024"], includeSubfolders: false), mapped.Value);
        Assert.Same(map.Folders[1], map.Find(scans.Id));
        Assert.Null(map.Find(Guid.NewGuid()));
    }

    [Fact]
    public void Map_NoFolderInTheLibrary_GivesNoFilter()
    {
        var scans = new PackageFolder(Guid.NewGuid(), "Scans");
        var map = new PackageFolderMap([new PackageFolderMapping(scans, null, PackageFolderMappingSource.None)]);

        var mapped = map.Map(new FolderValue([$"{scans.Id}"], includeSubfolders: true));

        Assert.Equal(new FolderFilterMapping(null, 1), mapped);
    }
}

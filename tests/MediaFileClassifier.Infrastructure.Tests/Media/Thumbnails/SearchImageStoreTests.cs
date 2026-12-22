using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Testing.Files;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails;

/// <summary>
/// Tests for the store of image-search pictures in the search history (E09-S08-T01): a 256 px upright WebP copy (made by the shared copier, MFC-1147) in the
/// library's search-images folder, unusable content refused without a file, and unused copies cleaned up.
/// </summary>
public sealed class SearchImageStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "mfc-search-image-" + Guid.NewGuid().ToString("N"));
    private readonly SearchImageStore store = new(new SearchImageCopier(), NullLogger<SearchImageStore>.Instance);
    private readonly LibraryLayout library;

    public SearchImageStoreTests()
    {
        Directory.CreateDirectory(folder);
        library = LibraryLayout.FromDirectory(Path.Combine(folder, "lib.mfc"));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => TemporaryFolder.Delete(folder);

    [Theory]
    [InlineData(2000, 1000, 256, 128)]
    [InlineData(100, 60, 100, 60)]
    public async Task Save_StoresAWebPCopy_NoLargerThan256(int width, int height, int storedWidth, int storedHeight)
    {
        var name = await store.SaveAsync(library, Picture(width, height), Token);

        Assert.NotNull(name);
        var path = store.Find(library, name);
        Assert.NotNull(path);
        Assert.StartsWith(library.SearchImagesDirectory, path, StringComparison.OrdinalIgnoreCase);
        using var codec = SKCodec.Create(path);
        Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
        Assert.Equal((storedWidth, storedHeight), (codec.Info.Width, codec.Info.Height));
        Assert.Empty(Directory.EnumerateFiles(library.SearchImagesDirectory, "*.tmp"));
    }

    [Fact]
    public async Task Find_OpensAFileStoredBeforeTheSharedCopier_UpTo512Px_AndTheCopierShrinksItOnTheWayIntoASavedSearch()
    {
        // A 512 px WebP, as the history kept them before MFC-1147, is just a file in the folder.
        Directory.CreateDirectory(library.SearchImagesDirectory);
        var old = SmallWebP(512, 256);
        await File.WriteAllBytesAsync(library.GetSearchImagePath("old.webp"), old, Token);

        var path = store.Find(library, "old.webp");

        Assert.NotNull(path);
        var copy = await new SearchImageCopier().CopyAsync(await File.ReadAllBytesAsync(path, Token), Token);
        using var codec = SKCodec.Create(SKData.CreateCopy(copy));
        Assert.Equal((256, 128), (codec.Info.Width, codec.Info.Height));
    }

    [Fact]
    public async Task Copier_AStillWebPOfUpTo256Px_ComesBackUnchanged_ButALargerOneIsScaledAndANonPictureIsRefused()
    {
        var copier = new SearchImageCopier();
        var small = SmallWebP(200, 100);

        Assert.Equal(small, await copier.CopyAsync(small, Token));
        using (var scaled = SKCodec.Create(SKData.CreateCopy(await copier.CopyAsync(SmallWebP(400, 300), Token))))
        {
            Assert.Equal((256, 192), (scaled.Info.Width, scaled.Info.Height));
        }

        Assert.Null(await copier.CopyAsync("not a picture"u8.ToArray(), Token));
    }

    [Fact]
    public async Task Save_ContentThatIsNoPicture_ReturnsNull_AndStoresNothing()
    {
        Assert.Null(await store.SaveAsync(library, "not a picture"u8.ToArray(), Token));
        Assert.False(Directory.Exists(library.SearchImagesDirectory));
    }

    [Fact]
    public async Task DeleteUnused_RemovesTheCopiesNotKept()
    {
        var kept = await store.SaveAsync(library, Picture(50, 50), Token);
        var dropped = await store.SaveAsync(library, Picture(60, 60), Token);
        var foreign = Path.Combine(library.SearchImagesDirectory, "holiday.webp");
        await File.WriteAllTextAsync(foreign, "x", Token);

        Assert.Equal(1, store.DeleteUnused(library, new HashSet<string>([kept!], StringComparer.OrdinalIgnoreCase)));
        Assert.True(File.Exists(foreign));

        Assert.NotNull(store.Find(library, kept!));
        Assert.Null(store.Find(library, dropped!));
    }

    [Fact]
    public void DeleteUnused_NoFolder_DeletesNothing() =>
        Assert.Equal(0, store.DeleteUnused(library, new HashSet<string>()));

    private static byte[] SmallWebP(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Orange);
        using var data = bitmap.Encode(SKEncodedImageFormat.Webp, 80);
        return data.ToArray();
    }

    private static byte[] Picture(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

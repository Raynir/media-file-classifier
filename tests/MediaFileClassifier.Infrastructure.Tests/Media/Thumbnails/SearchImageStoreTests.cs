using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Testing.Files;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails;

/// <summary>
/// Tests for the store of image-search pictures in the search history (E09-S08-T01): a 512 px upright WebP copy in the
/// library's search-images folder, unusable content refused without a file, and unused copies cleaned up.
/// </summary>
public sealed class SearchImageStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "mfc-search-image-" + Guid.NewGuid().ToString("N"));
    private readonly SearchImageStore store = new(NullLogger<SearchImageStore>.Instance);
    private readonly LibraryLayout library;

    public SearchImageStoreTests()
    {
        Directory.CreateDirectory(folder);
        library = LibraryLayout.FromDirectory(Path.Combine(folder, "lib.mfc"));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => TemporaryFolder.Delete(folder);

    [Theory]
    [InlineData(2000, 1000, 512, 256)]
    [InlineData(100, 60, 100, 60)]
    public async Task Save_StoresAWebPCopy_NoLargerThan512(int width, int height, int storedWidth, int storedHeight)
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

        Assert.Equal(1, store.DeleteUnused(library, new HashSet<string>([kept!], StringComparer.OrdinalIgnoreCase)));

        Assert.NotNull(store.Find(library, kept!));
        Assert.Null(store.Find(library, dropped!));
    }

    [Fact]
    public void DeleteUnused_NoFolder_DeletesNothing() =>
        Assert.Equal(0, store.DeleteUnused(library, new HashSet<string>()));

    private static byte[] Picture(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

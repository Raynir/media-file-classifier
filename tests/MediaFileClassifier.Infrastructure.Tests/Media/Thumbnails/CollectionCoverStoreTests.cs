using MediaFileClassifier.Infrastructure.Abstractions.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Testing.Files;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails;

/// <summary>
/// Tests for the custom collection cover store (E11-S03-T03, D705): a small upright copy in the library's covers folder,
/// the original untouched, unusable files refused, and unused copies cleaned up.
/// </summary>
public sealed class CollectionCoverStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "mfc-cover-" + Guid.NewGuid().ToString("N"));
    private readonly CollectionCoverStore store = new(TestImages.Converter, NullLogger<CollectionCoverStore>.Instance);
    private readonly LibraryLayout library;

    public CollectionCoverStoreTests()
    {
        Directory.CreateDirectory(folder);
        library = LibraryLayout.FromDirectory(Path.Combine(folder, "lib.mfc"));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => TemporaryFolder.Delete(folder);

    [Fact]
    public async Task Save_LargePicture_StoresASmallCopy_AndLeavesTheOriginalAlone()
    {
        var source = WritePicture("wide.png", 1000, 500);
        var before = await File.ReadAllBytesAsync(source, Token);

        var name = await store.SaveAsync(library, source, Token);

        var path = store.Find(library, name);
        Assert.NotNull(path);
        Assert.StartsWith(library.CoversDirectory, path, StringComparison.OrdinalIgnoreCase);
        using var stored = SKBitmap.Decode(path);
        Assert.Equal((256, 128), (stored.Width, stored.Height));
        Assert.Equal(before, await File.ReadAllBytesAsync(source, Token));
        Assert.Empty(Directory.EnumerateFiles(library.CoversDirectory, "*.tmp"));
    }

    [Fact]
    public async Task Save_SmallPicture_IsNotEnlarged()
    {
        var name = await store.SaveAsync(library, WritePicture("small.png", 100, 60), Token);

        using var stored = SKBitmap.Decode(store.Find(library, name));
        Assert.Equal((100, 60), (stored.Width, stored.Height));
    }

    [Fact]
    public async Task Save_TwiceFromTheSameFile_GivesDifferentNames()
    {
        var source = WritePicture("a.png", 300, 300);

        Assert.NotEqual(await store.SaveAsync(library, source, Token), await store.SaveAsync(library, source, Token));
    }

    [Fact]
    public async Task Save_ANonPicture_IsRefusedAsUnsupported_AndStoresNothing()
    {
        var path = Path.Combine(folder, "notes.png");
        await File.WriteAllTextAsync(path, "not a picture", Token);

        var error = await Assert.ThrowsAsync<CoverImageException>(() => store.SaveAsync(library, path, Token));

        Assert.Equal(CoverImageProblem.Unsupported, error.Problem);
        Assert.False(Directory.Exists(library.CoversDirectory) && Directory.EnumerateFileSystemEntries(library.CoversDirectory).Any());
    }

    [Fact]
    public async Task Save_AMissingFile_IsRefusedAsUnreadable()
    {
        var error = await Assert.ThrowsAsync<CoverImageException>(() => store.SaveAsync(library, Path.Combine(folder, "gone.png"), Token));

        Assert.Equal(CoverImageProblem.Unreadable, error.Problem);
    }

    [Fact]
    public async Task Save_ATooLargePicture_IsRefused()
    {
        // 9000 x 8000 is 72 megapixels but compresses to almost nothing.
        var source = WritePicture("huge.png", 9000, 8000);

        var error = await Assert.ThrowsAsync<CoverImageException>(() => store.SaveAsync(library, source, Token));

        Assert.Equal(CoverImageProblem.TooLarge, error.Problem);
    }

    [Fact]
    public async Task DeleteUnused_KeepsTheNamedCovers_AndRemovesTheRest()
    {
        var source = WritePicture("a.png", 300, 300);
        var kept = await store.SaveAsync(library, source, Token);
        var dropped = await store.SaveAsync(library, source, Token);
        await File.WriteAllTextAsync(Path.Combine(library.CoversDirectory, "0123456789abcdef0123456789abcdef.webp.tmp"), "x", Token);
        var foreign = Path.Combine(library.CoversDirectory, "my-cover.png");
        await File.WriteAllTextAsync(foreign, "x", Token);

        var deleted = store.DeleteUnused(library, new HashSet<string> { kept });

        Assert.Equal(2, deleted);
        Assert.NotNull(store.Find(library, kept));
        Assert.Null(store.Find(library, dropped));
        Assert.True(File.Exists(foreign));
    }

    [Fact]
    public void DeleteUnused_NoCoversFolder_DeletesNothing() =>
        Assert.Equal(0, store.DeleteUnused(library, new HashSet<string>()));

    [Fact]
    public void GetCoverPath_ANameWithAFolderPart_IsRefused() =>
        Assert.Throws<ArgumentException>(() => library.GetCoverPath("../library.db"));

    private string WritePicture(string name, int width, int height)
    {
        var path = Path.Combine(folder, name);
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }
}

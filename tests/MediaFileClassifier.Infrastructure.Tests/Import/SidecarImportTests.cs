using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Tests.Sidecars;
using MediaFileClassifier.UseCases.Rescan.StartRescan;

namespace MediaFileClassifier.Infrastructure.Tests.Import;

/// <summary>
/// XMP sidecars of new files, through the whole import (E07-S10-T05).
/// </summary>
public sealed class SidecarImportTests : IAsyncLifetime
{
    private ImportTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await ImportTestBed.CreateAsync();

    public async ValueTask DisposeAsync() => await bed.DisposeAsync();

    [Fact]
    public async Task Import_PhotosWithSidecars_HaveTheirKeywordsInTheLibrary()
    {
        bed.WriteDistinctPhotos(4);
        Write("IMG_00000.jpg.xmp", TestSidecar.Create(["sea"], "Harbor"));
        Write("IMG_00001.xmp", TestSidecar.Create(["sky"]));
        Write("IMG_00002.jpg.xmp", "<broken");

        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();

        var items = (await bed.ItemsAsync()).OrderBy(item => item.Path.Value, StringComparer.Ordinal).ToList();
        Assert.Equal(4, items.Count);
        Assert.All(items, item => Assert.Equal(MediaItemStatus.Pending, item.Status));
        Assert.Equal(["sea", "sky", string.Empty, string.Empty], await Task.WhenAll(items.Select(TagsAsync)));
        Assert.Equal(["sea", "sky"], (await bed.Library.Metadata.GetUserTagsAsync(Token)).Select(tag => tag.Tag.Value).Order(StringComparer.Ordinal));
        Assert.Equal("Harbor", (await bed.Library.Metadata.GetAsync(items[0].Id, Token)).GetUserValue(DescriptiveField.Title)?.Value.Text);
    }

    [Fact]
    public async Task Rescan_AChangedPhoto_IsNotReadAgain()
    {
        bed.WriteDistinctPhotos(1);
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
        Write("IMG_00000.jpg.xmp", TestSidecar.Create(["sea"]));
        await File.AppendAllTextAsync(Path.Combine(bed.Root, "photos", "IMG_00000.jpg"), "changed", Token);

        await bed.Sender.Send(new StartRescanCommand(bed.Folder.Id), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Equal(string.Empty, await TagsAsync(Assert.Single(await bed.ItemsAsync())));
    }

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(bed.Root, "photos", name), content);

    private async Task<string> TagsAsync(MediaItem item) =>
        string.Join('|', (await bed.Library.Metadata.GetAsync(item.Id, Token)).Tags.Where(tag => tag.Source == MetadataSource.User).Select(tag => tag.Tag.Value));
}

using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Tests.Media;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolveDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Resolution.UndoDuplicateResolution;
using MediaFileClassifier.UseCases.Exclusions.ExcludeItems;
using MediaFileClassifier.UseCases.Exclusions.ForgetExcludedItems;
using MediaFileClassifier.UseCases.Exclusions.GetExcludedItems;
using MediaFileClassifier.UseCases.Exclusions.RestoreExcludedItems;
using MediaFileClassifier.UseCases.Pairs;
using MediaFileClassifier.UseCases.Pairs.GetPairedFiles;
using MediaFileClassifier.UseCases.Rescan.StartRescan;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Import;

/// <summary>
/// RAW and JPEG pairs from real files, through the import and the commands that act on them (E03-S08-T06).
/// </summary>
public sealed class RawPairImportTests : IAsyncLifetime
{
    private static readonly byte[] Raw = RawSamples.Cr2(RawSamples.Jpeg(1200, 800));

    private ImportTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await ImportTestBed.CreateAsync();

    public async ValueTask DisposeAsync() => await bed.DisposeAsync();

    [Fact]
    public async Task Import_ARawAndItsJpeg_AreOneItem()
    {
        using var maintainer = new ItemPairMaintainer(
            bed.Get<Abstractions.Libraries.ILibrarySession>(),
            bed.Get<ItemPairUpdater>(),
            bed.Get<TimeProvider>(),
            NullLogger<ItemPairMaintainer>.Instance,
            delay: TimeSpan.Zero);
        maintainer.Start();
        Write("trip/IMG_1.CR2", Raw);
        Write("trip/IMG_1.JPG", RawSamples.Jpeg(1200, 800));

        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();

        await TestWait.UntilAsync(
            token => bed.Library.Items.CountAsync(MediaItemFilter.All, token),
            count => count == 1,
            count => $"{count} items are shown");
        await maintainer.IdleAsync();
        var jpeg = await ItemAsync("trip/IMG_1.JPG");
        Assert.Equal(jpeg.Id, Assert.Single(await bed.Library.Items.GetFilteredIdsAsync(MediaItemFilter.All, Token)));
        var file = Assert.Single(await bed.Sender.Send(new GetPairedFilesQuery(jpeg.Id), Token));
        Assert.Equal(("IMG_1.CR2", Raw.LongLength, false), (file.FileName, file.SizeBytes, file.IsMissing));
    }

    [Fact]
    public async Task Import_AJpegWithAnotherCaptureDate_IsNoPair()
    {
        Write("IMG_1.CR2", Raw);
        bed.Copy(SampleMedia.JpegWithExif, "IMG_1.jpg");

        await ImportAndPairAsync();

        Assert.Equal(2, await bed.Library.Items.CountAsync(MediaItemFilter.All, Token));
    }

    [Fact]
    public async Task Rescan_AfterTheJpegWasDeleted_ShowsTheRaw()
    {
        var (raw, _) = await ImportPairAsync();
        File.Delete(Path.Combine(bed.Root, "IMG_1.jpg"));

        await bed.Sender.Send(new StartRescanCommand(bed.Folder.Id), Token);
        await bed.WaitUntilIdleAsync();
        await PairAsync();

        Assert.Contains(raw.Id, await bed.Library.Items.GetFilteredIdsAsync(new MediaItemFilter { Status = MediaItemStatus.Pending }, Token));
        Assert.Equal(1, await bed.Library.Items.CountAsync(new MediaItemFilter { Status = MediaItemStatus.Missing }, Token));
    }

    [Fact]
    public async Task RemoveAndRestore_TakeBothFiles_AndCountThemOnce()
    {
        var (raw, jpeg) = await ImportPairAsync();

        Assert.Equal(1, (await bed.Sender.Send(new ExcludeItemsCommand([jpeg.Id]), Token)).Removed);
        await PairAsync();
        Assert.Equal(MediaItemStatus.Excluded, (await ItemAsync("IMG_1.CR2")).Status);
        Assert.Equal(jpeg.Id, Assert.Single(await bed.Sender.Send(new GetExcludedItemsQuery(), Token)).Id);

        Assert.Equal(new RestoreExcludedItemsResult(1, 0, 0), await bed.Sender.Send(new RestoreExcludedItemsCommand([jpeg.Id]), Token));
        await bed.WaitUntilIdleAsync();
        await PairAsync();

        Assert.Empty(await bed.Sender.Send(new GetExcludedItemsQuery(), Token));
        Assert.Equal(MediaItemStatus.Pending, (await ItemAsync("IMG_1.CR2")).Status);
        Assert.Equal([jpeg.Id], await bed.Library.Items.GetFilteredIdsAsync(MediaItemFilter.All, Token));
        Assert.Equal(jpeg.Id, (await bed.Library.Pairs.GetMainItemsAsync([raw.Id], Token))[raw.Id]);
        Assert.True(File.Exists(Path.Combine(bed.Root, "IMG_1.CR2")));
    }

    [Fact]
    public async Task Forget_DeletesBothRecords_AndNoFile()
    {
        var (_, jpeg) = await ImportPairAsync();
        await bed.Sender.Send(new ExcludeItemsCommand([jpeg.Id]), Token);

        Assert.Equal(1, await bed.Sender.Send(new ForgetExcludedItemsCommand([jpeg.Id]), Token));

        Assert.Empty(await bed.ItemsAsync());
        Assert.True(File.Exists(Path.Combine(bed.Root, "IMG_1.CR2")));
        Assert.True(File.Exists(Path.Combine(bed.Root, "IMG_1.jpg")));
    }

    [Fact]
    public async Task AutomaticAnalysis_QueuesOnlyTheJpeg()
    {
        await bed.Library.UpdateSettingsAsync(current => current with { AnalyzeAutomatically = true }, Token);
        Write("IMG_1.CR2", Raw);
        Write("IMG_1.jpg", RawSamples.Jpeg(1200, 800));
        await bed.ImportAsync();
        await TestWait.UntilAsync(() => bed.Registered.Received.Count == 2, () => $"{bed.Registered.Received.Count} of 2 files were imported");

        await bed.Get<AutoAnalyzeBatcher>().FlushAsync();
        await bed.WaitUntilIdleAsync();
        await PairAsync();

        var jpeg = await ItemAsync("IMG_1.jpg");
        Assert.Equal(MediaItemStatus.Indexed, jpeg.Status);
        Assert.Equal(MediaItemStatus.Pending, (await ItemAsync("IMG_1.CR2")).Status);
    }

    [Fact]
    public async Task Analysis_QueuedBeforeTheFilesWerePaired_SkipsTheRaw()
    {
        var (raw, jpeg) = await ImportPairAsync();

        await bed.Sender.Send(new AnalyzeItemsCommand([raw.Id, jpeg.Id]), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Equal(MediaItemStatus.Pending, (await ItemAsync("IMG_1.CR2")).Status);
        Assert.Equal(MediaItemStatus.Indexed, (await ItemAsync("IMG_1.jpg")).Status);
    }

    [Fact]
    public async Task ResolvingCopiesOfTheRaw_MergesIntoTheJpeg_AndUndoTakesItBack()
    {
        var (raw, jpeg) = await ImportPairAsync();
        Write("copy/IMG_1.CR2", Raw);
        await ImportAndPairAsync();
        var copy = await ItemAsync("copy/IMG_1.CR2");
        await bed.Library.Metadata.UpdateAsync(copy.Id, metadata => metadata.AddTag(TagName.From("sea"), LibraryStart), Token);
        await bed.Library.Duplicates.ReconcileAsync(10, LibraryStart, Token);
        var group = Assert.Single(await bed.Library.Duplicates.GetGroupsAsync(DuplicateGroupState.Open, 0, 10, Token));

        var resolved = await bed.Sender.Send(
            new ResolveDuplicateGroupCommand(group.Id, raw.Id, new DuplicateResolutionOptions(MergeMetadata: true, RemoveFromLibrary: true, MoveToTrash: false)),
            Token);

        Assert.Equal(ResolveDuplicateGroupStatus.Resolved, resolved.Status);
        Assert.Equal(["sea"], await TagsAsync(jpeg));
        Assert.Empty(await TagsAsync(raw));

        await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Empty(await TagsAsync(jpeg));
        Assert.Equal(["sea"], await TagsAsync(copy));
    }

    private static DateTimeOffset LibraryStart => DataAccess.LibraryTestBed.Start;

    private async Task<IEnumerable<string>> TagsAsync(MediaItem item) =>
        (await bed.Library.Metadata.GetAsync(item.Id, Token)).Tags.Select(tag => tag.Tag.Value);

    private void Write(string relativePath, byte[] content)
    {
        var path = Path.Combine(bed.Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    private async Task<(MediaItem Raw, MediaItem Jpeg)> ImportPairAsync()
    {
        Write("IMG_1.CR2", Raw);
        Write("IMG_1.jpg", RawSamples.Jpeg(1200, 800));
        await ImportAndPairAsync();
        var raw = await ItemAsync("IMG_1.CR2");
        var jpeg = await ItemAsync("IMG_1.jpg");
        Assert.Equal(jpeg.Id, (await bed.Library.Pairs.GetMainItemsAsync([raw.Id], Token))[raw.Id]);
        return (raw, jpeg);
    }

    private async Task ImportAndPairAsync()
    {
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
        await PairAsync();
    }

    private Task PairAsync() => bed.Get<ItemPairUpdater>().UpdateAsync(bed.Library, Token);

    private async Task<MediaItem> ItemAsync(string path) => Assert.Single(await bed.ItemsAsync(), item => item.Path.Value == path);
}

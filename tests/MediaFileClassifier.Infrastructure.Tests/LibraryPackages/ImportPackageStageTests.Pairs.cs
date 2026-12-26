using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using MediaFileClassifier.UseCases.LibraryPackages.UndoImport;
using MediaFileClassifier.UseCases.Pairs;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// A real import into a library where the matched file is a RAW file hidden behind its picture (MFC-675).
/// </summary>
public sealed partial class ImportPackageStageTests
{
    [Fact]
    public async Task Import_IntoAHiddenRaw_LandsOnItsPicture_AndUndoRevertsIt()
    {
        await FavoriteInPackageAsync("album/beach.jpg");
        var picture = await HideBehindAPictureAsync(Target("beach"));

        var id = (await ImportAsync()).Id;

        Assert.True((await Library.Items.GetAsync(picture.Id, Token))!.IsFavorite);
        await using var app = await OpenInAppAsync();
        Assert.Equal(UndoImportOutcome.Done, (await app.UndoAsync(id)).Outcome);
        Assert.False(await app.IsFavoriteAsync(picture.Id));
        Assert.Equal(picture.Id, (await app.Library.Pairs.GetMainItemsAsync([Target("beach").Id], Token))[Target("beach").Id]);
    }

    [Fact]
    public async Task Import_WithARowForBothFiles_AddsWhatThePictureMisses_WithoutConflicts()
    {
        await ConflictOnFavoriteInPackageAsync("beach.jpg");
        var picture = (await Library.Items.GetAsync(Target("fp").Id, Token))!;
        picture.Relocate(picture.FolderId, RelativePath.From("Photos/album/beach.jpeg"));
        await Library.Items.UpdateAsync(picture, Token);
        await HideBehindAsync(Target("beach"), picture);

        await ImportAsync();

        Assert.True((await Library.Items.GetAsync(picture.Id, Token))!.IsFavorite);
        Assert.Empty(await Library.ImportReport.GetConflictsAsync(Token));
        Assert.False((await Library.Items.GetAsync(Target("beach").Id, Token))!.IsFavorite);
    }

    [Fact]
    public async Task Resolve_AfterTheMatchedFileGotItsPicture_LandsOnThePicture()
    {
        await FavoriteInPackageAsync("album/name.jpg");
        await ConflictOnFavoriteInPackageAsync("beach.jpg");
        await RunAsync();
        var named = await HideBehindAPictureAsync(Target("name"));
        var beach = await HideBehindAPictureAsync(Target("beach"));

        await MergeAsync(("name.jpg", "name"));
        var conflict = Assert.Single(await Library.ImportReport.GetConflictsAsync(Token));
        await Resolver().Handle(new ResolvePackageConflictsCommand([conflict.Id], PackageConflictDecision.TakeIncoming), Token);

        Assert.True((await Library.Items.GetAsync(named.Id, Token))!.IsFavorite);
        Assert.True((await Library.Items.GetAsync(beach.Id, Token))!.IsFavorite);
    }

    [Fact]
    public async Task Resolve_FileGetsItsPictureWhileEarlierPartsMerge_LandsOnThePicture()
    {
        await ImportFavoritesAsync();
        MediaItem? picture = null;

        var result = await Resolver(partSize: 1).Handle(
            MergeNameAndLook(progress =>
            {
                if (progress.Done == 1)
                {
                    picture = Task.Run(() => HideBehindAPictureAsync(Target("look")), Token).GetAwaiter().GetResult();
                }
            }),
            Token);

        Assert.Equal((PackageResolveOutcome.Done, 2), (result.Outcome, result.MergedCount));
        Assert.True((await Library.Items.GetAsync(picture!.Id, Token))!.IsFavorite);
        Assert.False(await IsFavoriteAsync("look"));
        var entry = Assert.Single(await Library.ImportReport.GetItemsAsync([Package("look.jpg")], Token));
        Assert.True(entry.Matches.Single(match => match.ItemId == Target("look").Id).Changes.HasFlag(PackageItemChangeKinds.Favorite));
    }

    private async Task<MediaItem> HideBehindAPictureAsync(MediaItem raw)
    {
        var picture = ImportTestSet.Item(raw.FolderId, Path.ChangeExtension(raw.Path.Value, ".jpeg"), 4242, content: 4242);
        await Library.Items.AddRangeAsync([picture], Token);
        await HideBehindAsync(raw, picture);
        return picture;
    }

    private async Task HideBehindAsync(MediaItem raw, MediaItem picture)
    {
        await Library.Items.ReplaceTechnicalMetadataAsync(new TechnicalMetadata { ItemId = raw.Id, ExtractedAt = LibraryTestBed.Start, ContainerFormat = RawPairing.RawFormat }, Token);
        await Library.Items.ReplaceTechnicalMetadataAsync(new TechnicalMetadata { ItemId = picture.Id, ExtractedAt = LibraryTestBed.Start, ContainerFormat = RawPairing.JpegFormat }, Token);
        using var updater = new ItemPairUpdater(publisher, set.Target.Clock);
        await updater.UpdateAsync(Library, [], Token);
        Assert.Equal(picture.Id, (await Library.Pairs.GetMainItemsAsync([raw.Id], Token))[raw.Id]);
    }
}

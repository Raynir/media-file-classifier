#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.UseCases.Review.GetReviewTiles;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// The review grid's tiles, pages and selection (E08-S04-T01) with real library storage in a temporary folder.
/// </summary>
public sealed class ReviewGridViewModelTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(configure: services => services.AddSingleton<Infrastructure.Abstractions.Jobs.IJobProgress>(new FakeJobProgress()));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ReviewGridViewModel Grid => app.Services.GetRequiredService<ReviewGridViewModel>();

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    [Fact]
    public async Task Open_ShowsTheQueueAsTiles_InQueueOrder_WithTheAiTitleAndTags()
    {
        var items = await ReviewTestLibrary.CreateAsync(app, 3);

        await Grid.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst);

        Assert.Equal(items.Select(item => item.Id), Grid.Tiles.Select(tile => tile.Id));
        var first = Grid.Tiles[0];
        Assert.Equal("Dog", first.Title);
        Assert.False(first.IsTitleMuted);
        Assert.Equal(["dog"], first.VisibleTags.Select(tag => tag.Value));
        Assert.True(first.VisibleTags[0].IsAi);
        Assert.False(first.HasNoTags);
        Assert.Equal("Page 1 of 1", Grid.PageText);
        Assert.Equal("Items 1–3 of 3", Grid.ItemsText);
        Assert.False(Grid.CanGoNext);
    }

    [Fact]
    public async Task Tile_WithManyTags_ShowsThreeAndCountsTheRest_AndWithoutAnyShowsNoTags()
    {
        await ReviewTestLibrary.CreateAsync(app, 1);
        var summary = new MediaItemSummary(
            Id<MediaItem>.New(), "IMG_0415.jpg", "jpg", MediaType.Video, 1, DateTimeOffset.UtcNow, MediaItemStatus.Indexed, null, null, false);
        var tags = Enumerable.Range(1, 5).Select(number => new ReviewTileTag($"tag{number}", IsAi: number > 2)).ToList();
        var loader = app.Services.GetRequiredService<ThumbnailLoader>();
        var localizer = app.Services.GetRequiredService<Localizer>();
        var position = new ReviewQueuePosition(summary.Id, DateTimeOffset.UtcNow);

        var many = new ReviewTileViewModel(new ReviewTileData(summary, null, false, "A dog on a beach", tags, "clip"), position, null, loader, localizer, 200);
        var none = new ReviewTileViewModel(new ReviewTileData(summary, "Night city", true, null, [], null), position, null, loader, localizer, 200);

        Assert.Equal(["tag1", "tag2", "tag3"], many.VisibleTags.Select(tag => tag.Value));
        Assert.Equal("+2", many.MoreText);
        Assert.Equal("IMG_0415.jpg", many.Title);
        Assert.True(many.IsTitleMuted);
        Assert.True(many.IsVideo);
        Assert.Contains("tag5", many.ToolTipText, StringComparison.Ordinal);
        Assert.Contains("A dog on a beach", many.ToolTipText, StringComparison.Ordinal);
        Assert.Contains("clip", many.ToolTipText, StringComparison.Ordinal);
        Assert.Null(none.MoreText);
        Assert.True(none.HasNoTags);
        Assert.Equal("Night city", none.Title);
    }

    [Fact]
    public async Task Tile_OfAnOfflineItem_IsOffline_AndSaysWhy()
    {
        await ReviewTestLibrary.CreateAsync(app, 1);
        var summary = new MediaItemSummary(
            Id<MediaItem>.New(), "a.jpg", "jpg", MediaType.Image, 1, DateTimeOffset.UtcNow, MediaItemStatus.Indexed, null, null, false, IsFolderOffline: true);
        var tile = new ReviewTileViewModel(
            new ReviewTileData(summary, null, false, null, [], null),
            new ReviewQueuePosition(summary.Id, DateTimeOffset.UtcNow),
            null,
            app.Services.GetRequiredService<ThumbnailLoader>(),
            app.Services.GetRequiredService<Localizer>(),
            200);

        Assert.True(tile.IsOffline);
        Assert.Equal("Offline items can't be accepted", tile.OfflineReason);
    }

    [Fact]
    public async Task Pages_AreSnapshotsOfTheNextItems_AndNextAndPreviousWalkThem()
    {
        var items = await ReviewTestLibrary.CreateAsync(app, 5);
        await Grid.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst);

        Grid.PageSize = 2;
        await TestWait.UntilAsync(() => Grid is { IsLoading: false } && Grid.Tiles.Count == 2, () => "Grid is { IsLoading: false } && Grid.Tiles.Count == 2");
        Assert.Equal("Page 1 of 3", Grid.PageText);
        Assert.False(Grid.CanGoPrevious);
        Assert.True(Grid.CanGoNext);

        await Grid.NextPageCommand.ExecuteAsync(null);

        Assert.Equal(items.Skip(2).Take(2).Select(item => item.Id), Grid.Tiles.Select(tile => tile.Id));
        Assert.Equal("Page 2 of 3", Grid.PageText);
        Assert.Equal("Items 3–4 of 5", Grid.ItemsText);

        await Grid.NextPageCommand.ExecuteAsync(null);

        Assert.Equal([items[4].Id], Grid.Tiles.Select(tile => tile.Id));
        Assert.False(Grid.CanGoNext);

        await Grid.PreviousPageCommand.ExecuteAsync(null);

        Assert.Equal(items.Skip(2).Take(2).Select(item => item.Id), Grid.Tiles.Select(tile => tile.Id));
    }

    [Fact]
    public async Task PageSizeAndTileSize_AreRemembered_PerLibrary()
    {
        await ReviewTestLibrary.CreateAsync(app, 2);
        await Grid.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst);
        Assert.Equal(100, Grid.PageSize);
        Assert.Equal(200, Grid.TileSize);

        Grid.PageSize = 50;
        Grid.TileSize = 240;
        await TestWait.UntilAsync(() => Library.Library.Settings is { ReviewPageSize: 50, ReviewTileSize: 240 }, () => "Library.Library.Settings is { ReviewPageSize: 50, ReviewTileSize: 240 }");
        Grid.Deactivate();
        Grid.PageSize = 100;
        Grid.TileSize = 160;
        await Grid.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst);

        Assert.Equal(50, Grid.PageSize);
        Assert.Equal(240, Grid.TileSize);
    }

    [Fact]
    public async Task TileSize_SnapsToTheRange()
    {
        await ReviewTestLibrary.CreateAsync(app, 1);
        await Grid.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst);

        Grid.TileSize = 999;
        Assert.Equal(ReviewGridViewModel.MaxTileSize, Grid.TileSize);
        Grid.TileSize = 5;
        Assert.Equal(ReviewGridViewModel.MinTileSize, Grid.TileSize);
        Assert.All(Grid.Tiles, tile => Assert.Equal(ReviewGridViewModel.MinTileSize, tile.Width));
    }

    [Fact]
    public async Task Selection_FollowsClicks_CtrlClicks_ShiftClicks_AndSelectAll()
    {
        await ReviewTestLibrary.CreateAsync(app, 5);
        await Grid.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst);
        var tiles = Grid.Tiles;

        Grid.Select(tiles[1], ReviewSelectMode.Replace);
        Grid.Select(tiles[3], ReviewSelectMode.Toggle);
        Assert.Equal([tiles[1], tiles[3]], Grid.SelectedTiles);
        Assert.Equal("2 selected", Grid.SelectionText);

        Grid.Select(tiles[4], ReviewSelectMode.Range);
        Assert.Equal([tiles[3], tiles[4]], Grid.SelectedTiles);

        Grid.Select(tiles[0], ReviewSelectMode.Replace);
        Grid.Select(tiles[2], ReviewSelectMode.Range);
        Assert.Equal(3, Grid.SelectedCount);

        Grid.SelectAll();
        Assert.Equal(5, Grid.SelectedCount);
        Grid.ClearSelectionCommand.Execute(null);
        Assert.False(Grid.HasSelection);
    }

    [Fact]
    public async Task Focus_MovesWithTheArrowKeysAndStaysOnThePage_AndSpaceTogglesIt()
    {
        await ReviewTestLibrary.CreateAsync(app, 3);
        await Grid.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst);

        Grid.MoveFocus(1);
        Grid.MoveFocus(1);
        Grid.MoveFocus(10);
        Assert.Same(Grid.Tiles[2], Grid.FocusedTile);
        Assert.True(Grid.Tiles[2].IsFocused);
        Assert.False(Grid.Tiles[0].IsFocused);

        Grid.ToggleFocused();

        Assert.True(Grid.Tiles[2].IsSelected);
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}

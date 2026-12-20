using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Previews;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// The switch between the review grid and Single review (E08-S04-T03): Open starts Single at the item and continues
/// through the whole queue, and leaving Single brings back the page that holds the item, focused, with the selection kept.
/// </summary>
public sealed class ReviewGridSwitchTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(configure: services => services
        .AddSingleton<IPreviewDecoder, MissingFileDecoder>()
        .AddSingleton<Infrastructure.Abstractions.Jobs.IJobProgress>(new FakeJobProgress()));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ReviewGridViewModel Grid => app.Services.GetRequiredService<ReviewGridViewModel>();

    private SingleReviewViewModel Review => app.Services.GetRequiredService<SingleReviewViewModel>();

    private BrowserPages Pages => app.Services.GetRequiredService<BrowserPages>();

    [Fact]
    public async Task Open_StartsSingleAtTheTile_AndContinuesThroughTheWholeQueue_NotJustThePage()
    {
        await OnOneThreadAsync(async () =>
        {
            var items = await ShowGridAsync(5, pageSize: 2);

            Grid.Open(Grid.Tiles[1]);
            await TestWait.UntilAsync(() => Review.Item?.Id == items[1].Id, () => "Review.Item?.Id == items[1].Id");
            Assert.True(Pages.IsSingleReviewShown);

            await Review.AcceptCommand.ExecuteAsync(null);
            Assert.Equal(items[2].Id, Review.Item?.Id);
            await Review.AcceptCommand.ExecuteAsync(null);
            Assert.Equal(items[3].Id, Review.Item?.Id);
        });
    }

    [Fact]
    public async Task Open_AtTheFirstTile_StartsAtTheTopOfTheQueue()
    {
        await OnOneThreadAsync(async () =>
        {
            var items = await ShowGridAsync(3);

            Assert.True(Grid.OpenSelected());

            await TestWait.UntilAsync(() => Review.Item?.Id == items[0].Id, () => "Review.Item?.Id == items[0].Id");
        });
    }

    [Fact]
    public async Task OpenSelected_UsesTheFirstSelectedTile_ElseTheFocusedOne()
    {
        await OnOneThreadAsync(async () =>
        {
            var items = await ShowGridAsync(4);
            Grid.Select(Grid.Tiles[2], ReviewSelectMode.Replace);
            Grid.Select(Grid.Tiles[3], ReviewSelectMode.Toggle);

            Grid.OpenSelected();

            await TestWait.UntilAsync(() => Review.Item?.Id == items[2].Id, () => "Review.Item?.Id == items[2].Id");
        });
    }

    [Fact]
    public async Task LeavingSingle_ShowsThePageThatHoldsTheItem_FocusedAndScrolledTo_WithThePageSizeKept()
    {
        await OnOneThreadAsync(async () =>
        {
            var items = await ShowGridAsync(5, pageSize: 2);
            Grid.Open(Grid.Tiles[0]);
            await TestWait.UntilAsync(() => Review.Item?.Id == items[0].Id, () => "Review.Item?.Id == items[0].Id");
            await Review.SkipCommand.ExecuteAsync(null);
            await Review.SkipCommand.ExecuteAsync(null);
            await Review.SkipCommand.ExecuteAsync(null);
            Assert.Equal(items[3].Id, Review.Item?.Id);

            await Review.LeaveAsync();

            // The grid shows the page and then focuses the tile: wait until it has settled, not only for the focus.
            await TestWait.UntilAsync(
                () => Grid is { IsLoading: false, PageIndex: 1, FocusedTile.IsFocused: true } && Grid.FocusedTile.Id == items[3].Id && Grid.Tiles.Select(tile => tile.Id).SequenceEqual([items[2].Id, items[3].Id]),
                () => $"page 1 loaded with item 3 focused; page {Grid.PageIndex}, loading {Grid.IsLoading}, focused {Grid.FocusedTile?.Id}");
            Assert.Equal(1, Grid.PageIndex);
            Assert.Equal(2, Grid.PageSize);
            Assert.Equal([items[2].Id, items[3].Id], Grid.Tiles.Select(tile => tile.Id));
            Assert.True(Grid.FocusedTile!.IsFocused);
        });
    }

    [Fact]
    public async Task LeavingSingle_AfterTheItemWasDecided_FocusesTheNextOne_AndKeepsTheSelection()
    {
        await OnOneThreadAsync(async () =>
        {
            var items = await ShowGridAsync(5);
            Grid.Select(Grid.Tiles[4], ReviewSelectMode.Replace);
            Grid.Open(Grid.Tiles[0]);
            await TestWait.UntilAsync(() => Review.Item?.Id == items[0].Id, () => "Review.Item?.Id == items[0].Id");
            await Review.AcceptCommand.ExecuteAsync(null);
            await Review.AcceptCommand.ExecuteAsync(null);
            await Review.AcceptCommand.ExecuteAsync(null);
            Assert.Equal(items[3].Id, Review.Item?.Id);

            await Review.LeaveAsync();

            await TestWait.UntilAsync(
                () => Grid is { IsLoading: false } && Grid.FocusedTile?.Id == items[3].Id && Grid.Tiles.Select(tile => tile.Id).SequenceEqual([items[3].Id, items[4].Id]),
                () => $"the grid settled with item 3 focused; loading {Grid.IsLoading}, focused {Grid.FocusedTile?.Id}");
            Assert.Equal([items[3].Id, items[4].Id], Grid.Tiles.Select(tile => tile.Id));
            Assert.Equal([items[4].Id], Grid.SelectedTiles.Select(tile => tile.Id));
        });
    }

    [Fact]
    public async Task ShowAround_WhenTheItemWasTheLastOneDecided_KeepsThePageWithoutFocus()
    {
        await OnOneThreadAsync(async () =>
        {
            var items = await ShowGridAsync(2);
            Grid.Open(Grid.Tiles[0]);
            await TestWait.UntilAsync(() => Review.Item?.Id == items[0].Id, () => "Review.Item?.Id == items[0].Id");
            await Review.AcceptCommand.ExecuteAsync(null);
            await Review.AcceptCommand.ExecuteAsync(null);
            await TestWait.UntilAsync(() => Review.IsEnded, () => "Review.IsEnded");

            await Review.LeaveAsync();

            await TestWait.UntilAsync(() => Grid is { IsPageDone: true }, () => "Grid is { IsPageDone: true }");
            Assert.Empty(Grid.Tiles);
        });
    }

    [Fact]
    public async Task GKey_SwitchesTheGridToSingle_AndBackToTheGrid()
    {
        await OnOneThreadAsync(async () =>
        {
            var items = await ShowGridAsync(2);
            var commands = app.Services.GetRequiredService<CommandRegistry>();
            var key = commands[SingleReviewCommands.Grid];
            Assert.True(key.IsApplicable);

            await key.ExecuteAsync();
            await TestWait.UntilAsync(() => Review.Item?.Id == items[0].Id, () => "Review.Item?.Id == items[0].Id");
            Assert.True(key.IsApplicable);
            await key.ExecuteAsync();

            await TestWait.UntilAsync(() => !Pages.IsSingleReviewShown && Grid.FocusedTile?.Id == items[0].Id, () => "!Pages.IsSingleReviewShown && Grid.FocusedTile?.Id == items[0].Id");
        });
    }

    [Fact]
    public async Task GridAndSingle_ShareOneUndoStack_SoEachSeesAndUndoesTheOthersLastAction()
    {
        // The app runs the editor's load and its change-notice merge on the UI thread, one after the other. Headless they'd
        // resume on pool threads and could rewrite the tags at once (MFC-1098), so run the body on one thread.
        await SingleThreadedContext.RunAsync(async () =>
        {
            var items = await ShowGridAsync(3);
            Assert.Same(app.Services.GetRequiredService<ReviewUndoStack>(), app.Services.GetRequiredService<ReviewUndoStack>());
            Grid.Select(Grid.Tiles[0], ReviewSelectMode.Replace);
            await Grid.AcceptCommand.ExecuteAsync(null);
            Assert.Equal("Accepted 1", Grid.UndoText);

            // Single review takes back what the grid did: the stack holds the grid's entry for it.
            Grid.Open(Grid.Tiles[0]);
            await TestWait.UntilAsync(() => Review.Item?.Id == items[1].Id, () => "Review.Item?.Id == items[1].Id");

            // Each step skips itself while Single review is still busy (a key held down must not act on the item being
            // left), so wait until it can run instead of assuming it can (MFC-1113).
            await TestWait.UntilAsync(() => Review.AcceptCommand.CanExecute(null), () => "Review.AcceptCommand.CanExecute(null)");
            await Review.AcceptCommand.ExecuteAsync(null);
            await TestWait.UntilAsync(() => Review.UndoCommand.CanExecute(null), () => "Review.UndoCommand.CanExecute(null)");
            await Review.UndoCommand.ExecuteAsync(null);
            await TestWait.UntilAsync(() => Review.UndoText is null && !Review.IsBusy, () => "Review.UndoText is null && !Review.IsBusy");
            await Review.LeaveAsync();
            await TestWait.UntilAsync(() => Grid.FocusedTile?.Id == items[1].Id, () => "Grid.FocusedTile?.Id == items[1].Id");

            // The grid's undo then takes back the grid's own accept, which Single's undo left on the stack.
            Assert.Equal("Accepted 1", Grid.UndoText);
            await TestWait.UntilAsync(() => Grid.UndoCommand.CanExecute(null), () => "Grid.UndoCommand.CanExecute(null)");
            await Grid.UndoCommand.ExecuteAsync(null);
            await TestWait.UntilAsync(() => Grid.Tiles.Select(tile => tile.Id).SequenceEqual(items.Select(item => item.Id)), () => "Grid.Tiles.Select(tile => tile.Id).SequenceEqual(items.Select(item => item.Id))");
            Assert.Null(Grid.UndoText);
        });
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();

    // Single review and the grid continue on the thread they started on, as on the app's UI thread. Headless, the read
    // of the next queue items would answer on a pool thread while a step changes the same queue, and could put back an
    // item that was already shown (MFC-1180).
    private static Task OnOneThreadAsync(Func<Task> body) => SingleThreadedContext.RunAsync(body);

    private async Task<IReadOnlyList<MediaItem>> ShowGridAsync(int count, int? pageSize = null)
    {
        var items = await ReviewTestLibrary.CreateAsync(app, count);
        var page = app.Services.GetRequiredService<ReviewPageViewModel>();
        Pages.ShowReview();
        await TestWait.UntilAsync(() => Grid is { IsActive: true, IsLoading: false } && Grid.Tiles.Count == count, () => "Grid is { IsActive: true, IsLoading: false } && Grid.Tiles.Count == count");
        Assert.NotNull(page.Grid);
        if (pageSize is { } size)
        {
            Grid.PageSize = size;
            await TestWait.UntilAsync(() => Grid is { IsLoading: false } && Grid.Tiles.Count == Math.Min(size, count), () => "Grid is { IsLoading: false } && Grid.Tiles.Count == Math.Min(size, count)");
        }

        return items;
    }

    private sealed class MissingFileDecoder : IPreviewDecoder
    {
        public Task<DecodedImage> DecodeAsync(MediaContent content, int? maxLongestEdge, CancellationToken cancellationToken) =>
            throw new FileNotFoundException("The file is not there.");
    }
}

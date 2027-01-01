using Avalonia.Threading;
using MediaFileClassifier.Ui.Dashboard;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.Tests.Dashboard;

/// <summary>
/// The dashboard's framework (E15-S05-T01): what a contributor adds is loaded while the page is visible, at a limited
/// rate, and each element fails alone.
/// </summary>
public sealed class DashboardViewModelTests
{
    private const string Key = "Dashboard_Items";

    private readonly DashboardTestBed.Source<TileFigures> tile = new() { Figures = new TileFigures("8") };
    private readonly DashboardTestBed.Source<AttentionFigures> warning = new();
    private readonly DashboardTestBed.Source<AttentionFigures> provider = new();

    [Fact]
    public Task Elements_ShowInTheirOrder_WhateverTheOrderOfRegistration() => TestApp.RunAsync(() =>
    {
        using var bed = new DashboardTestBed(dashboard =>
        {
            dashboard.Add(Tile("b", 200, tile));
            dashboard.Add(Tile("a", 100, tile));
            dashboard.Add(Row("late", 20, warning));
            dashboard.Add(Row("early", 10, provider));
            dashboard.Add(Part("end", DashboardPlace.End));
            dashboard.Add(Part("middle", DashboardPlace.Middle));
        });
        warning.Figures = new AttentionFigures("late");
        provider.Figures = new AttentionFigures("early");

        bed.Show();

        Assert.Equal(["a", "b"], bed.Model.Tiles.Select(shown => shown.Id));
        Assert.Equal(["early", "late"], bed.Model.AttentionRows.Select(shown => shown.Id));
        Assert.Equal("middle", Assert.Single(bed.Model.MiddleParts).Id);
        Assert.Equal("end", Assert.Single(bed.Model.EndParts).Id);
        Assert.Equal("Family", bed.Model.LibraryName);
        Assert.True(bed.Model.IsContentShown);
    });

    [Fact]
    public Task TwoElementsWithTheSameId_AreRefused() => TestApp.RunAsync(() =>
        Assert.Throws<InvalidOperationException>(() => new DashboardTestBed(dashboard =>
        {
            dashboard.Add(Tile("a", 100, tile));
            dashboard.Add(Row("a", 100, warning));
        })));

    [Fact]
    public Task Changes_LoadAtMostOnceASecond() => TestApp.RunAsync(() =>
    {
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Tile("a", 100, tile)));
        bed.Show();
        Assert.Equal(1, tile.Reads);

        tile.Figures = new TileFigures("9");
        for (var i = 0; i < 5; i++)
        {
            bed.ChangeItems();
            bed.Advance(100);
        }

        Assert.Equal(1, tile.Reads);
        bed.Advance(500);
        Assert.Equal(2, tile.Reads);
        Assert.Equal("9", bed.Model.Tiles[0].Value);

        // After a quiet time, a change shows at once.
        bed.Advance(5000);
        bed.ChangeItems();
        Assert.Equal(3, tile.Reads);
    });

    [Fact]
    public Task AChangeDuringALoad_LoadsOnceMore() => TestApp.RunAsync(() =>
    {
        tile.Gate = new TaskCompletionSource();
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Tile("a", 100, tile)));
        bed.Show();
        bed.ChangeItems();
        bed.ChangeItems();
        bed.Advance(3000);
        Assert.Equal(1, tile.Reads);

        var gate = tile.Gate;
        tile.Gate = null;
        gate.SetResult();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, tile.Reads);
    });

    [Fact]
    public Task AnElement_CanFollowItsOwnSourceAndATimeInstead() => TestApp.RunAsync(() =>
    {
        Action? ask = null;
        var isFollowing = false;
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(new DashboardTile("a", Key, 1, tile.LoadAsync, () => { }, "Dashboard_Opens_All")
        {
            FollowsItems = false,
            Every = TimeSpan.FromMinutes(5),
            Follow = request =>
            {
                ask = request;
                isFollowing = true;
                return new EventFollow(_ => { }, _ => isFollowing = false, request);
            },
        }));
        bed.Show();
        Assert.True(isFollowing);

        bed.Advance(10_000);
        bed.ChangeItems();
        Assert.Equal(1, tile.Reads);
        ask!();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, tile.Reads);
        bed.Advance(299_000);
        Assert.Equal(2, tile.Reads);
        bed.Advance(1000);
        Assert.Equal(3, tile.Reads);

        bed.Model.Deactivate();
        Assert.False(isFollowing);
    });

    [Fact]
    public Task AFailure_StaysOnItsTile_AndTryAgainLoadsIt() => TestApp.RunAsync(() =>
    {
        var broken = new DashboardTestBed.Source<TileFigures> { Error = new InvalidOperationException("broken") };
        using var bed = new DashboardTestBed(dashboard =>
        {
            dashboard.Add(Tile("a", 100, broken));
            dashboard.Add(Tile("b", 200, tile));
        });
        bed.Show();

        Assert.True(bed.Model.Tiles[0].HasFailed);
        Assert.Equal("8", bed.Model.Tiles[1].Value);

        broken.Error = null;
        broken.Figures = new TileFigures("3");
        bed.Model.Tiles[0].TryAgainCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(bed.Model.Tiles[0].HasFailed);
        Assert.Equal("3", bed.Model.Tiles[0].Value);
    });

    [Fact]
    public Task AFailedRow_ShowsItsTitle() => TestApp.RunAsync(() =>
    {
        warning.Error = new InvalidOperationException("broken");
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Row("a", 100, warning)));
        bed.Show();

        var row = Assert.Single(bed.Model.AttentionRows);
        Assert.Equal("Items", row.Text);
        Assert.False(bed.Model.NothingNeedsAttention);
    });

    [Fact]
    public Task HiddenInAnyWay_NothingIsRead_AndItCatchesUpAfterwards() => TestApp.RunAsync(() =>
    {
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Tile("a", 100, tile)));
        bed.Show();

        // A comparison covers the page.
        bed.Regions.Browser = new Other();
        bed.ChangeItems();
        bed.Advance(5000);
        Assert.False(bed.Items.IsFollowed);
        Assert.Equal(1, tile.Reads);
        Assert.Equal("8", bed.Model.Tiles[0].Value);

        bed.Regions.Browser = bed.Model;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, tile.Reads);

        // The window is minimised.
        bed.Model.IsWindowVisible = false;
        bed.ChangeItems();
        bed.Advance(5000);
        Assert.Equal(2, tile.Reads);
        bed.Model.IsWindowVisible = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, tile.Reads);
    });

    [Fact]
    public Task Leaving_CancelsTheLoad_AndForgetsTheFigures() => TestApp.RunAsync(() =>
    {
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Tile("a", 100, tile)));
        bed.Show();
        tile.Gate = new TaskCompletionSource();
        bed.Advance(2000);
        bed.ChangeItems();
        Assert.Equal(2, tile.Reads);

        bed.Model.Deactivate();
        tile.Gate.SetResult();
        Dispatcher.UIThread.RunJobs();

        Assert.True(tile.LastToken.IsCancellationRequested);
        Assert.Equal(string.Empty, bed.Model.Tiles[0].Value);
        Assert.False(bed.Items.IsFollowed);
        Assert.False(bed.Folders.IsFollowed);
        Assert.Equal(0, bed.Clock.ActiveTimerCount);
    });

    [Fact]
    public Task ASlowFirstLoad_ShowsPlaceholdersAfter200Milliseconds() => TestApp.RunAsync(() =>
    {
        tile.Gate = new TaskCompletionSource();
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Tile("a", 100, tile)));
        bed.Show();
        bed.Advance(199);
        Assert.Equal(string.Empty, bed.Model.Tiles[0].Value);

        bed.Advance(1);
        Assert.Equal("–", bed.Model.Tiles[0].Value);

        tile.Gate.SetResult();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("8", bed.Model.Tiles[0].Value);
    });

    [Fact]
    public Task ALibraryWithoutFolders_OffersToAddOne_UntilItHasOne() => TestApp.RunAsync(() =>
    {
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Tile("a", 100, tile)));
        bed.Sender.Folders = 0;
        bed.Show();
        Assert.True(bed.Model.IsEmpty);
        Assert.False(bed.Model.IsContentShown);

        bed.Sender.Folders = 1;
        bed.Folders.Raise();
        Dispatcher.UIThread.RunJobs();
        bed.Advance(1000);

        Assert.False(bed.Model.IsEmpty);
        Assert.True(bed.Model.IsContentShown);
    });

    [Fact]
    public Task AnotherLibrary_ShowsItsOwnFigures_AndNoneWhenItCloses() => TestApp.RunAsync(async () =>
    {
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Tile("a", 100, tile)));
        bed.Show();
        var old = bed.Items;

        tile.Figures = new TileFigures("2");
        await bed.Session.SetCurrentAsync(DashboardTestBed.NewLibrary("Work"));
        Assert.Equal("Work", bed.Model.LibraryName);
        Assert.Equal("2", bed.Model.Tiles[0].Value);
        Assert.False(old.IsFollowed);

        await bed.Session.SetCurrentAsync(null);
        Assert.Equal(string.Empty, bed.Model.Tiles[0].Value);
        Assert.False(bed.Model.IsContentShown);
    });

    [Fact]
    public Task Rows_ComeAndGoInPlace() => TestApp.RunAsync(() =>
    {
        provider.Figures = new AttentionFigures("provider");
        using var bed = new DashboardTestBed(dashboard =>
        {
            dashboard.Add(Row("warning", 10, warning));
            dashboard.Add(Row("provider", 20, provider));
        });
        bed.Show();
        var kept = Assert.Single(bed.Model.AttentionRows);

        warning.Figures = new AttentionFigures("warning");
        bed.Advance(1000);
        bed.ChangeItems();
        Assert.Equal(["warning", "provider"], bed.Model.AttentionRows.Select(row => row.Text));
        Assert.Same(kept, bed.Model.AttentionRows[1]);

        warning.Figures = null;
        provider.Figures = null;
        bed.Advance(1000);
        bed.ChangeItems();
        Assert.Empty(bed.Model.AttentionRows);
        Assert.True(bed.Model.NothingNeedsAttention);
        Assert.True(bed.Model.IsAttentionShown);
    });

    [Fact]
    public Task TheFirstImport_HidesTheRowsThatSayLittleYet_UntilItEnds() => TestApp.RunAsync(() =>
    {
        warning.Figures = new AttentionFigures("warning");
        using var bed = new DashboardTestBed(dashboard =>
        {
            dashboard.Add(Row("warning", 10, warning));
            dashboard.Add(Row("provider", 20, provider, duringFirstImport: true));
        });
        bed.Sender.FinishedImports = 0;
        bed.RunImport(isRunning: true);
        bed.Show();
        Assert.Empty(bed.Model.AttentionRows);
        Assert.False(bed.Model.IsAttentionShown);

        provider.Figures = new AttentionFigures("provider");
        bed.Advance(1000);
        bed.ChangeItems();
        Assert.Equal("provider", Assert.Single(bed.Model.AttentionRows).Id);

        bed.Sender.FinishedImports = 1;
        bed.RunImport(isRunning: false);
        bed.Advance(1000);
        Assert.Equal(["warning", "provider"], bed.Model.AttentionRows.Select(row => row.Id));
    });

    [Fact]
    public Task ALaterImport_HidesNothing() => TestApp.RunAsync(() =>
    {
        warning.Figures = new AttentionFigures("warning");
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Row("warning", 10, warning)));
        bed.Show();
        bed.Advance(2000);

        bed.RunImport(isRunning: true);

        Assert.Single(bed.Model.AttentionRows);
    });

    [Fact]
    public Task APart_ShowsWhileItHasSomething_AndCanChangeItsHeading() => TestApp.RunAsync(() =>
    {
        var source = new DashboardTestBed.Source<PartFigures>();
        var opened = 0;
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(
            new DashboardPart("a", Key, 1, DashboardPlace.End, new Other(), source.LoadAsync, "Dashboard_TryAgain", () => opened++)));
        bed.Show();
        var part = bed.Model.EndParts[0];
        Assert.False(part.IsShown);
        Assert.Equal("Try again", part.Link);

        source.Figures = new PartFigures("By month");
        bed.Advance(1000);
        bed.ChangeItems();
        part.OpenLinkCommand.Execute(null);

        Assert.True(part.IsShown);
        Assert.Equal("By month", part.Heading);
        Assert.Equal(1, opened);
    });

    [Fact]
    public Task ATile_KeepsItsLines_AndNamesEverythingItSays() => TestApp.RunAsync(() =>
    {
        var opened = string.Empty;
        tile.Figures = Figures(images: 4, videos: 1, () => opened = "images");
        using var bed = new DashboardTestBed(dashboard => dashboard.Add(Tile("a", 100, tile)));
        bed.Show();
        var shown = bed.Model.Tiles[0];
        var line = shown.Lines[0];
        Assert.Equal("Items: 5. 4 images, 1 videos. Opens all media.", shown.AccessibleName);
        Assert.Equal(2, shown.Bar.Count);

        tile.Figures = Figures(images: 6, videos: 0, () => opened = "six");
        bed.Advance(1000);
        bed.ChangeItems();

        Assert.Same(line, shown.Lines[0]);
        Assert.Equal("6 images", line.Text);
        line.OpenCommand.Execute(null);
        Assert.Equal("six", opened);

        // One media type needs no bar.
        Assert.False(shown.HasBar);
    });

    private static TileFigures Figures(int images, int videos, Action open) => new($"{images + videos}")
    {
        Lines =
        [
            new TileLine($"{images} images", open, ChartColor.Images, images),
            new TileLine($"{videos} videos", null, ChartColor.Videos, videos),
        ],
    };

    private static DashboardTile Tile(string id, int order, DashboardTestBed.Source<TileFigures> source) =>
        new(id, Key, order, source.LoadAsync, () => { }, "Dashboard_Opens_All");

    private static AttentionRow Row(string id, int order, DashboardTestBed.Source<AttentionFigures> source, bool duringFirstImport = false) =>
        new(id, Key, order, AttentionSeverity.Warning, source.LoadAsync, () => { }, "Dashboard_Opens_List") { ShowsDuringFirstImport = duringFirstImport };

    private static DashboardPart Part(string id, DashboardPlace place) =>
        new(id, Key, 1, place, new Other(), _ => Task.FromResult<PartFigures?>(new PartFigures()));

    private sealed class Other : ViewModelBase;
}

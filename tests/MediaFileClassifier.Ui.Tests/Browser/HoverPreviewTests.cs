using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Browser.Previews;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.Views.Browser;

namespace MediaFileClassifier.Ui.Tests.Browser;

// E14-S09-T01 (MFC-496): the grid's one hover preview, with a stand-in for what it plays.
public sealed class HoverPreviewTests
{
    [Fact]
    public Task Resting_PlaysAfter500Milliseconds_UnderTheTilesBadges() => TestApp.RunAsync(() =>
    {
        var h = new Harness();

        h.Hover(1);
        h.Advance(499);
        Assert.Empty(h.Previews.Loads);

        h.Advance(1);
        var preview = h.Previews.Finish();

        Assert.Same(preview, h.Controller.Preview);
        Assert.Equal(1, h.Controller.Tile!.Index);
        var panel = Assert.IsType<Panel>(preview.View.Parent);
        Assert.Equal("TileImage", panel.Name);
        Assert.Same(h.Controller.Tile, panel.DataContext);
        Assert.Equal(1, panel.Children.IndexOf(preview.View));
        Assert.False(preview.View.IsHitTestVisible);
    });

    [Fact]
    public Task MovingWithinTheTile_DoesNotRestartTheWait_NorThePreview() => TestApp.RunAsync(() =>
    {
        var h = new Harness();

        h.Hover(1);
        h.Advance(400);
        h.Hover(1, across: 30);
        h.Advance(100);
        var preview = h.Previews.Finish();
        h.Hover(1, across: 50);
        h.Advance(500);

        Assert.Single(h.Previews.Loads);
        Assert.Same(preview, h.Controller.Preview);
        Assert.False(preview.Disposed);
    });

    [Fact]
    public Task MovingToAnotherTile_MovesTheOnePreview() => TestApp.RunAsync(() =>
    {
        var h = new Harness();
        var first = h.Play(1);

        h.Hover(2);

        Assert.True(first.Disposed);
        Assert.Null(first.View.Parent);
        var second = h.Play(2);
        Assert.Equal(2, h.Controller.Tile!.Index);
        Assert.Single(h.Shown(), view => view == second.View);
    });

    [Theory]
    [InlineData("leave")]
    [InlineData("gap")]
    [InlineData("press")]
    [InlineData("right press")]
    [InlineData("scroll")]
    [InlineData("tile size")]
    [InlineData("rectangle")]
    [InlineData("menu")]
    [InlineData("window focus")]
    [InlineData("minimize")]
    [InlineData("hide")]
    [InlineData("viewer")]
    [InlineData("animations off")]
    [InlineData("setting off")]
    [InlineData("list view")]
    [InlineData("page left")]
    public Task Interruptions_StopThePreview_AndBringTheThumbnailBack(string interruption) => TestApp.RunAsync(() =>
    {
        var h = new Harness();
        var preview = h.Play(1);

        switch (interruption)
        {
            case "leave":
                h.MoveTo(new Point(h.Window.Width - 1, h.Window.Height + 50));
                break;
            case "gap":
                h.MoveTo(h.GapAfterTheFirstTile());
                break;
            case "press":
                h.Window.MouseDown(h.PointAt(1), MouseButton.Left);
                break;
            case "right press":
                h.Window.MouseDown(h.PointAt(1), MouseButton.Right);
                break;
            case "scroll":
                h.Window.MouseWheel(h.PointAt(1), new Vector(0, -1));
                break;
            case "tile size":
                h.Grid.TileSize += ThumbnailGridViewModel.TileSizeStep;
                break;
            case "rectangle":
                h.Window.MouseDown(h.GapAfterTheFirstTile(), MouseButton.Left);
                h.Window.MouseMove(h.PointAt(2), RawInputModifiers.LeftMouseButton);
                break;
            case "menu":
                h.Scroller.RaiseEvent(new ContextRequestedEventArgs());
                break;
            case "window focus":
                LoseWindowFocus(h.Window);
                break;
            case "minimize":
                h.Window.WindowState = WindowState.Minimized;
                break;
            case "hide":
                h.Window.Hide();
                break;
            case "viewer":
                h.Regions.Viewer = new Page();
                break;
            case "animations off":
                h.Animations.AreAnimationsEnabled = false;
                break;
            case "setting off":
                h.Settings.SetValue(BrowserSettings.HoverPreviews, false);
                break;
            case "list view":
                h.Grid.ShowList();
                break;
            default:
                h.Window.Content = null;
                break;
        }

        h.Settle();

        Assert.Null(h.Controller.Preview);
        Assert.Null(h.Controller.Tile);
        Assert.True(preview.Disposed);
        Assert.Null(preview.View.Parent);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TheTilesMovingUnderAStillPointer_LeaveNoPreviewBehind(bool playing) => TestApp.RunAsync(() =>
    {
        var h = new Harness();
        h.Hover(1);
        h.Advance(playing ? 500 : 100);
        var preview = playing ? h.Previews.Finish() : null;

        // As a banner above the grid does.
        h.View.Margin = new Thickness(0, 200, 0, 0);
        h.Render();
        h.Advance(1000);

        Assert.Null(h.Controller.Preview);
        Assert.Null(h.Controller.Tile);
        Assert.Equal(playing ? 1 : 0, h.Previews.Loads.Count);
        Assert.True(preview?.Disposed ?? true);
    });

    [Theory]
    [InlineData("animations off")]
    [InlineData("setting off")]
    [InlineData("viewer")]
    [InlineData("list view")]
    [InlineData("nothing moves")]
    [InlineData("missing file")]
    [InlineData("touch")]
    public Task NoPreviewStarts(string reason) => TestApp.RunAsync(() =>
    {
        var h = new Harness(
            status: reason == "missing file" ? MediaItemStatus.Missing : MediaItemStatus.Indexed,
            type: reason == "nothing moves" ? MediaType.Image : MediaType.AnimatedImage,
            list: reason == "list view");
        h.Animations.AreAnimationsEnabled = reason != "animations off";
        h.Regions.Viewer = reason == "viewer" ? new Page() : null;
        h.Settings.SetValue(BrowserSettings.HoverPreviews, reason != "setting off");

        if (reason == "touch")
        {
            var point = h.PointAt(1);
            using var finger = h.Window.TouchBegin(point);
            h.Window.TouchMove(finger, point + new Point(2, 0));
            h.Settle();
        }
        else
        {
            h.Hover(1);
        }

        h.Advance(1000);

        Assert.Empty(h.Previews.Loads);
    });

    [Fact]
    public Task AfterScrolling_TheWaitStartsAgain_OnlyWhenThePointerMoves() => TestApp.RunAsync(() =>
    {
        var h = new Harness();
        h.Hover(1);
        var point = h.PointAt(1);

        h.Window.MouseWheel(point, new Vector(0, -1));
        h.Settle();
        h.Advance(1000);
        h.MoveTo(point);
        h.Advance(1000);
        Assert.Empty(h.Previews.Loads);

        h.MoveTo(point + new Point(3, 0));
        h.Advance(500);

        Assert.Single(h.Previews.Loads);
    });

    [Fact]
    public Task StoppedWhileLoading_TheLoadIsCancelled_AndALateResultIsDisposed() => TestApp.RunAsync(() =>
    {
        var h = new Harness();
        h.Hover(1);
        h.Advance(500);
        var load = Assert.Single(h.Previews.Loads);

        h.Controller.Stop();
        var late = h.Previews.Finish();

        Assert.True(load.Token.IsCancellationRequested);
        Assert.True(late.Disposed);
        Assert.Null(h.Controller.Preview);
    });

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public Task AFailedLoad_LeavesTheThumbnail_AndOnlyADamagedFileIsNotTriedAgain(bool damaged, int loads) => TestApp.RunAsync(() =>
    {
        var h = new Harness();
        h.Hover(1);
        h.Advance(500);
        h.Previews.Loads[0].Result.SetException(damaged ? new InvalidDataException("damaged") : new IOException("locked"));
        h.Settle();

        h.Hover(2);
        h.Hover(1);
        h.Advance(1000);

        Assert.Null(h.Controller.Preview);
        Assert.Equal(loads, h.Previews.Loads.Count);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TheTileShowingAnotherItem_Stops_AndAReloadOfTheSameOnePlaysOn(bool another) => TestApp.RunAsync(() =>
    {
        var h = new Harness();
        var preview = h.Play(1);
        var tile = h.Controller.Tile!;
        var item = another ? FakeResultSource.Summary(h.Source.Ids[5], 5) : tile.Item! with { SizeBytes = 1 };

        tile.Show(tile.Index, item, ThumbnailSize.Small);

        Assert.Equal(another, preview.Disposed);
    });

    private static void LoseWindowFocus(Window window)
    {
        var platform = typeof(TopLevel).GetProperty("PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(window)!;
        var deactivated = (Action?)platform.GetType().GetProperty("Deactivated")!.GetValue(platform);
        deactivated!();
    }

    private sealed class Page : ViewModelBase;

    private sealed class FakePreview : IHoverPreview
    {
        public Control View { get; } = new Border();

        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    private sealed record Load(CancellationToken Token, TaskCompletionSource<IHoverPreview?> Result);

    private sealed class FakeSource : IHoverPreviewSource
    {
        public List<Load> Loads { get; } = [];

        public bool CanPreview(MediaItemSummary item) => item.MediaType == MediaType.AnimatedImage;

        public Task<IHoverPreview?> LoadAsync(MediaItemSummary item, CancellationToken cancellationToken)
        {
            // Completed by the test, on the UI thread, so the controller resumes within its next Settle.
            var result = new TaskCompletionSource<IHoverPreview?>();
            Loads.Add(new Load(cancellationToken, result));
            return result.Task;
        }

        public FakePreview Finish()
        {
            var preview = new FakePreview();
            Loads[^1].Result.SetResult(preview);
            for (var pass = 0; pass < 5; pass++)
            {
                Dispatcher.UIThread.RunJobs();
            }

            return preview;
        }
    }

    private sealed class Harness
    {
        public Harness(MediaType type = MediaType.AnimatedImage, MediaItemStatus status = MediaItemStatus.Indexed, bool list = false)
        {
            Source = new FakeResultSource(200);
            Source.Override = index => FakeResultSource.Summary(Source.Ids[index], index, status) with { MediaType = type };
            var loader = new ThumbnailLoader(new FakeBrowserSession(), new FakeThumbnailCache(), new ThumbnailBitmapCache());
            Controller = new HoverPreviewController([Previews], Regions, Clock, Animations, settings: Settings);
            Grid = new ThumbnailGridViewModel(
                Source, loader, new FakeItemOpener(), new FakeJobSystem(), new FakeTileSizeSender(), new SelectionModel(() => Source),
                clock: Clock, hoverPreviews: Controller);
            Grid.ActivateAsync().GetAwaiter().GetResult();
            if (list)
            {
                Grid.ShowList();
            }

            View = new ThumbnailGridView { DataContext = Grid };
            Window = new Window { Width = 1200, Height = 800, Content = View };
            Window.Show();
            Settle();
        }

        public ManualClock Clock { get; } = new();

        public FakeSource Previews { get; } = new();

        public ShellRegions Regions { get; } = new();

        public FakeAnimationSettings Animations { get; } = new();

        public InMemorySettingsStore Settings { get; } = new();

        public HoverPreviewController Controller { get; }

        public FakeResultSource Source { get; }

        public ThumbnailGridViewModel Grid { get; }

        public ThumbnailGridView View { get; }

        public Window Window { get; }

        public ScrollViewer Scroller => View.FindControl<ScrollViewer>("Scroller")!;

        public void Settle()
        {
            for (var pass = 0; pass < 5; pass++)
            {
                Dispatcher.UIThread.RunJobs();
            }
        }

        // Lays out and draws, after which Avalonia looks again at what is under the pointer.
        public void Render()
        {
            Settle();
            Window.CaptureRenderedFrame()?.Dispose();
            Settle();
        }

        public void Advance(int milliseconds)
        {
            Clock.Advance(milliseconds);
            Settle();
        }

        public void MoveTo(Point point)
        {
            Window.MouseMove(point);
            Settle();
        }

        public void Hover(int index, int across = 20) => MoveTo(PointAt(index, across));

        public FakePreview Play(int index)
        {
            Hover(index);
            Advance(500);
            return Previews.Finish();
        }

        public Point PointAt(int index, int across = 20)
        {
            var tile = Tiles().Single(view => ((ThumbnailTileViewModel)view.DataContext!).Index == index);
            return tile.TranslatePoint(new Point(across, 40), Window)!.Value;
        }

        public Point GapAfterTheFirstTile()
        {
            var tile = Tiles().Single(view => ((ThumbnailTileViewModel)view.DataContext!).Index == 0);
            return tile.TranslatePoint(new Point(tile.Bounds.Width + (ThumbnailGridViewModel.Gap / 2), 40), Window)!.Value;
        }

        public IEnumerable<Control> Shown() => View.GetVisualDescendants().OfType<Control>();

        private IEnumerable<Border> Tiles() => View.GetVisualDescendants().OfType<Border>()
            .Where(border => (border.Classes.Contains("ThumbnailTile") || border.Classes.Contains("ListRow")) && border.IsEffectivelyVisible && border.DataContext is ThumbnailTileViewModel);
    }
}

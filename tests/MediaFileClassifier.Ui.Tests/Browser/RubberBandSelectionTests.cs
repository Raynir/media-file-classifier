using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.StatusBar;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.Views.Browser;
using ShortcutScopes = MediaFileClassifier.Ui.Shortcuts.Shortcuts;

namespace MediaFileClassifier.Ui.Tests.Browser;

/// <summary>
/// Tests for selecting by dragging a rectangle from empty space (E14-S11), in the grid and the list.
/// </summary>
public sealed class RubberBandSelectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DragFromEmptySpace_HighlightsWhileDragging_AndSelectsOnRelease(bool list) => TestApp.RunAsync(() =>
    {
        var h = new Harness(100, list);
        var start = h.EmptyStart();
        var end = h.PointAt(3, 0.5);

        h.Press(start);
        h.Move(end);

        var touched = h.Touched(start, end);
        Assert.NotEmpty(touched);
        Assert.True(h.Grid.IsRubberBandSelecting);
        Assert.True(h.Box.IsVisible);
        Assert.Equal(0, h.Selection.Count);
        Assert.Equal(touched.Count, h.Selection.PendingCount);
        Assert.Equal(touched, h.HighlightedPositions());

        h.Release(end);

        Assert.False(h.Grid.IsRubberBandSelecting);
        Assert.False(h.Box.IsVisible);
        Assert.Null(h.Selection.PendingCount);
        Assert.Equal(touched, h.SelectedPositions());
        Assert.Equal(touched, h.HighlightedPositions());
        Assert.Equal(h.Selection.Count == 1 ? "1 selected" : $"{h.Selection.Count} selected", h.Grid.Announcement);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Touching_MatchesTheDrawnTilesAndRows(bool list) => TestApp.RunAsync(() =>
    {
        var h = new Harness(100, list);
        var views = h.ItemViews();
        Assert.NotEmpty(views);

        foreach (var (index, bounds) in views)
        {
            // One pixel inside each edge touches the item: the text strip under the picture counts.
            Assert.True(h.Grid.BlockTouching(new Rect(bounds.X + 1, bounds.Bottom - 1, 1, 0)).Contains(index), $"bottom of {index} {bounds}");
            Assert.True(h.Grid.BlockTouching(new Rect(bounds.X + 1, bounds.Y + 1, 0, 0)).Contains(index), $"top of {index} {bounds}");
            Assert.False(h.Grid.BlockTouching(new Rect(bounds.X + 1, bounds.Bottom + 1, 1, 0)).Contains(index), $"below {index} {bounds}");
            if (!list)
            {
                Assert.False(h.Grid.BlockTouching(new Rect(bounds.Right + 1, bounds.Y + 1, 1, 0)).Contains(index), $"right of {index} {bounds}");
            }
            else
            {
                Assert.False(h.Grid.BlockTouching(new Rect(h.Grid.ListColumns.TotalWidth + 1, bounds.Y + 1, 5, 0)).Contains(index));
            }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Rows_AreAsFarApartOnScreen_AsTheGridCounts(bool list) => TestApp.RunAsync(() =>
    {
        var h = new Harness(100, list);

        var tops = h.ItemViews().Select(view => view.Bounds.Y).Distinct().Order().Take(3).ToList();

        Assert.Equal([h.Grid.RowHeight, h.Grid.RowHeight], [tops[1] - tops[0], tops[2] - tops[1]]);
    });

    [Theory]
    [InlineData(false, RawInputModifiers.None)]
    [InlineData(false, RawInputModifiers.Control)]
    [InlineData(false, RawInputModifiers.Shift)]
    [InlineData(true, RawInputModifiers.Control)]
    public Task Release_ReplacesTheSelection_OrAddsWithCtrlOrShift(bool list, RawInputModifiers keys) => TestApp.RunAsync(() =>
    {
        var h = new Harness(100, list);
        const int Old = 7;
        h.Await(h.Selection.ApplyAsync(Old, SelectionGesture.Replace));
        var start = h.EmptyStart();
        var end = h.PointAt(1, 0.5);
        var touched = h.Touched(start, end);
        var add = keys != RawInputModifiers.None;

        h.Press(start, keys);
        h.Move(end, keys);
        List<int> expected = add ? [.. touched, Old] : touched;
        expected.Sort();
        Assert.Equal(expected, h.HighlightedPositions());

        h.Release(end);

        Assert.Equal(expected, h.SelectedPositions());
    });

    [Fact]
    public Task Release_GivesTheFocusToTheItemByTheEnd_AndTheAnchorToTheOneByTheStart() => TestApp.RunAsync(() =>
    {
        var h = new Harness(100);
        var start = h.PointAt(h.Grid.Columns + 2, 0.5) + new Point(100, 0);
        var end = h.PointAt(1, 0.5);

        h.Drag(start, end);

        Assert.Equal(1, h.Selection.FocusIndex);
        Assert.Equal(h.Grid.Columns + 2, h.Selection.AnchorIndex);
    });

    [Fact]
    public Task Ctrl_AfterSelectAll_KeepsEverythingSelected() => TestApp.RunAsync(() =>
    {
        var h = new Harness(100);
        h.Await(h.Selection.SelectAllAsync());

        h.Drag(h.EmptyStart(), h.PointAt(1, 0.5), RawInputModifiers.Control);

        Assert.True(h.Selection.IsAll);
        Assert.Equal(100, h.Selection.Count);
    });

    [Theory]
    [InlineData(RawInputModifiers.None, 0)]
    [InlineData(RawInputModifiers.Control, 1)]
    public Task ARectangleThatTouchesNothing_DeselectsUnlessAdding(RawInputModifiers keys, int expected) => TestApp.RunAsync(() =>
    {
        var h = new Harness(3);
        h.Await(h.Selection.ApplyAsync(0, SelectionGesture.Replace));

        h.Drag(h.PointInContent(40, 500), h.PointInContent(300, 600), keys);

        Assert.Equal(expected, h.Selection.Count);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Escape_PutsTheSelectionBack_AndTheReleaseChangesNothing(bool list) => TestApp.RunAsync(() =>
    {
        var h = new Harness(100, list);
        h.Await(h.Selection.ApplyAsync(7, SelectionGesture.Replace));
        var end = h.PointAt(1, 0.5);
        h.Press(h.EmptyStart());
        h.Move(end);
        Assert.Equal("Escape", ShortcutScopes.GetOwnKeys(h.Scroller));

        h.Key(Key.Escape);

        Assert.False(h.Grid.IsRubberBandSelecting);
        Assert.False(h.Box.IsVisible);
        Assert.Null(ShortcutScopes.GetOwnKeys(h.Scroller));
        Assert.Equal([7], h.HighlightedPositions());

        h.Move(end + new Point(20, 20));
        h.Release(end);

        Assert.False(h.Grid.IsRubberBandSelecting);
        Assert.Equal([7], h.SelectedPositions());
    });

    [Fact]
    public Task KeysThatMoveTheFocus_DoNothingWhileDragging() => TestApp.RunAsync(() =>
    {
        var h = new Harness(100);
        h.Await(h.Selection.ApplyAsync(7, SelectionGesture.Replace));
        h.Press(h.EmptyStart());
        h.Move(h.PointAt(1, 0.5));

        h.Key(Key.Right);
        h.Key(Key.End);
        h.Key(Key.Space);

        Assert.Equal(7, h.Selection.FocusIndex);
        Assert.Equal(1, h.Selection.Count);
        Assert.True(h.Grid.IsRubberBandSelecting);
    });

    [Fact]
    public Task TheRightButton_IsIgnoredWhileDragging() => TestApp.RunAsync(() =>
    {
        var h = new Harness(100);
        var start = h.EmptyStart();
        var end = h.PointAt(2, 0.5);
        h.Press(start);
        h.Move(end);

        h.Window.MouseDown(end, MouseButton.Right, RawInputModifiers.LeftMouseButton);
        h.Window.MouseUp(end, MouseButton.Right, RawInputModifiers.LeftMouseButton);
        h.Settle();

        Assert.True(h.Grid.IsRubberBandSelecting);
        var further = h.PointAt(3, 0.5);
        h.Move(further);
        h.Release(further);
        Assert.Equal(h.Touched(start, further), h.SelectedPositions());
    });

    [Theory]
    [InlineData("capture")]
    [InlineData("window")]
    [InlineData("view mode")]
    [InlineData("filter")]
    [InlineData("library closed")]
    [InlineData("page left")]
    public Task Interruptions_CancelTheRectangle_AndKeepTheSelection(string interruption) => TestApp.RunAsync(() =>
    {
        var h = new Harness(100);
        h.Await(h.Selection.ApplyAsync(7, SelectionGesture.Replace));
        var end = h.PointAt(1, 0.5);
        IPointer? pointer = null;
        h.Window.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, handledEventsToo: true);
        h.Press(h.EmptyStart());
        h.Move(end);
        Assert.True(h.Grid.IsRubberBandSelecting);

        switch (interruption)
        {
            case "capture":
                pointer!.Capture(null);
                break;
            case "window":
                LoseWindowFocus(h.Window);
                break;
            case "view mode":
                h.Grid.ShowList();
                break;
            case "filter":
                h.Source.ResultsKey = new object();
                h.Source.RaiseChanged();
                break;
            case "library closed":
                h.Grid.Deactivate();
                break;
            default:
                h.Window.Content = null;
                break;
        }

        h.Settle();

        Assert.False(h.Grid.IsRubberBandSelecting);
        Assert.Null(h.Selection.PendingCount);
        Assert.False(h.Box.IsVisible);
        h.Release(end);
        Assert.Equal(interruption == "library closed" ? 0 : 1, h.Selection.Count);
    });

    [Fact]
    public Task ItemsThatArriveWhileDragging_KeepTheRectangle_AndWhatIsUnderItIsSelected() => TestApp.RunAsync(() =>
    {
        var h = new Harness(100);
        var start = h.EmptyStart();
        var end = h.PointAt(2, 0.5);
        h.Press(start);
        h.Move(end);

        h.Source.InsertAtTop(1);
        h.Settle();
        h.Advance(500);

        Assert.True(h.Grid.IsRubberBandSelecting);
        var touched = h.Touched(start, end);
        h.Release(end);
        Assert.Equal(touched.Select(index => h.Source.Ids[index]), h.Source.Ids.Where(h.Selection.IsSelected));
    });

    [Fact]
    public Task ADragOver10000Items_ReadsTheIdsOnce_OnRelease() => TestApp.RunAsync(() =>
    {
        var h = new Harness(10_000);
        var start = h.PointInContent(-10, 4);
        h.Press(start);
        h.Move(h.PointAt(1, 0.5));
        var before = h.Source.IdRequests;

        h.Scroller.Offset = new Vector(0, h.Scroller.Extent.Height);
        h.Settle();
        var end = h.WindowPoint(new Point(h.Scroller.Viewport.Width - 30, h.Scroller.Viewport.Height - 60), h.Scroller);
        h.Move(end);

        Assert.Equal(before, h.Source.IdRequests);
        h.Release(end);

        Assert.Equal(before + 1, h.Source.IdRequests);
        Assert.True(h.Selection.Count > 9_000, $"selected {h.Selection.Count}");
        Assert.True(h.Selection.IsSelected(h.Source.Ids[h.Grid.Columns * 100 + 1]));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HoldingAtTheEdge_ScrollsOn_AndItemsThatLeftTheScreenAreSelected(bool list) => TestApp.RunAsync(() =>
    {
        var h = new Harness(1000, list);
        var start = list ? h.EmptyStart() : h.PointInContent(-10, 4);
        h.Press(start);
        var edge = h.WindowPoint(new Point(list ? 30 : 500, h.Scroller.Viewport.Height - 1), h.Scroller);
        h.Move(edge);
        Assert.Equal(0, h.Scroller.Offset.Y);

        for (var tick = 0; tick < 60; tick++)
        {
            h.Advance(50);
        }

        // At the very edge, just under the fastest step per tick.
        Assert.InRange(h.Scroller.Offset.Y, 60 * 20, 60 * DragAutoScroll.MaxStep);
        h.Release(edge);

        Assert.True(h.Selection.IsSelected(h.Source.Ids[0]));
        Assert.True(h.Selection.Count > h.ItemViews().Count / 2);
        Assert.DoesNotContain(h.Tiles(), tile => tile.Index == 0);

        // The timer stopped with the drag.
        var offset = h.Scroller.Offset.Y;
        h.Advance(500);
        Assert.Equal(offset, h.Scroller.Offset.Y);
    });

    [Fact]
    public Task BeyondTheEdge_ItScrollsAtMostTwiceAsFast() => TestApp.RunAsync(() =>
    {
        var h = new Harness(1000);
        h.Press(h.EmptyStart());
        h.Move(h.WindowPoint(new Point(500, h.Scroller.Viewport.Height + 500), h.Scroller));

        h.Advance(50);

        Assert.Equal(2 * DragAutoScroll.MaxStep, h.Scroller.Offset.Y);
    });

    [Fact]
    public Task TheWheel_ScrollsAndLengthensTheRectangle_AndCtrlWheelKeepsTheSize() => TestApp.RunAsync(() =>
    {
        var h = new Harness(1000);
        var end = h.PointAt(2, 0.5);
        h.Press(h.EmptyStart(), RawInputModifiers.Control);
        h.Move(end, RawInputModifiers.Control);
        var size = h.Grid.TileSize;
        var count = h.Selection.PendingCount;

        h.Window.MouseWheel(end, new Vector(0, -10), RawInputModifiers.Control | RawInputModifiers.LeftMouseButton);
        h.Settle();

        Assert.Equal(size, h.Grid.TileSize);
        Assert.True(h.Scroller.Offset.Y > 0);
        Assert.True(h.Selection.PendingCount > count, $"{h.Selection.PendingCount} after {count}");
    });

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    public Task UnsavedEdits_AreAskedAboutOnce_OnRelease(bool stay, int questions) => TestApp.RunAsync(() =>
    {
        var h = new Harness(100);
        h.Await(h.Selection.ApplyAsync(7, SelectionGesture.Replace));
        var asked = 0;
        h.Selection.ConfirmChange = () =>
        {
            asked++;
            return Task.FromResult(!stay);
        };
        var start = h.EmptyStart();
        var end = h.PointAt(1, 0.5);

        h.Press(start);
        h.Move(h.PointAt(3, 0.5));
        h.Move(end);
        Assert.Equal(0, asked);
        h.Release(end);

        Assert.Equal(questions, asked);
        List<int> expected = stay ? [7] : h.Touched(start, end);
        Assert.Equal(expected, h.SelectedPositions());
        Assert.Equal(expected, h.HighlightedPositions());
    });

    [Fact]
    public Task UnsavedEdits_AreNotAskedAbout_WhenTheReleaseLeavesTheSelectionTheSame() => TestApp.RunAsync(() =>
    {
        var h = new Harness(100);
        var start = h.EmptyStart();
        var end = h.PointAt(1, 0.5);
        h.Drag(start, end);
        var selected = h.SelectedPositions();
        h.Selection.ConfirmChange = () => throw new InvalidOperationException("No prompt expected.");

        h.Drag(start, end);
        h.Drag(start, end, RawInputModifiers.Control);

        Assert.Equal(selected, h.SelectedPositions());
    });

    [Fact]
    public Task AFailedRead_KeepsTheSelection_AndSaysSo() => TestApp.RunAsync(() =>
    {
        var h = new Harness(10_000);
        h.Await(h.Selection.ApplyAsync(7, SelectionGesture.Replace));
        h.Press(h.EmptyStart());
        h.Move(h.PointAt(1, 0.5));
        h.Scroller.Offset = new Vector(0, h.Scroller.Extent.Height);
        h.Settle();
        var end = h.WindowPoint(new Point(500, 500), h.Scroller);
        h.Move(end);
        h.Source.IdsFailure = new IOException("The library is gone.");

        h.Release(end);

        Assert.True(h.Selection.IsSelected(h.Source.Ids[7]));
        Assert.Equal(1, h.Selection.Count);
        var toast = Assert.Single(h.Notifications.Sent);
        Assert.Equal(("Couldn't select the items.", NotificationSeverity.Error), (toast.Message, toast.Severity));
    });

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public Task AnEmptyAnswer_IsAskedForAgain_AndTwiceIsAFailure(int empty, bool selects) => TestApp.RunAsync(() =>
    {
        var h = new Harness(10_000);
        h.Await(h.Selection.ApplyAsync(7, SelectionGesture.Replace));
        h.Press(h.PointInContent(-10, 4));
        h.Move(h.PointAt(1, 0.5));
        h.Scroller.Offset = new Vector(0, h.Scroller.Extent.Height);
        h.Settle();
        var end = h.WindowPoint(new Point(500, 500), h.Scroller);
        h.Move(end);
        h.Source.EmptyIdAnswers = empty;

        h.Release(end);

        Assert.Equal(selects, h.Selection.Count > 1);
        Assert.Equal(selects ? 0 : 1, h.Notifications.Sent.Count);
    });

    [Theory]
    [InlineData(false, RawInputModifiers.None, 0)]
    [InlineData(true, RawInputModifiers.None, 0)]
    [InlineData(false, RawInputModifiers.Control, 1)]
    public Task AClickOnEmptySpace_DeselectsOnRelease(bool list, RawInputModifiers keys, int expected) => TestApp.RunAsync(() =>
    {
        var h = new Harness(100, list);
        h.Await(h.Selection.ApplyAsync(7, SelectionGesture.Replace));
        var point = h.EmptyStart();

        h.Press(point, keys);
        h.Move(point + new Point(3, 3), keys);
        Assert.Equal(1, h.Selection.Count);
        Assert.False(h.Grid.IsRubberBandSelecting);
        h.Release(point);

        Assert.Equal(expected, h.Selection.Count);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ADragFromAnItem_DrawsNoRectangle(bool list) => TestApp.RunAsync(() =>
    {
        var h = new Harness(100, list);

        h.Press(h.PointAt(0, 0.5));
        h.Move(h.PointAt(3, 0.5));

        Assert.False(h.Grid.IsRubberBandSelecting);
        h.Release(h.PointAt(3, 0.5));
        Assert.Equal([0], h.SelectedPositions());
    });

    [Fact]
    public Task TheStatusBar_CountsWhatTheRectangleCovers() => TestApp.RunAsync(() =>
    {
        var h = new Harness(3);
        var statusBar = new StatusBarViewModel([new SelectionStatusSegment(h.Selection, TestLocalizer.EnUs())]);
        var segment = statusBar.Left.Single(item => item.Id == SelectionStatusSegment.SegmentId);
        var shown = new List<string>();

        h.Press(h.PointInContent(40, 500));
        foreach (var end in new[] { h.PointInContent(60, 510), h.PointAt(0, 0.5), h.PointAt(1, 0.5) })
        {
            h.Move(end);
            Assert.True(segment.IsVisible);
            shown.Add(segment.Text!);
        }

        h.Release(h.PointAt(1, 0.5));

        Assert.Equal(["Selecting 0 items", "Selecting 1 item", "Selecting 2 items"], shown);
        Assert.Equal("2 selected", segment.Text);
    });

    [Fact]
    public void PositionBlock_CoversOnlyResultsThatExist()
    {
        // Four columns, 10 results: the last row has positions 8 and 9.
        var block = new PositionBlock(4, 1, 5, 2, 3);

        Assert.Equal(new PositionBlock(4, 1, 1, 2, 3), block.Within(10));
        Assert.Equal(2, block.Count(10));
        Assert.Equal(7, block.Corner(bottom: true, right: true, 10));
        Assert.Equal(PositionBlock.Empty, block.Within(6));
        Assert.Equal(0, block.Count(6));
        Assert.Equal(-1, block.Corner(bottom: false, right: false, 6));

        var partial = new PositionBlock(4, 0, 2, 0, 3);
        Assert.Equal(10, partial.Count(10));
        Assert.Equal(9, partial.Corner(bottom: true, right: true, 10));
        Assert.False(partial.Contains(-1));
    }

    // The headless platform never reports a window as deactivated, so the test tells the window itself.
    private static void LoseWindowFocus(Window window)
    {
        var platform = typeof(TopLevel).GetProperty("PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(window)!;
        var deactivated = (Action?)platform.GetType().GetProperty("Deactivated")!.GetValue(platform);
        deactivated!();
    }

    private sealed class Harness
    {
        public Harness(int count, bool list = false)
        {
            Source = new FakeResultSource(count);
            var loader = new ThumbnailLoader(new FakeBrowserSession(), new FakeThumbnailCache(), new ThumbnailBitmapCache());
            Selection = new SelectionModel(() => Source);
            Grid = new ThumbnailGridViewModel(
                Source, loader, new FakeItemOpener(), new FakeJobSystem(), new FakeTileSizeSender(), Selection,
                clock: Clock, notifications: Notifications, localizer: TestLocalizer.EnUs());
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

        public FakeResultSource Source { get; }

        public SelectionModel Selection { get; }

        public ThumbnailGridViewModel Grid { get; }

        public ThumbnailGridView View { get; }

        public Window Window { get; }

        public Notifications Notifications { get; } = new();

        public ScrollViewer Scroller => View.FindControl<ScrollViewer>("Scroller")!;

        public Border Box => View.FindControl<Border>("RubberBandBox")!;

        private ThumbnailRowsControl Rows => View.FindControl<ThumbnailRowsControl>("RowsControl")!;

        public void Settle()
        {
            for (var pass = 0; pass < 5; pass++)
            {
                Dispatcher.UIThread.RunJobs();
            }
        }

        public void Await(Task task)
        {
            Settle();
            task.GetAwaiter().GetResult();
            Settle();
        }

        public void Advance(int milliseconds)
        {
            Clock.Advance(milliseconds);
            Settle();
        }

        public Point WindowPoint(Point point, Visual from) => from.TranslatePoint(point, Window)!.Value;

        public Point PointInContent(double x, double y) => WindowPoint(new Point(x, y), Rows);

        // A point on an item: its horizontal middle part way down.
        public Point PointAt(int index, double down)
        {
            var bounds = ItemViews().Single(view => view.Index == index).Bounds;
            return PointInContent(bounds.X + Math.Min(bounds.Width / 2, 60), bounds.Y + (bounds.Height * down));
        }

        // Empty space: in the grid the gap after the first tile, in the list right of the last column.
        public Point EmptyStart() => Grid.IsListView
            ? PointInContent(Grid.ListColumns.TotalWidth + 8, 4)
            : PointInContent(Grid.TileSize + (ThumbnailGridViewModel.Gap / 2), 4);

        public List<ThumbnailTileViewModel> Tiles() =>
            [.. Views().Select(view => (ThumbnailTileViewModel)view.DataContext!)];

        public List<(int Index, Rect Bounds)> ItemViews() =>
            [.. Views().Select(view => (((ThumbnailTileViewModel)view.DataContext!).Index, new Rect(view.TranslatePoint(default, Rows)!.Value, view.Bounds.Size)))];

        // The items a rectangle between two window points should touch, from the views on screen.
        public List<int> Touched(Point from, Point to)
        {
            var area = new Rect(Window.TranslatePoint(from, Rows)!.Value, Window.TranslatePoint(to, Rows)!.Value).Normalize();
            return [.. ItemViews().Where(view => view.Bounds.Intersects(area)).Select(view => view.Index).Order()];
        }

        public List<int> HighlightedPositions() =>
            [.. Tiles().Where(tile => tile.IsSelected).Select(tile => tile.Index).Order()];

        public List<int> SelectedPositions() =>
            [.. Enumerable.Range(0, Source.Ids.Count).Where(index => Selection.IsSelected(Source.Ids[index]))];

        public void Press(Point point, RawInputModifiers keys = RawInputModifiers.None)
        {
            Window.MouseDown(point, MouseButton.Left, keys);
            Settle();
        }

        public void Move(Point point, RawInputModifiers keys = RawInputModifiers.None)
        {
            Window.MouseMove(point, keys | RawInputModifiers.LeftMouseButton);
            Settle();
        }

        public void Release(Point point)
        {
            Window.MouseUp(point, MouseButton.Left);
            Settle();
        }

        public void Drag(Point from, Point to, RawInputModifiers keys = RawInputModifiers.None)
        {
            Press(from, keys);
            Move(to, keys);
            Release(to);
        }

        public void Key(Key key)
        {
            Window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            Settle();
        }

        private IEnumerable<Border> Views() => View.GetVisualDescendants().OfType<Border>()
            .Where(border => (border.Classes.Contains("ThumbnailTile") || border.Classes.Contains("ListRow"))
                && border.IsEffectivelyVisible && border.DataContext is ThumbnailTileViewModel);
    }

    private sealed class Notifications : INotificationService
    {
        public List<Notification> Sent { get; } = [];

        public void Notify(Notification notification) => Sent.Add(notification);
    }
}

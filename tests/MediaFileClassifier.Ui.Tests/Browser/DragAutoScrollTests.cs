using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.Browser;

namespace MediaFileClassifier.Ui.Tests.Browser;

/// <summary>
/// The scroll step of a drag near the edge of a scroll viewer (D702, MFC-1101): a pure function of the pointer, so no timers.
/// </summary>
public sealed class DragAutoScrollTests
{
    private const double Height = 400;

    [Theory]
    [InlineData(200, 0)]
    [InlineData(DragAutoScroll.Edge, 0)]
    [InlineData(Height - DragAutoScroll.Edge, 0)]
    [InlineData(0, -DragAutoScroll.MaxStep)]
    [InlineData(Height, DragAutoScroll.MaxStep)]
    [InlineData(DragAutoScroll.Edge / 2, -DragAutoScroll.MaxStep / 2)]
    [InlineData(Height - (DragAutoScroll.Edge / 2), DragAutoScroll.MaxStep / 2)]
    public void StepFor_IsZeroAwayFromTheEdges_AndGrowsTowardsThem(double pointerY, double expected) =>
        Assert.Equal(expected, DragAutoScroll.StepFor(pointerY, Height), precision: 6);

    [Fact]
    public void StepFor_GrowsTheNearerThePointerIsToTheEdge()
    {
        Assert.True(DragAutoScroll.StepFor(10, Height) < DragAutoScroll.StepFor(30, Height));
        Assert.True(DragAutoScroll.StepFor(Height - 10, Height) > DragAutoScroll.StepFor(Height - 30, Height));
    }

    [Fact]
    public Task Apply_ScrollsDownAtTheBottomEdge_UpAtTheTopEdge_AndStopsAtBothEnds() => TestApp.RunAsync(() =>
    {
        var (window, scroller) = Show();
        var viewport = scroller.Viewport.Height;
        var max = scroller.Extent.Height - viewport;

        DragAutoScroll.Apply(scroller, viewport / 2);
        Assert.Equal(0, scroller.Offset.Y);

        DragAutoScroll.Apply(scroller, 0);
        Assert.Equal(0, scroller.Offset.Y);

        DragAutoScroll.Apply(scroller, viewport);
        Assert.Equal(DragAutoScroll.MaxStep, scroller.Offset.Y, precision: 6);

        DragAutoScroll.Apply(scroller, 0);
        Assert.Equal(0, scroller.Offset.Y, precision: 6);

        scroller.Offset = new Vector(0, max - 1);
        DragAutoScroll.Apply(scroller, viewport);
        Assert.Equal(max, scroller.Offset.Y, precision: 6);

        window.Close();
    });

    private static (Window Window, ScrollViewer Scroller) Show()
    {
        var scroller = new ScrollViewer { Content = new Border { Height = 2000 } };
        var window = new Window { Width = 300, Height = Height, Content = scroller };
        window.Show();
        for (var pass = 0; pass < 5; pass++)
        {
            Dispatcher.UIThread.RunJobs();
        }

        return (window, scroller);
    }
}

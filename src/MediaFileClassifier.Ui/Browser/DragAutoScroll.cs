using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Browser;

/// <summary>
/// Scrolling near the top or bottom edge while something is dragged over a scroll viewer (D702): a step on every drag-over
/// event, faster the nearer the pointer is to the edge. The step is a pure function of the pointer, so it needs no timer.
/// </summary>
public static class DragAutoScroll
{
    /// <summary>
    /// The height of the band at each edge, in device-independent pixels, in which the viewer scrolls.
    /// </summary>
    public const double Edge = 48;

    /// <summary>
    /// The most the viewer scrolls on one drag-over event, at the very edge.
    /// </summary>
    public const double MaxStep = 24;

    /// <summary>
    /// Gets how far to scroll for a pointer at <paramref name="pointerY"/> in a viewport of <paramref name="viewportHeight"/>:
    /// negative to scroll up, positive to scroll down, zero away from both edge bands.
    /// </summary>
    /// <param name="pointerY">The pointer's distance from the top of the viewport.</param>
    /// <param name="viewportHeight">The height of the viewport.</param>
    /// <returns>The scroll step.</returns>
    public static double StepFor(double pointerY, double viewportHeight)
    {
        if (pointerY < Edge)
        {
            return -((Edge - pointerY) / Edge * MaxStep);
        }

        return pointerY > viewportHeight - Edge ? (pointerY - (viewportHeight - Edge)) / Edge * MaxStep : 0;
    }

    /// <summary>
    /// Scrolls <paramref name="scroller"/> by the step for a pointer at <paramref name="pointerY"/>, within its extent.
    /// </summary>
    /// <param name="scroller">The scroll viewer under the pointer.</param>
    /// <param name="pointerY">The pointer's distance from the top of the viewer.</param>
    public static void Apply(ScrollViewer scroller, double pointerY)
    {
        var height = scroller.Viewport.Height;
        if (height <= 0)
        {
            return;
        }

        var step = StepFor(pointerY, height);
        if (step != 0)
        {
            var max = Math.Max(0, scroller.Extent.Height - height);
            scroller.Offset = new Vector(scroller.Offset.X, Math.Clamp(scroller.Offset.Y + step, 0, max));
        }
    }
}

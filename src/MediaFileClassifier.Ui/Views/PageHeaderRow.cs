using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views;

/// <summary>
/// A page's first row (D1470): its one child between the buttons that reopen the collapsed panels, so they need no row of
/// their own. While both panels are on screen, the child has the whole width.
/// </summary>
public sealed class PageHeaderRow : DockPanel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PageHeaderRow"/> class.
    /// </summary>
    public PageHeaderRow()
    {
        var left = new PanelOpenButton(Dock.Left);
        var right = new PanelOpenButton(Dock.Right);
        SetDock(left, Dock.Left);
        SetDock(right, Dock.Right);
        Children.Add(left);
        Children.Add(right);
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MediaFileClassifier.Ui.Views;

/// <summary>
/// One of the buttons that reopen a collapsed panel (D1470). It takes the shell's view model from the window it's in, so
/// a page needs no binding for it, and shows nothing outside the shell.
/// </summary>
public partial class PanelOpenButton : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PanelOpenButton"/> class for the navigation panel's side, for the
    /// XAML loader.
    /// </summary>
    public PanelOpenButton()
        : this(Dock.Left)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PanelOpenButton"/> class.
    /// </summary>
    /// <param name="side">The side of the panel the button opens.</param>
    public PanelOpenButton(Dock side)
    {
        InitializeComponent();
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        IsVisible = false;

        // Not the page's view model, which the bindings would read until the shell's is set.
        DataContext = null;

        var other = side == Dock.Left ? OpenDetailsButton : OpenNavigationButton;
        ((Panel)other.Parent!).Children.Remove(other);
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var shell = this.FindAncestorOfType<MainView>();
        DataContext = shell?.DataContext;
        IsVisible = shell is not null;
    }
}

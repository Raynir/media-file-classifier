using Avalonia.Controls;
using Avalonia.Input;

namespace MediaFileClassifier.Ui.Views.Tags;

/// <summary>
/// The view of <see cref="ViewModels.Tags.TagChangesViewModel"/>.
/// </summary>
public sealed partial class TagChangesView : UserControl
{
    // Under this width the columns don't fit beside the buttons.
    private const double NarrowWidth = 620;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagChangesView"/> class.
    /// </summary>
    public TagChangesView() => InitializeComponent();

    /// <summary>
    /// Selects the newest change and gives it the focus.
    /// </summary>
    /// <returns><see langword="false"/> when there is no row to take it.</returns>
    public bool FocusNewest()
    {
        if (ChangeList.ItemCount == 0)
        {
            return false;
        }

        ChangeList.SelectedIndex = 0;
        ChangeList.ScrollIntoView(0);
        ChangeList.UpdateLayout();
        return ChangeList.ContainerFromIndex(0)?.Focus(NavigationMethod.Tab) == true;
    }

    /// <inheritdoc />
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Classes.Set("Narrow", e.NewSize.Width < NarrowWidth);
    }
}

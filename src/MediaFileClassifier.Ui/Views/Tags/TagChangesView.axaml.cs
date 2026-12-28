using Avalonia.Controls;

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

    /// <inheritdoc />
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Classes.Set("Narrow", e.NewSize.Width < NarrowWidth);
    }
}

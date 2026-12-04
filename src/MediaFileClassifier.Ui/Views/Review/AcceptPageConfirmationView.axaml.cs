using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views.Review;

/// <summary>
/// Shows an <see cref="ViewModels.Review.AcceptPageConfirmationViewModel"/>.
/// </summary>
public partial class AcceptPageConfirmationView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AcceptPageConfirmationView"/> class.
    /// </summary>
    public AcceptPageConfirmationView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        CancelButton.Focus();
    }
}

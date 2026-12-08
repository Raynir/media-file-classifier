using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views.Collections;

/// <summary>
/// Shows a <see cref="ViewModels.Collections.DeleteCollectionViewModel"/>.
/// </summary>
public partial class DeleteCollectionView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteCollectionView"/> class.
    /// </summary>
    public DeleteCollectionView()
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

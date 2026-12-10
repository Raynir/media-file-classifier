using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views.SavedSearches;

/// <summary>
/// Shows a <see cref="Ui.SavedSearches.DeleteSavedSearchViewModel"/>.
/// </summary>
public partial class DeleteSavedSearchView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteSavedSearchView"/> class.
    /// </summary>
    public DeleteSavedSearchView()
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

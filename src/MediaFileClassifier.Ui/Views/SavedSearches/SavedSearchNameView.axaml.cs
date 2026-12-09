using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MediaFileClassifier.Ui.Views.SavedSearches;

/// <summary>
/// Shows a <see cref="Ui.SavedSearches.SavedSearchNameViewModel"/>; the name field gets the focus with its text selected.
/// </summary>
public partial class SavedSearchNameView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SavedSearchNameView"/> class.
    /// </summary>
    public SavedSearchNameView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        });
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using MediaFileClassifier.Ui.ViewModels.Collections;

namespace MediaFileClassifier.Ui.Views.Collections;

/// <summary>
/// Shows a <see cref="CollectionNameViewModel"/>: the name is focused, with its text selected when renaming.
/// </summary>
public partial class CollectionNameView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionNameView"/> class.
    /// </summary>
    public CollectionNameView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        NameBox.Focus();
        if (DataContext is CollectionNameViewModel { IsRename: true })
        {
            NameBox.SelectAll();
        }
    }
}

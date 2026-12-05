using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MediaFileClassifier.Ui.Views.Collections;

/// <summary>
/// Shows a <see cref="ViewModels.Collections.CollectionPickerViewModel"/>.
/// </summary>
public partial class CollectionPickerView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionPickerView"/> class.
    /// </summary>
    public CollectionPickerView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        SearchBox.Focus();
    }
}

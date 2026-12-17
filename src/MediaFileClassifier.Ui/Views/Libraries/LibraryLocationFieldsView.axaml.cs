using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views.Libraries;

/// <summary>
/// A new library's name and location, shared by the create-library dialog and the setup wizard (D848).
/// </summary>
public partial class LibraryLocationFieldsView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryLocationFieldsView"/> class.
    /// </summary>
    public LibraryLocationFieldsView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Puts the focus in the name box.
    /// </summary>
    public void FocusName() => NameBox.Focus();
}

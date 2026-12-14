using Avalonia.Controls;
using MediaFileClassifier.Ui.ViewModels.Libraries;

namespace MediaFileClassifier.Ui.Views.Libraries;

/// <summary>
/// The create-library dialog on the desktop (E02-S01-T03).
/// </summary>
public partial class CreateLibraryWindow : Window
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CreateLibraryWindow"/> class.
    /// </summary>
    public CreateLibraryWindow()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The library is half made while it's being created, so the window stays until that's over (MFC-1161).
        if (DataContext is CreateLibraryViewModel { IsCreating: true } && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }
}
